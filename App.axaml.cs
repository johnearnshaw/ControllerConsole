using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using ControllerConsole.Controls;
using ControllerConsole.Native;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ControllerConsole;

public partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MainWindow? _mainWindow;
    private TrayIcon? _trayIcon;
    private NativeMenu? _trayMenu;
    private WindowIcon? _enabledIcon;
    private WindowIcon? _disabledIcon;

    private readonly ControllerSettings _settings = ControllerSettings.Load();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private DeviceSnapshot _deviceSnapshot = new([], [], [], []);
    private IReadOnlyList<ControllerDevice> _controllers = [];

    private WindowsDeviceApi.PnPDeviceWatcher? _pnpWatcher;
    private SessionShutdownWatcher? _sessionWatcher;
    private CancellationTokenSource? _pnpDebounceCts;
    private EventWaitHandle? _showWindowSignal;
    private RegisteredWaitHandle? _showWindowRegistration;

    private bool _isQuitting;
    private bool _startWithWindowsEnabled;
    private int _disableOnCloseApplied;

    public ControllerSettings Settings => _settings;

    public IReadOnlyList<ControllerDevice> Controllers => _controllers;

    public WindowIcon? AppIcon => _enabledIcon;

    public bool IsDarkModeEnabled =>
        _settings.UseDarkMode ?? (ActualThemeVariant == ThemeVariant.Dark);

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        TruncatedTextTooltipHelper.Initialize();
        ApplySavedTheme();
    }

    public void ApplySavedTheme()
    {
        RequestedThemeVariant = _settings.UseDarkMode switch
        {
            true => ThemeVariant.Dark,
            false => ThemeVariant.Light,
            null => ThemeVariant.Default
        };
    }

    public void SetDarkMode(bool useDarkMode)
    {
        _settings.UseDarkMode = useDarkMode;
        _settings.Save();
        RequestedThemeVariant = useDarkMode ? ThemeVariant.Dark : ThemeVariant.Light;
        RebuildTrayMenu();
        _mainWindow?.SyncThemeToggleState();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            // Stay alive in the system tray even when no window is open.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.ShutdownRequested += (_, _) => CleanupResources();

            LoadIcons();
            InitializeTrayIcon();
            InitializeSingleInstanceSignal();
            InitializePnPWatcher();
            InitializeSessionShutdownWatcher();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => ApplyDisableOnCloseControllers();

            // Create the dialog without assigning desktop.MainWindow so it does NOT flash on startup.
            _mainWindow = new MainWindow(this);
            _mainWindow.Closing += MainWindow_Closing;

            if (Program.StartWithWindowVisible)
            {
                ShowMainWindow();
            }

            _ = RefreshStartupStateAsync();
            _ = RefreshControllersAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void LoadIcons()
    {
        _enabledIcon = LoadResourceIcon("avares://ControllerConsole/Assets/controller-console.ico");
        _disabledIcon = LoadResourceIcon("avares://ControllerConsole/Assets/controller-console-disabled.ico") ?? _enabledIcon;
    }

    private static WindowIcon? LoadResourceIcon(string uri)
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri(uri));
            return new WindowIcon(stream);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Could not load icon '{uri}': {ex.Message}");
            return null;
        }
    }

    private void InitializeTrayIcon()
    {
        _trayMenu = new NativeMenu();

        _trayIcon = new TrayIcon
        {
            Icon = _enabledIcon,
            ToolTipText = "Controller Console",
            Menu = _trayMenu,
            IsVisible = true
        };
        _trayIcon.Clicked += (_, _) => ShowMainWindow();

        RebuildTrayMenu();

        var icons = new TrayIcons { _trayIcon };
        TrayIcon.SetIcons(this, icons);
    }

    private void InitializeSingleInstanceSignal()
    {
        try
        {
            _showWindowSignal = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowWindowEventName);
            _showWindowRegistration = ThreadPool.RegisterWaitForSingleObject(
                _showWindowSignal,
                (_, _) => Dispatcher.UIThread.Post(ShowMainWindow),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Could not register single-instance window signal: {ex.Message}");
        }
    }

    private void InitializePnPWatcher()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            _pnpWatcher = new WindowsDeviceApi.PnPDeviceWatcher();
            _pnpWatcher.DevicesChanged += OnPnPDevicesChanged;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Could not start PnP device watcher: {ex.Message}");
        }
    }

    private void InitializeSessionShutdownWatcher()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            _sessionWatcher = new SessionShutdownWatcher();
            _sessionWatcher.SessionEnding += ApplyDisableOnCloseControllers;
            _sessionWatcher.Start();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Could not start Windows session shutdown watcher: {ex.Message}");
        }
    }

    public bool IsDisableOnCloseEnabled(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || _settings.DisableOnCloseControllerIds is null)
        {
            return false;
        }

        return _settings.DisableOnCloseControllerIds.Any(id =>
            string.Equals(id, deviceId, StringComparison.OrdinalIgnoreCase));
    }

    public void SetDisableOnClose(ControllerDevice controller, bool enabled)
    {
        // Strictly allow game controllers/gamepads only for automatic disable on close/shutdown.
        if (controller.Category != DeviceCategory.GameController)
        {
            return;
        }

        _settings.DisableOnCloseControllerIds ??= [];
        _settings.DisableOnCloseControllerIds.RemoveAll(id =>
            string.Equals(id, controller.Id, StringComparison.OrdinalIgnoreCase));

        if (enabled)
        {
            _settings.DisableOnCloseControllerIds.Add(controller.Id);
        }

        _settings.Save();
        _mainWindow?.UpdateDeviceSnapshot(_deviceSnapshot, _settings.DefaultControllerId);
    }

    /// <summary>
    /// Attempts to disable all user-marked gamepads when Controller Console exits or Windows shuts down/restarts.
    /// Runs only when elevated (never blocks shutdown with a UAC prompt) and executes at most once per shutdown.
    /// </summary>
    public void ApplyDisableOnCloseControllers()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var ids = _settings.DisableOnCloseControllerIds;
        if (ids is null || ids.Count == 0)
        {
            return;
        }

        if (!WindowsDeviceApi.IsAdministrator())
        {
            Trace.WriteLine("Skipping Disable-on-Close for gamepads because Controller Console is not running as Administrator.");
            return;
        }

        if (Interlocked.Exchange(ref _disableOnCloseApplied, 1) != 0)
        {
            return;
        }

        // Only target valid gamepad IDs (matching currently known game controllers or previously saved gamepad IDs).
        var knownNonGamepads = new HashSet<string>(
            _deviceSnapshot.AllDevices
                .Where(d => d.Category != DeviceCategory.GameController)
                .Select(d => d.Id),
            StringComparer.OrdinalIgnoreCase);

        foreach (string id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(id) || knownNonGamepads.Contains(id))
            {
                continue;
            }

            try
            {
                var res = WindowsDeviceApi.SetDeviceEnabled(id, false);
                Trace.WriteLine($"Disable-on-Close for '{id}': success={res.Success}, msg={res.Message}");
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Disable-on-Close failed for '{id}': {ex.Message}");
            }
        }
    }

    private void OnPnPDevicesChanged()
    {
        if (_isQuitting)
        {
            return;
        }

        _pnpDebounceCts?.Cancel();
        var cts = new CancellationTokenSource();
        _pnpDebounceCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(400, cts.Token);
                await RefreshControllersAsync();
            }
            catch (OperationCanceledException)
            {
                // Debounced by a newer PnP event.
            }
        });
    }

    public Task RefreshControllersAsync() => RefreshAllDevicesAsync();

    public async Task RefreshAllDevicesAsync()
    {
        if (!await _refreshGate.WaitAsync(0))
        {
            return;
        }

        try
        {
            var snapshot = await ControllerDeviceService.ScanAllDevicesAsync();
            var found = snapshot.GameControllers;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _deviceSnapshot = snapshot;
                _controllers = found;

                // Ensure a sensible default controller is selected if none has been chosen yet.
                if (string.IsNullOrWhiteSpace(_settings.DefaultControllerId) && _controllers.Count > 0)
                {
                    var preferred = _controllers.FirstOrDefault(c => c.IsConnected) ?? _controllers[0];
                    _settings.DefaultControllerId = preferred.Id;
                    _settings.Save();
                }

                RebuildTrayMenu();
                UpdateTrayVisualState();
                _mainWindow?.UpdateDeviceSnapshot(_deviceSnapshot, _settings.DefaultControllerId);
            });
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Failed to refresh devices: {ex}");
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _mainWindow?.SetStatus($"Error scanning devices: {ex.Message}", isError: true);
            });
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public void SetDefaultController(string deviceId)
    {
        _settings.DefaultControllerId = deviceId;
        _settings.Save();
        RebuildTrayMenu();
        UpdateTrayVisualState();
        _mainWindow?.UpdateDeviceSnapshot(_deviceSnapshot, _settings.DefaultControllerId);
    }

    public async Task<DeviceToggleResult> SetControllerEnabledAsync(ControllerDevice controller, bool enable)
    {
        _mainWindow?.SetStatus($"{(enable ? "Enabling" : "Disabling")} {controller.Name}...", isError: false);

        DeviceToggleResult result;
        try
        {
            result = await ControllerDeviceService.SetEnabledAsync(controller.Id, enable);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Could not update controller '{controller.Name}': {ex}");
            result = new DeviceToggleResult(false, controller.IsEnabled, false, ex.Message);
        }

        await RefreshControllersAsync();

        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (result.Success)
            {
                string statusText = result.RequiresRestart
                    ? $"{controller.Name}: {result.Message}"
                    : $"{(enable ? "Enabled" : "Disabled")} {controller.Name} - {result.Message}";
                _mainWindow?.SetStatus(statusText, isError: result.RequiresRestart);
            }
            else
            {
                _mainWindow?.SetStatus($"Failed to {(enable ? "enable" : "disable")} {controller.Name}: {result.Message}", isError: true);
                if (_mainWindow is not null)
                {
                    if (!_mainWindow.IsVisible)
                    {
                        ShowMainWindow();
                    }

                    // When disabling fails or is locked/vetoed, scan for apps holding open handles
                    // and show the installer-style "Applications Using Controller" dialog.
                    if (!enable && (result.IsLockedOrBlocked || result.RequiresRestart))
                    {
                        var dialogResult = await _mainWindow.ShowLockingAppsDialogAsync(controller, result, inspectOnly: false);
                        if (dialogResult is not null && dialogResult.DisabledSuccessfully)
                        {
                            await RefreshControllersAsync();
                            string msg = dialogResult.RelaunchedCount > 0
                                ? $"Disabled {controller.Name} and relaunched {dialogResult.RelaunchedCount} app(s) (no restart required)."
                                : $"Disabled {controller.Name} (no restart required).";
                            _mainWindow.SetStatus(msg, isError: false);
                            return;
                        }
                    }
                    else
                    {
                        await _mainWindow.ShowErrorAsync(
                            $"Could not {(enable ? "enable" : "disable")} {controller.Name}",
                            result.Message);
                    }
                }
            }
        });

        return result;
    }

    public void RestoreTrayIconAfterShellRestart()
    {
        if (_trayIcon is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_trayIcon is null)
            {
                return;
            }

            _trayIcon.IsVisible = false;
            _trayIcon.IsVisible = true;
            UpdateTrayVisualState();
        });
    }

    private async Task RefreshStartupStateAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        bool enabled = await StartupRegistrationService.IsEnabledAsync();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_startWithWindowsEnabled != enabled)
            {
                _startWithWindowsEnabled = enabled;
                RebuildTrayMenu();
            }
        });
    }

    private async Task ToggleStartWithWindowsAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        bool target = !_startWithWindowsEnabled;
        var (success, message) = await StartupRegistrationService.SetEnabledAsync(target);

        _startWithWindowsEnabled = await StartupRegistrationService.IsEnabledAsync();
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            RebuildTrayMenu();
            _mainWindow?.SetStatus(message, isError: !success);
            if (!success && _mainWindow is not null)
            {
                ShowMainWindow();
                await _mainWindow.ShowErrorAsync("Start with Windows", message);
            }
        });
    }

    public void ExitApplication()
    {
        _isQuitting = true;
        ApplyDisableOnCloseControllers();
        CleanupResources();
        _desktop?.Shutdown();
    }

    private ControllerDevice? GetDefaultController()
    {
        if (!string.IsNullOrWhiteSpace(_settings.DefaultControllerId))
        {
            var match = _controllers.FirstOrDefault(c =>
                string.Equals(c.Id, _settings.DefaultControllerId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return _controllers.FirstOrDefault(c => c.IsConnected) ?? _controllers.FirstOrDefault();
    }

    private void UpdateTrayVisualState()
    {
        if (_trayIcon is null)
        {
            return;
        }

        var defaultController = GetDefaultController();
        if (defaultController is null)
        {
            _trayIcon.ToolTipText = "Controller Console - No controllers found";
            if (_enabledIcon is not null)
            {
                _trayIcon.Icon = _enabledIcon;
            }
            return;
        }

        string stateLabel = defaultController.IsEnabled ? "Enabled" : "Disabled";
        string connLabel = defaultController.IsConnected ? "" : " (Disconnected)";
        _trayIcon.ToolTipText = $"Controller Console - {defaultController.Name}: {stateLabel}{connLabel}";
        _trayIcon.Icon = defaultController.IsEnabled ? _enabledIcon : _disabledIcon;
    }

    private void RebuildTrayMenu()
    {
        if (_trayMenu is null)
        {
            return;
        }

        _trayMenu.Items.Clear();

        var openItem = new NativeMenuItem("Open Controller Console");
        openItem.Click += (_, _) => ShowMainWindow();
        _trayMenu.Items.Add(openItem);
        _trayMenu.Items.Add(new NativeMenuItemSeparator());

        // Top-level quick toggle for the user-set default controller.
        var defaultController = GetDefaultController();
        if (defaultController is not null)
        {
            string toggleVerb = defaultController.IsEnabled ? "Disable" : "Enable";
            string suffix = defaultController.IsConnected ? "" : " [Disconnected]";
            var toggleDefaultItem = new NativeMenuItem($"{toggleVerb} Default: {defaultController.Name}{suffix}");
            toggleDefaultItem.Click += async (_, _) =>
            {
                await SetControllerEnabledAsync(defaultController, !defaultController.IsEnabled);
            };
            _trayMenu.Items.Add(toggleDefaultItem);
        }
        else
        {
            _trayMenu.Items.Add(new NativeMenuItem("No default controller detected") { IsEnabled = false });
        }

        // Submenu listing every detected controller (connected + installed).
        var controllersItem = new NativeMenuItem($"Controllers ({_controllers.Count})")
        {
            Menu = new NativeMenu()
        };

        if (_controllers.Count == 0)
        {
            controllersItem.Menu.Items.Add(new NativeMenuItem("No game controllers found") { IsEnabled = false });
        }
        else
        {
            foreach (var controller in _controllers)
            {
                bool isDefault = string.Equals(controller.Id, _settings.DefaultControllerId, StringComparison.OrdinalIgnoreCase);
                string statusTag = controller.IsConnected
                    ? (controller.IsEnabled ? "Enabled" : "Disabled")
                    : (controller.IsEnabled ? "Disconnected" : "Disconnected, Disabled");
                string prefix = isDefault ? "★ " : "";

                var item = new NativeMenuItem($"{prefix}{controller.Name} ({statusTag})")
                {
                    Menu = new NativeMenu()
                };

                var toggleItem = new NativeMenuItem(controller.IsEnabled ? "Disable Driver" : "Enable Driver");
                toggleItem.Click += async (_, _) => await SetControllerEnabledAsync(controller, !controller.IsEnabled);
                item.Menu.Items.Add(toggleItem);

                var defaultItem = new NativeMenuItem("Set as Default Controller")
                {
                    ToggleType = MenuItemToggleType.Radio,
                    IsChecked = isDefault
                };
                defaultItem.Click += (_, _) => SetDefaultController(controller.Id);
                item.Menu.Items.Add(defaultItem);

                controllersItem.Menu.Items.Add(item);
            }
        }

        controllersItem.Menu.Items.Add(new NativeMenuItemSeparator());
        var refreshItem = new NativeMenuItem("Refresh List");
        refreshItem.Click += async (_, _) => await RefreshControllersAsync();
        controllersItem.Menu.Items.Add(refreshItem);

        _trayMenu.Items.Add(controllersItem);

        // Keep tray low-key: only show a VR Devices submenu when VR hardware is actually connected.
        var connectedVr = _deviceSnapshot.InputDevices.Where(d => d.IsVrDevice && d.IsConnected).ToList();
        if (connectedVr.Count > 0)
        {
            var vrItem = new NativeMenuItem($"VR Devices ({connectedVr.Count})")
            {
                Menu = new NativeMenu()
            };

            foreach (var vrDev in connectedVr)
            {
                string stateTag = vrDev.IsEnabled ? "Enabled" : "Disabled";
                var entry = new NativeMenuItem($"{vrDev.Name} ({stateTag})")
                {
                    Menu = new NativeMenu()
                };

                var toggleVr = new NativeMenuItem(vrDev.IsEnabled ? "Disable Driver" : "Enable Driver");
                toggleVr.Click += async (_, _) => await SetControllerEnabledAsync(vrDev, !vrDev.IsEnabled);
                entry.Menu.Items.Add(toggleVr);
                vrItem.Menu.Items.Add(entry);
            }

            _trayMenu.Items.Add(vrItem);
        }

        _trayMenu.Items.Add(new NativeMenuItemSeparator());

        if (OperatingSystem.IsWindows())
        {
            var startupItem = new NativeMenuItem("Start with Windows")
            {
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = _startWithWindowsEnabled
            };
            startupItem.Click += async (_, _) => await ToggleStartWithWindowsAsync();
            _trayMenu.Items.Add(startupItem);
        }

        var darkModeItem = new NativeMenuItem("Dark Mode")
        {
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = IsDarkModeEnabled
        };
        darkModeItem.Click += (_, _) => SetDarkMode(!IsDarkModeEnabled);
        _trayMenu.Items.Add(darkModeItem);
        _trayMenu.Items.Add(new NativeMenuItemSeparator());

        var exitItem = new NativeMenuItem("Exit");
        exitItem.Click += (_, _) => ExitApplication();
        _trayMenu.Items.Add(exitItem);
    }

    public void ShowMainWindow()
    {
        if (_mainWindow is null)
        {
            return;
        }

        _mainWindow.PreparePlacementForShow();

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = _settings.MainWindowPlacement?.IsMaximized == true
                ? WindowState.Maximized
                : WindowState.Normal;
        }

        _mainWindow.Activate();
        _ = RefreshControllersAsync();
    }

    private void MainWindow_Closing(object? sender, WindowClosingEventArgs e)
    {
        _mainWindow?.FlushWindowPlacement();

        if (_isQuitting || _desktop?.ShutdownMode != ShutdownMode.OnExplicitShutdown)
        {
            return;
        }

        e.Cancel = true;
        _mainWindow?.Hide();
    }

    private void CleanupResources()
    {
        ApplyDisableOnCloseControllers();
        _mainWindow?.FlushWindowPlacement();
        _mainWindow?.StopLiveMonitoring();

        _pnpDebounceCts?.Cancel();
        _pnpDebounceCts?.Dispose();
        _pnpDebounceCts = null;

        if (OperatingSystem.IsWindows())
        {
            _pnpWatcher?.Dispose();
            _sessionWatcher?.Dispose();
        }
        _pnpWatcher = null;
        _sessionWatcher = null;

        _showWindowRegistration?.Unregister(null);
        _showWindowRegistration = null;

        _showWindowSignal?.Dispose();
        _showWindowSignal = null;

        if (_trayIcon is not null)
        {
            _trayIcon.IsVisible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
    }
}
