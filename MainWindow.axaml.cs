using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ControllerConsole.Controls;
using ControllerConsole.Native;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace ControllerConsole;

public partial class MainWindow : Window
{
    private const double CompactHeaderMaxWidth = 760.0;

    private readonly App? _app;
    private readonly WindowPlacementTracker? _placementTracker;
    private DeviceSnapshot _snapshot = new([], [], [], []);
    private readonly List<RelaunchAppEntry> _pendingRelaunchApps = [];
    private string? _defaultControllerId;
    private bool _isSuppressingEvents;

    private DeviceListTab _activeTab = DeviceListTab.GameControllers;
    private DeviceCategory? _activeCategoryFilter;
    private string? _selectedDeviceId;

    // Live polling timer + Raw Input monitor (only active while window is visible)
    private readonly DispatcherTimer _livePollTimer;
    private readonly DispatcherTimer _telemetryTimer;
    private RawInputActivityMonitor? _rawInputMonitor;
    private HardwareTelemetryService? _telemetryService;
    private HardwareTelemetrySnapshot _latestTelemetry = HardwareTelemetrySnapshot.Empty;
    private bool _telemetryPollInFlight;
    private bool _elevationPromptShown;
    private AudioInputMonitor? _audioMonitor;
    private string? _activeAudioDeviceId;
    private CameraPreviewService? _cameraPreview;
    private string? _activeCameraDeviceId;
    private WriteableBitmap? _cameraBitmap;
    private byte[]? _cameraFrameBuffer;
    private long _lastCameraFrameSeq;
    private Dictionary<string, ControllerLiveState> _latestLiveStates = new(StringComparer.OrdinalIgnoreCase);

    // References to currently rendered live controls in the bottom panel for flicker-free 40fps updates
    private readonly List<LiveControllerCardBinding> _liveControllerBindings = [];
    private readonly List<LiveArtworkBinding> _liveArtworkBindings = [];
    private LiveControllerDetailBinding? _activeDetailBinding;
    private LiveMicDetailBinding? _activeMicBinding;
    private LiveCameraDetailBinding? _activeCameraBinding;

    private sealed record LiveMicDetailBinding(
        ControllerDevice Device,
        Border CardBorder,
        DeviceArtworkControl Artwork,
        TextBlock StatusText,
        Button ToggleButton,
        Color DefaultBorderColor,
        Color AccentColor);

    private sealed record LiveCameraDetailBinding(
        ControllerDevice Device,
        Border CardBorder,
        Image VideoImage,
        DeviceArtworkControl FallbackArtwork,
        TextBlock StatusText,
        Border OverlayBadge,
        TextBlock OverlayBadgeText,
        Button ToggleButton,
        Color DefaultBorderColor,
        Color AccentColor);

    private sealed record LiveControllerCardBinding(
        ControllerDevice Device,
        Border CardBorder,
        ControllerVisualizerControl Visualizer,
        TextBlock ActiveInputsText,
        TextBlock SlotInfoText,
        Button? RumbleButton,
        Color DefaultBorderColor,
        Color AccentColor);

    private sealed record LiveControllerDetailBinding(
        ControllerDevice Device,
        ControllerVisualizerControl Visualizer,
        TextBlock LiveInputsText,
        TextBlock StickReadoutText,
        TextBlock ApiSlotText,
        Button? RumbleButton);

    private sealed record LiveArtworkBinding(
        ControllerDevice Device,
        Border CardBorder,
        DeviceArtworkControl Artwork,
        TextBlock? ActivityText,
        Color DefaultBorderColor,
        Color AccentColor);

    // Parameterless constructor kept for Avalonia XAML designer.
    public MainWindow() : this(null)
    {
    }

    public MainWindow(App? app)
    {
        _app = app;
        InitializeComponent();

        _livePollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(25) // 40 Hz smooth live stick/button/lightgun updates
        };
        _livePollTimer.Tick += LivePollTimer_Tick;

        _telemetryTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2.5) // Lightweight background temperature & fan speed updates
        };
        _telemetryTimer.Tick += (_, _) => _ = PollHardwareTelemetryAsync();

        if (_app is not null)
        {
            if (_app.AppIcon is not null)
            {
                Icon = _app.AppIcon;
            }

            _isSuppressingEvents = true;
            ShowDisconnectedToggleSwitch.IsChecked = _app.Settings.ShowDisconnectedControllers;
            TempUnitButton.Content = _app.Settings.UseFahrenheit ? "°F" : "°C";
            _isSuppressingEvents = false;

            _placementTracker = new WindowPlacementTracker(
                window: this,
                getter: () => _app.Settings.MainWindowPlacement,
                setter: state => _app.Settings.MainWindowPlacement = state,
                saveSettings: () => _app.Settings.Save(),
                extraRatioGetter: GetSplitPaneTopRatio,
                extraRatioSetter: ApplySplitPaneTopRatio);
            _placementTracker.ApplySavedPlacement();
        }

        ElevationBanner.IsVisible = OperatingSystem.IsWindows() && !ControllerDeviceService.IsAdministrator();
        UpdateTabButtonStyles();
        SyncThemeToggleState();
        UpdateResponsiveLayout();

        SizeChanged += (_, _) => UpdateResponsiveLayout();
        ActualThemeVariantChanged += (_, _) => SyncThemeToggleState();
        Opened += (_, _) =>
        {
            SyncThemeToggleState();
            UpdateResponsiveLayout();
            StartLiveMonitoring();
            MaybeShowElevationPrompt();
        };
        Closed += (_, _) => StopLiveMonitoring();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
            {
                if (IsVisible)
                {
                    StartLiveMonitoring();
                    // Restart live mic/camera preview if one was still selected when window re-opens
                    if (_selectedDeviceId is not null)
                    {
                        RenderBottomPanel();
                    }
                }
                else
                {
                    StopLiveMonitoring();
                }
            }
        };
    }

    internal void PreparePlacementForShow()
    {
        if (_placementTracker is null) return;
        if (!IsVisible)
        {
            _placementTracker.ApplySavedPlacement();
        }
        else
        {
            _placementTracker.EnsureVisibleOnAvailableScreen();
        }
        UpdateResponsiveLayout();
    }

    internal void FlushWindowPlacement()
    {
        _placementTracker?.FlushSave();
    }

    private double? GetSplitPaneTopRatio()
    {
        if (MainSplitGrid.RowDefinitions.Count < 3) return null;
        double top = MainSplitGrid.RowDefinitions[0].ActualHeight;
        double bottom = MainSplitGrid.RowDefinitions[2].ActualHeight;
        double total = top + bottom;
        if (total <= 100) return null;
        return Math.Round(Math.Clamp(top / total, 0.2, 0.8), 3);
    }

    private void ApplySplitPaneTopRatio(double topRatio)
    {
        if (MainSplitGrid.RowDefinitions.Count < 3) return;
        double clamped = Math.Clamp(topRatio, 0.2, 0.8);
        MainSplitGrid.RowDefinitions[0].Height = new GridLength(clamped, GridUnitType.Star);
        MainSplitGrid.RowDefinitions[2].Height = new GridLength(1.0 - clamped, GridUnitType.Star);
    }

    private void MainGridSplitter_DragCompleted(object? sender, VectorEventArgs e)
    {
        _placementTracker?.NotifyCustomLayoutChanged();
    }

    public void SyncThemeToggleState()
    {
        if (DarkModeToggleSwitch is null) return;
        _isSuppressingEvents = true;
        DarkModeToggleSwitch.IsChecked = _app?.IsDarkModeEnabled ?? (ActualThemeVariant == ThemeVariant.Dark);
        _isSuppressingEvents = false;
    }

    private void UpdateResponsiveLayout()
    {
        double w = Bounds.Width > 0 ? Bounds.Width : Width;
        if (double.IsNaN(w) || w <= 0) w = 1060;

        bool isCompactHeader = w <= CompactHeaderMaxWidth;
        if (GamingDeviceManagerBadge is not null)
        {
            GamingDeviceManagerBadge.IsVisible = !isCompactHeader;
        }
        if (BottomPanelTitle is not null)
        {
            BottomPanelTitle.MaxWidth = Math.Clamp(w * 0.42, 170, 480);
        }

        UpdateTabHintVisibility(w);
        UpdateResponsiveScrollBarMetrics();
    }

    private void UpdateTabHintVisibility(double? windowWidth = null)
    {
        if (ListSelectionHintText is null) return;

        double w = windowWidth ?? (Bounds.Width > 0 ? Bounds.Width : Width);
        if (double.IsNaN(w) || w <= 0) w = 1060;

        // Calculate actual horizontal space needed by tabs + any active VR/LightGun badges + hint text + breathing room.
        double tabBarInnerWidth = (TabHeaderGrid?.Bounds.Width > 0) ? TabHeaderGrid.Bounds.Width : (w - 58);

        double tabsWidth = 0;
        if (TabButtonsPanel is not null)
        {
            foreach (var child in TabButtonsPanel.Children)
            {
                if (child.IsVisible)
                {
                    double cw = child.Bounds.Width > 0 ? child.Bounds.Width : child.DesiredSize.Width;
                    tabsWidth += (cw > 0 ? cw : 135) + TabButtonsPanel.Spacing;
                }
            }
        }
        if (tabsWidth <= 0)
        {
            tabsWidth = (UnknownDevicesTabButton?.IsVisible == true) ? 560 : 435;
        }

        double badgesWidth = 0;
        if (VrHeaderBadge?.IsVisible == true)
        {
            badgesWidth += (VrHeaderBadge.Bounds.Width > 0 ? VrHeaderBadge.Bounds.Width : 150) + 8;
        }
        if (LightGunHeaderBadge?.IsVisible == true)
        {
            badgesWidth += (LightGunHeaderBadge.Bounds.Width > 0 ? LightGunHeaderBadge.Bounds.Width : 150) + 8;
        }

        // Hide the hint text whenever remaining space is tight (e.g., at ~860 DIPs or smaller when 4 tabs are shown)
        // so it never crowds or overlaps the tab/filter buttons; show it whenever comfortable space is available.
        const double hintRequiredWidth = 235.0; // hint text (~175px) + generous gap (~60px)
        double remainingSpace = tabBarInnerWidth - tabsWidth - badgesWidth;
        ListSelectionHintText.IsVisible = remainingSpace >= hintRequiredWidth;
    }

    private void UpdateResponsiveScrollBarMetrics()
    {
        if (Application.Current is null) return;

        double w = Bounds.Width > 0 ? Bounds.Width : Width;
        double h = Bounds.Height > 0 ? Bounds.Height : Height;
        if (double.IsNaN(w) || w <= 0) w = 1060;
        if (double.IsNaN(h) || h <= 0) h = 780;

        // Scale scrollbar thickness down smoothly as the window becomes smaller
        double scale = Math.Clamp(Math.Min(w / 1060.0, h / 780.0), 0.45, 1.0);
        double trackThickness = Math.Round(4.5 + 4.5 * scale, 1);  // 9.0px -> ~6.5px at min size
        double thumbThickness = Math.Round(2.5 + 2.8 * scale, 1);  // 5.3px -> ~3.8px at min size
        double minThumbLength = Math.Round(14.0 + 12.0 * scale, 1);
        var thumbRadius = new CornerRadius(Math.Round(thumbThickness * 0.5, 1));

        Application.Current.Resources["AppScrollBarThickness"] = trackThickness;
        Application.Current.Resources["AppScrollBarThumbThickness"] = thumbThickness;
        Application.Current.Resources["AppScrollBarMinThumbLength"] = minThumbLength;
        Application.Current.Resources["AppScrollBarThumbCornerRadius"] = thumbRadius;
    }

    private void StartLiveMonitoring()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        if (_rawInputMonitor is null)
        {
            try
            {
                _rawInputMonitor = new RawInputActivityMonitor();
                _rawInputMonitor.Start();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"RawInput monitor could not start: {ex.Message}");
            }
        }

        if (!_livePollTimer.IsEnabled)
        {
            _livePollTimer.Start();
        }

        if (_telemetryService is null)
        {
            _telemetryService = new HardwareTelemetryService();
        }

        if (!_telemetryTimer.IsEnabled)
        {
            _telemetryTimer.Start();
        }

        _ = PollHardwareTelemetryAsync();
    }

    internal void StopLiveMonitoring()
    {
        _livePollTimer.Stop();
        _telemetryTimer.Stop();
        StopActiveMediaPreviews();
        if (_rawInputMonitor is not null)
        {
            if (OperatingSystem.IsWindows())
            {
                _rawInputMonitor.Dispose();
            }
            _rawInputMonitor = null;
        }
        if (_telemetryService is not null)
        {
            if (OperatingSystem.IsWindows())
            {
                _telemetryService.Dispose();
            }
            _telemetryService = null;
        }
    }

    private void StopActiveAudioPreview()
    {
        if (_audioMonitor is not null)
        {
            if (OperatingSystem.IsWindows())
            {
                _audioMonitor.Dispose();
            }
            _audioMonitor = null;
        }
        _activeAudioDeviceId = null;
    }

    private void StopActiveCameraPreview()
    {
        if (_cameraPreview is not null)
        {
            if (OperatingSystem.IsWindows())
            {
                _cameraPreview.Dispose();
            }
            _cameraPreview = null;
        }
        _activeCameraDeviceId = null;
        _lastCameraFrameSeq = 0;

        if (_activeCameraBinding is not null)
        {
            _activeCameraBinding.VideoImage.Source = null;
            _activeCameraBinding.VideoImage.IsVisible = false;
            _activeCameraBinding.FallbackArtwork.IsVisible = true;
            _activeCameraBinding.OverlayBadge.IsVisible = false;
        }

        _cameraBitmap?.Dispose();
        _cameraBitmap = null;
    }

    private void StopActiveMediaPreviews()
    {
        StopActiveAudioPreview();
        StopActiveCameraPreview();
    }

    public void UpdateDeviceSnapshot(DeviceSnapshot snapshot, string? defaultControllerId)
    {
        _snapshot = snapshot;
        _defaultControllerId = defaultControllerId;

        // If previously selected device no longer exists in the active tab, clear selection cleanly.
        if (_selectedDeviceId is not null && GetCurrentTabDevices().All(d => !string.Equals(d.Id, _selectedDeviceId, StringComparison.OrdinalIgnoreCase)))
        {
            _selectedDeviceId = null;
        }

        UpdateTabCounts();
        RenderCategoryFilterChips();
        RenderDeviceList();
        RenderBottomPanel();
        UpdateSummaryStatus();
    }

    // Backwards-compatible overload used if only controllers are updated.
    public void UpdateControllers(IReadOnlyList<ControllerDevice> controllers, string? defaultControllerId)
    {
        UpdateDeviceSnapshot(_snapshot with { GameControllers = controllers }, defaultControllerId);
    }

    public void SetStatus(string message, bool isError)
    {
        StatusTextBlock.Text = message;
        if (isError)
        {
            StatusTextBlock.Foreground = new SolidColorBrush(Color.Parse("#EF4444"));
        }
        else
        {
            StatusTextBlock.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    public async Task<LockingAppsDialogResult?> ShowLockingAppsDialogAsync(
        ControllerDevice controller,
        DeviceToggleResult? failureResult,
        bool inspectOnly)
    {
        SetStatus($"Scanning for applications locking {controller.Name}...", isError: false);
        var lockingApps = await ControllerDeviceService.FindLockingAppsAsync(
            controller,
            failureResult?.VetoType,
            failureResult?.VetoName);

        var dialog = new LockingAppsDialog(controller, failureResult, lockingApps, inspectOnlyMode: inspectOnly);
        if (_app?.AppIcon is not null)
        {
            dialog.Icon = _app.AppIcon;
        }

        var dialogResult = await dialog.ShowDialog<LockingAppsDialogResult?>(this);
        if (dialogResult is not null)
        {
            if (dialogResult.ExplorerWasRestarted)
            {
                _app?.RestoreTrayIconAfterShellRestart();
            }

            if (dialogResult.PendingRelaunchApps.Count > 0)
            {
                foreach (var entry in dialogResult.PendingRelaunchApps)
                {
                    if (!_pendingRelaunchApps.Any(e =>
                        string.Equals(e.ExecutablePath, entry.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
                    {
                        _pendingRelaunchApps.Add(entry);
                    }
                }

                UpdateRelaunchBanner();
            }
        }

        return dialogResult;
    }

    private void UpdateRelaunchBanner()
    {
        if (_pendingRelaunchApps.Count == 0)
        {
            RelaunchBanner.IsVisible = false;
            return;
        }

        string names = string.Join(", ", _pendingRelaunchApps.Select(a => a.DisplayName));
        RelaunchBannerText.Text = $"Closed to release device lock: {names}";
        RelaunchBanner.IsVisible = true;
    }

    private IReadOnlyList<ControllerDevice> GetCurrentTabDevices() => _activeTab switch
    {
        DeviceListTab.GameControllers => _snapshot.GameControllers,
        DeviceListTab.AllInputDevices => _snapshot.InputDevices,
        DeviceListTab.AllDevices => _snapshot.AllDevices,
        DeviceListTab.UnknownDevices => _snapshot.UnknownDevices,
        _ => _snapshot.GameControllers
    };

    private ControllerDevice? GetSelectedDevice()
    {
        if (string.IsNullOrWhiteSpace(_selectedDeviceId))
        {
            return null;
        }

        return GetCurrentTabDevices().FirstOrDefault(d =>
            string.Equals(d.Id, _selectedDeviceId, StringComparison.OrdinalIgnoreCase));
    }

    private void UpdateTabCounts()
    {
        bool showDisc = ShowDisconnectedToggleSwitch.IsChecked ?? true;
        int gcCount = _snapshot.GameControllers.Count(d => showDisc || d.IsConnected);
        int inCount = _snapshot.InputDevices.Count(d => showDisc || d.IsConnected);
        int allCount = _snapshot.AllDevices.Count(d => showDisc || d.IsConnected);
        int unknownCount = _snapshot.UnknownDevices.Count(d => showDisc || d.IsConnected);

        GameControllersTabButton.Content = $"Game Controllers ({gcCount})";
        AllInputDevicesTabButton.Content = $"All Input Devices ({inCount})";
        AllDevicesTabButton.Content = $"All Devices ({allCount})";
        UnknownDevicesTabButton.Content = $"⚠ Unknown ({unknownCount})";
        UnknownDevicesTabButton.IsVisible = unknownCount > 0;

        if (_activeTab == DeviceListTab.UnknownDevices && unknownCount == 0)
        {
            _activeTab = DeviceListTab.GameControllers;
            _selectedDeviceId = null;
            UpdateTabButtonStyles();
        }

        int lightGunCount = _snapshot.InputDevices.Count(d => d.IsLightGun && d.IsConnected);
        if (lightGunCount > 0)
        {
            LightGunHeaderBadge.IsVisible = true;
            LightGunHeaderBadgeText.Text = lightGunCount > 1
                ? $"🎯 {lightGunCount}P Light Guns Active"
                : "🎯 1 Light Gun Active";
        }
        else
        {
            LightGunHeaderBadge.IsVisible = false;
        }

        // Keep VR completely low-key: only show the VR header badge when VR hardware is actually connected.
        var connectedVr = _snapshot.InputDevices.Where(d => d.IsVrDevice && d.IsConnected).ToList();
        if (connectedVr.Count > 0)
        {
            int hmdCount = connectedVr.Count(d => string.Equals(d.VrRole, "Headset", StringComparison.OrdinalIgnoreCase));
            int ctrlCount = connectedVr.Count(d => string.Equals(d.VrRole, "Motion Controller", StringComparison.OrdinalIgnoreCase));
            VrHeaderBadge.IsVisible = true;
            VrHeaderBadgeText.Text = (hmdCount, ctrlCount) switch
            {
                (> 0, > 0) => $"🥽 {hmdCount} VR HMD • {ctrlCount} Ctrl{(ctrlCount == 1 ? "" : "s")}",
                (> 0, 0) => hmdCount == 1 ? "🥽 VR Headset Connected" : $"🥽 {hmdCount} VR Headsets",
                (0, > 0) => $"🥽 {ctrlCount} VR Control{(ctrlCount == 1 ? "" : "s")}",
                _ => $"🥽 {connectedVr.Count} VR Device{(connectedVr.Count == 1 ? "" : "s")}"
            };
        }
        else
        {
            VrHeaderBadge.IsVisible = false;
        }

        Dispatcher.UIThread.Post(() => UpdateTabHintVisibility(), DispatcherPriority.Loaded);
    }

    private void UpdateTabButtonStyles()
    {
        ApplyTabStyle(GameControllersTabButton, _activeTab == DeviceListTab.GameControllers);
        ApplyTabStyle(AllInputDevicesTabButton, _activeTab == DeviceListTab.AllInputDevices);
        ApplyTabStyle(AllDevicesTabButton, _activeTab == DeviceListTab.AllDevices);
        ApplyTabStyle(UnknownDevicesTabButton, _activeTab == DeviceListTab.UnknownDevices, isWarningTab: true);
    }

    private static void ApplyTabStyle(Button btn, bool active, bool isWarningTab = false)
    {
        if (active)
        {
            btn.Background = new SolidColorBrush(Color.Parse(isWarningTab ? "#D97706" : "#2563EB"));
            btn.Foreground = Brushes.White;
            btn.BorderBrush = new SolidColorBrush(Color.Parse(isWarningTab ? "#FBBF24" : "#60A5FA"));
            btn.BorderThickness = new Thickness(1);
        }
        else if (isWarningTab)
        {
            btn.Background = new SolidColorBrush(Color.FromArgb(26, 245, 158, 11));
            btn.Foreground = new SolidColorBrush(Color.Parse("#F59E0B"));
            btn.BorderBrush = new SolidColorBrush(Color.FromArgb(120, 245, 158, 11));
            btn.BorderThickness = new Thickness(1);
        }
        else
        {
            btn.ClearValue(BackgroundProperty);
            btn.ClearValue(ForegroundProperty);
            btn.BorderBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));
            btn.BorderThickness = new Thickness(1);
        }
    }

    private void RenderCategoryFilterChips()
    {
        CategoryFilterChipsPanel.Children.Clear();

        if (_activeTab is DeviceListTab.GameControllers or DeviceListTab.UnknownDevices)
        {
            CategoryFilterBar.IsVisible = false;
            _activeCategoryFilter = null;
            return;
        }

        CategoryFilterBar.IsVisible = true;
        var source = GetCurrentTabDevices();
        bool showDisc = ShowDisconnectedToggleSwitch.IsChecked ?? true;
        var visibleSource = source.Where(d => showDisc || d.IsConnected).ToList();

        (string Label, DeviceCategory? Category)[] chips = _activeTab == DeviceListTab.AllInputDevices
            ? [
                ("All Input", null),
                ("Light Guns", DeviceCategory.LightGun),
                ("VR Gear", DeviceCategory.VrDevice),
                ("Game Controllers", DeviceCategory.GameController),
                ("Keyboards", DeviceCategory.Keyboard),
                ("Mice & Pointers", DeviceCategory.Mouse),
                ("Stylus & Touch", DeviceCategory.TouchPen),
                ("Smart / IoT", DeviceCategory.SmartIoT)
            ]
            : [
                ("All Hardware", null),
                ("GPUs", DeviceCategory.Gpu),
                ("CPUs", DeviceCategory.Processor),
                ("Controllers", DeviceCategory.GameController),
                ("Light Guns", DeviceCategory.LightGun),
                ("VR Gear", DeviceCategory.VrDevice),
                ("Displays", DeviceCategory.Monitor),
                ("Audio", DeviceCategory.HeadsetAudio),
                ("Keyboards", DeviceCategory.Keyboard),
                ("Mice & Pointers", DeviceCategory.Mouse),
                ("Stylus & Touch", DeviceCategory.TouchPen),
                ("Smart / IoT", DeviceCategory.SmartIoT),
                ("Storage", DeviceCategory.Storage),
                ("Network", DeviceCategory.Network),
                ("Bluetooth", DeviceCategory.Bluetooth),
                ("USB", DeviceCategory.UsbHub),
                ("Cameras", DeviceCategory.Camera),
                ("System", DeviceCategory.System)
            ];

        foreach (var (label, category) in chips)
        {
            int count = category is null
                ? visibleSource.Count
                : visibleSource.Count(d => d.Category == category.Value);

            if (category is not null && count == 0 && category != DeviceCategory.LightGun)
            {
                continue;
            }

            bool isSelected = _activeCategoryFilter == category;
            var chip = new Button
            {
                Content = $"{label} ({count})",
                Padding = new Thickness(10, 3),
                FontSize = 11.5,
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Background = isSelected
                    ? new SolidColorBrush(Color.Parse("#2563EB"))
                    : new SolidColorBrush(Color.FromArgb(22, 128, 128, 128)),
                BorderBrush = isSelected
                    ? new SolidColorBrush(Color.Parse("#60A5FA"))
                    : new SolidColorBrush(Color.FromArgb(55, 128, 128, 128))
            };
            if (isSelected)
            {
                chip.Foreground = Brushes.White;
            }

            chip.Click += (_, _) =>
            {
                _activeCategoryFilter = category;
                RenderCategoryFilterChips();
                RenderDeviceList();
            };
            CategoryFilterChipsPanel.Children.Add(chip);
        }
    }

    private void RenderDeviceList()
    {
        DevicesPanel.Children.Clear();

        bool showDisconnected = ShowDisconnectedToggleSwitch.IsChecked ?? true;
        string query = (SearchBox.Text ?? string.Empty).Trim();

        var visible = GetCurrentTabDevices()
            .Where(d => showDisconnected || d.IsConnected)
            .Where(d => _activeCategoryFilter is null || d.Category == _activeCategoryFilter.Value)
            .Where(d => string.IsNullOrEmpty(query) || MatchesSearch(d, query))
            .ToList();

        EmptyStatePanel.IsVisible = visible.Count == 0;
        DevicesScrollViewer.IsVisible = visible.Count > 0;

        if (visible.Count == 0)
        {
            EmptyStateTitle.Text = _activeTab switch
            {
                DeviceListTab.GameControllers => "No game controllers found",
                DeviceListTab.AllInputDevices => "No input devices match the current filter",
                DeviceListTab.UnknownDevices => "No unknown devices match the current filter",
                _ => "No hardware devices match the current filter"
            };
            EmptyStateSubtitle.Text = _activeTab == DeviceListTab.GameControllers
                ? "Connect an Xbox, PlayStation, Switch, HID gamepad, flight stick, or racing wheel - or enable 'Show disconnected'."
                : "Try clearing the search query, switching category filters, or enabling 'Show disconnected'.";
        }

        foreach (var device in visible)
        {
            DevicesPanel.Children.Add(BuildDeviceCard(device));
        }

        ListSelectionHintText.Text = _selectedDeviceId is not null
            ? "Click selected row for Overview"
            : "Click a device for inspector";
        UpdateTabHintVisibility();
    }

    private static bool MatchesSearch(ControllerDevice d, string query)
    {
        return d.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               d.DriverName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               d.ConnectionType.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               (d.HardwareTag?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (d.SubTypeLabel?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (d.Manufacturer?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               (d.DeviceClass?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
               d.Id.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private Control BuildDeviceCard(ControllerDevice device)
    {
        bool isDefault = device.Category == DeviceCategory.GameController &&
                         string.Equals(device.Id, _defaultControllerId, StringComparison.OrdinalIgnoreCase);
        bool isSelected = string.Equals(device.Id, _selectedDeviceId, StringComparison.OrdinalIgnoreCase);

        var borderBrush = isSelected
            ? new SolidColorBrush(Color.Parse("#38BDF8"))
            : (isDefault
                ? new SolidColorBrush(Color.Parse("#3B82F6"))
                : new SolidColorBrush(Color.FromArgb(45, 128, 128, 128)));

        var backgroundBrush = isSelected
            ? new SolidColorBrush(Color.FromArgb(34, 56, 189, 248))
            : (device.IsConnected
                ? new SolidColorBrush(Color.FromArgb(18, 128, 128, 128))
                : new SolidColorBrush(Color.FromArgb(10, 128, 128, 128)));

        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9),
            BorderThickness = new Thickness(isSelected ? 2 : (isDefault ? 1.5 : 1)),
            BorderBrush = borderBrush,
            Background = backgroundBrush,
            Opacity = device.IsConnected ? 1.0 : 0.76,
            Cursor = new Cursor(StandardCursorType.Hand)
        };

        card.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
            {
                // Ignore clicks originating inside interactive Buttons or ToggleSwitches
                if (IsInsideInteractiveControl(e.Source as Visual))
                {
                    return;
                }

                SelectDevice(isSelected ? null : device.Id);
            }
        };

        var rootGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 12
        };

        // Mini Category / Player Pill Icon on far left
        var iconBadge = BuildLeadingDeviceGlyph(device);
        Grid.SetColumn(iconBadge, 0);
        rootGrid.Children.Add(iconBadge);

        // Center: Name, badges, technical details
        var infoStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };

        var titleRow = new WrapPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = device.Name,
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 340,
            Margin = new Thickness(0, 0, 8, 2)
        });

        if (device.IsLightGun && device.LightGunPlayerIndex is int lgp)
        {
            titleRow.Children.Add(CreateBadge($"🎯 P{lgp} Light Gun", "#F43F5E"));
        }
        else if (device.IsVrDevice)
        {
            string vrTag = device.VrRole switch
            {
                "Headset" => "🥽 VR Headset",
                "Motion Controller" => "🕹 VR Controller",
                "Tracker / Base Station" => "📡 VR Tracker",
                _ => "🥽 VR Gear"
            };
            titleRow.Children.Add(CreateBadge(vrTag, "#8B5CF6"));
        }
        else if (device.Category == DeviceCategory.GameController && device.ControllerOrder is int order)
        {
            titleRow.Children.Add(CreateBadge($"P{order}", GetPlayerHex(order)));
        }

        titleRow.Children.Add(CreateBadge(
            device.IsConnected ? "Connected" : "Disconnected",
            device.IsConnected ? "#16A34A" : "#6B7280"));

        titleRow.Children.Add(CreateBadge(
            device.IsEnabled ? "Enabled" : "Disabled",
            device.IsEnabled ? "#2563EB" : "#DC2626"));

        if (!string.IsNullOrWhiteSpace(device.SubTypeLabel) && !device.IsLightGun && !device.IsVrDevice)
        {
            titleRow.Children.Add(CreateBadge(device.SubTypeLabel, GetCategoryBadgeHex(device.Category)));
        }

        if (device.IsUsbDeviceTarget && device.Category == DeviceCategory.GameController)
        {
            titleRow.Children.Add(CreateBadge("USB Unplug Mode", "#0D9488"));
        }

        if (isDefault)
        {
            titleRow.Children.Add(CreateBadge("★ Default", "#D97706"));
        }

        if (device.Category == DeviceCategory.GameController && _app?.IsDisableOnCloseEnabled(device.Id) == true)
        {
            titleRow.Children.Add(CreateBadge("⏻ Disable on Close", "#8B5CF6"));
        }

        if (device.NeedsRestart)
        {
            titleRow.Children.Add(CreateBadge("Handle Locked", "#EA580C"));
        }
        else if (device.ProblemCode != 0 && device.ProblemCode != 22 && device.IsConnected)
        {
            titleRow.Children.Add(CreateBadge($"Code {device.ProblemCode}", "#EA580C"));
        }

        infoStack.Children.Add(titleRow);

        var detailsParts = new List<string> { device.ConnectionType, $"Driver: {device.DriverName}" };
        if (!string.IsNullOrWhiteSpace(device.DriverVersion))
        {
            detailsParts.Add($"v{device.DriverVersion}");
        }
        if (!string.IsNullOrWhiteSpace(device.HardwareTag))
        {
            detailsParts.Add(device.HardwareTag);
        }

        var detailsText = new TextBlock
        {
            Text = string.Join("  •  ", detailsParts),
            FontSize = 11.5,
            Opacity = 0.72,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        ToolTip.SetTip(detailsText, $"{detailsText.Text}\n{device.DeviceDescription}\nInstance ID: {device.Id}");
        infoStack.Children.Add(detailsText);

        Grid.SetColumn(infoStack, 1);
        rootGrid.Children.Add(infoStack);

        // Right: Action Controls
        var actionsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (device.IsConnected && (device.Category is DeviceCategory.GameController or DeviceCategory.LightGun or DeviceCategory.VrDevice or DeviceCategory.Mouse or DeviceCategory.Keyboard or DeviceCategory.TouchPen or DeviceCategory.SmartIoT))
        {
            var locksButton = new Button
            {
                Content = "Apps",
                Padding = new Thickness(8, 4),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(locksButton, "Find running apps currently holding an open handle to this device");
            locksButton.Click += async (_, _) =>
            {
                locksButton.IsEnabled = false;
                try
                {
                    var dialogResult = await ShowLockingAppsDialogAsync(device, null, inspectOnly: true);
                    if (dialogResult is not null && dialogResult.DisabledSuccessfully && _app is not null)
                    {
                        await _app.RefreshAllDevicesAsync();
                        SetStatus($"Disabled {device.Name} (no restart required).", isError: false);
                    }
                    else
                    {
                        SetStatus("Handle scan complete.", isError: false);
                    }
                }
                finally
                {
                    locksButton.IsEnabled = true;
                }
            };
            actionsPanel.Children.Add(locksButton);
        }

        if (device.Category == DeviceCategory.GameController && _activeTab == DeviceListTab.GameControllers)
        {
            var defaultButton = new Button
            {
                Content = isDefault ? "Default" : "Set Default",
                IsEnabled = !isDefault,
                Padding = new Thickness(9, 4),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(defaultButton, "Use this controller for the tray menu's quick enable/disable toggle");
            defaultButton.Click += (_, _) => _app?.SetDefaultController(device.Id);
            actionsPanel.Children.Add(defaultButton);
        }

        if (device.IsDisableable || !device.IsEnabled)
        {
            var toggleSwitch = new ToggleSwitch
            {
                IsChecked = device.IsEnabled,
                OnContent = "Enabled",
                OffContent = "Disabled",
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 100
            };

            toggleSwitch.IsCheckedChanged += async (_, _) =>
            {
                if (_app is null) return;
                bool targetState = toggleSwitch.IsChecked ?? false;
                if (targetState == device.IsEnabled) return;

                // Safety prompt before disabling critical system, primary display, or primary input (keyboard/mouse/touchpad) hardware.
                // Gaming devices (controllers, light guns, arcade trackballs/spinners) never trigger this prompt.
                if (!targetState && (device.IsSystemCritical || device.IsPrimaryDisplay || device.IsPrimaryInput))
                {
                    bool confirmed = await ConfirmCriticalDisableAsync(device);
                    if (!confirmed)
                    {
                        toggleSwitch.IsChecked = device.IsEnabled;
                        return;
                    }
                }

                // Release our own live mic/camera preview handle BEFORE disabling so Windows does not see a handle lock!
                if (!targetState)
                {
                    if (string.Equals(_activeAudioDeviceId, device.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        StopActiveAudioPreview();
                    }
                    if (string.Equals(_activeCameraDeviceId, device.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        StopActiveCameraPreview();
                    }
                }

                toggleSwitch.IsEnabled = false;
                try
                {
                    await _app.SetControllerEnabledAsync(device, targetState);
                }
                finally
                {
                    toggleSwitch.IsEnabled = true;
                }
            };
            actionsPanel.Children.Add(toggleSwitch);
        }
        else
        {
            actionsPanel.Children.Add(CreateBadge("Protected", "#64748B"));
        }

        Grid.SetColumn(actionsPanel, 2);
        rootGrid.Children.Add(actionsPanel);

        card.Child = rootGrid;
        return card;
    }

    private static Border BuildLeadingDeviceGlyph(ControllerDevice device)
    {
        string glyph = device.Category switch
        {
            DeviceCategory.GameController => device.Style switch
            {
                ControllerStyle.RacingWheel => "🏎",
                ControllerStyle.FlightStick => "✈",
                ControllerStyle.ArcadeStick => "🕹",
                ControllerStyle.VrController => "🥽",
                _ => "🎮"
            },
            DeviceCategory.LightGun => "🎯",
            DeviceCategory.VrDevice => device.VrRole switch
            {
                "Motion Controller" => "🕹",
                "Tracker / Base Station" => "📡",
                _ => "🥽"
            },
            DeviceCategory.Keyboard => "⌨",
            DeviceCategory.Mouse => (device.SubTypeLabel ?? "").Contains("Pointer", StringComparison.OrdinalIgnoreCase) ||
                                    (device.SubTypeLabel ?? "").Contains("Presenter", StringComparison.OrdinalIgnoreCase)
                ? "🔦"
                : "🖱",
            DeviceCategory.TouchPen => (device.SubTypeLabel ?? "").Contains("Deck", StringComparison.OrdinalIgnoreCase) ||
                                       (device.SubTypeLabel ?? "").Contains("Dial", StringComparison.OrdinalIgnoreCase)
                ? "🎛"
                : "✏",
            DeviceCategory.SmartIoT => (device.SubTypeLabel ?? "").Contains("Ring", StringComparison.OrdinalIgnoreCase)
                ? "💍"
                : ((device.SubTypeLabel ?? "").Contains("Wearable", StringComparison.OrdinalIgnoreCase) ? "⌚" : "📡"),
            DeviceCategory.Gpu => "⚡",
            DeviceCategory.Processor => "⚙",
            DeviceCategory.Monitor => "🖥",
            DeviceCategory.HeadsetAudio => "🎧",
            DeviceCategory.Storage => "💾",
            DeviceCategory.Network => "🌐",
            DeviceCategory.Bluetooth => "ᛒ",
            DeviceCategory.UsbHub => "🔌",
            DeviceCategory.Camera => "📷",
            DeviceCategory.Unknown => "⚠",
            _ => "⬡"
        };

        string hex = device.IsLightGun && device.LightGunPlayerIndex is int p
            ? GetPlayerHex(p)
            : (device.Category == DeviceCategory.GameController && device.ControllerOrder is int o
                ? GetPlayerHex(o)
                : GetCategoryBadgeHex(device.Category));
        var col = Color.Parse(hex);

        return new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(34, col.R, col.G, col.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(110, col.R, col.G, col.B)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = glyph,
                FontSize = 15,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(col)
            }
        };
    }

    private static bool IsInsideInteractiveControl(Visual? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is Button or ToggleSwitch or CheckBox)
            {
                return true;
            }
            current = current.GetVisualParent();
        }
        return false;
    }

    private void SelectDevice(string? deviceId)
    {
        if (!string.Equals(_selectedDeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
        {
            // Immediately release any active microphone or webcam preview when deselecting or switching devices.
            StopActiveMediaPreviews();
        }

        _selectedDeviceId = deviceId;
        RenderDeviceList();
        RenderBottomPanel();
    }

    // =========================================================================
    // BOTTOM PANEL RENDERING (OVERVIEW & DETAIL MODES FOR ALL 3 TABS)
    // =========================================================================
    private void RenderBottomPanel()
    {
        _liveControllerBindings.Clear();
        _liveArtworkBindings.Clear();
        _activeDetailBinding = null;
        _activeMicBinding = null;
        _activeCameraBinding = null;

        var selected = GetSelectedDevice();
        ClearSelectionButton.IsVisible = selected is not null;
        DeviceDetailsMenuButton.IsVisible = selected is not null;
        SyncSelectedDeviceMenuState(selected);

        // Guarantee microphone / webcam deactivation whenever nothing is selected or selection no longer matches
        if (selected is null ||
            !selected.IsConnected ||
            !selected.IsEnabled ||
            !string.Equals(_activeAudioDeviceId, selected.Id, StringComparison.OrdinalIgnoreCase))
        {
            StopActiveAudioPreview();
        }

        if (selected is null ||
            !selected.IsConnected ||
            !selected.IsEnabled ||
            !string.Equals(_activeCameraDeviceId, selected.Id, StringComparison.OrdinalIgnoreCase))
        {
            StopActiveCameraPreview();
        }

        if (selected is not null)
        {
            if (selected.Category == DeviceCategory.GameController)
            {
                RenderSelectedControllerDetail(selected);
            }
            else
            {
                RenderSelectedDeviceDetail(selected);
            }
            return;
        }

        switch (_activeTab)
        {
            case DeviceListTab.GameControllers:
                RenderGameControllersOverview();
                break;
            case DeviceListTab.AllInputDevices:
                RenderInputDevicesOverview();
                break;
            case DeviceListTab.AllDevices:
                RenderAllDevicesOverview();
                break;
            case DeviceListTab.UnknownDevices:
                RenderUnknownDevicesOverview();
                break;
        }
    }

    private void RenderGameControllersOverview()
    {
        var activeControllers = _snapshot.GameControllers
            .Where(c => c.IsConnected && c.IsEnabled)
            .OrderBy(c => c.ControllerOrder ?? 99)
            .ToList();

        BottomPanelTitle.Text = $"Live Connected & Enabled Controllers ({activeControllers.Count})";
        BottomPanelSubtitle.Text = "Press buttons or move sticks to see which controller is which • Click any controller for full details";
        LivePollingBadge.IsVisible = true;
        LivePollingBadgeText.Text = "● LIVE 40Hz INPUT";

        if (activeControllers.Count == 0)
        {
            BottomPanelContent.Content = BuildCenteredOverviewEmpty(
                "No Active Game Controllers",
                "Connect and enable a game controller to see live interactive visuals, analog stick tracking, trigger pressure, and button highlights in player order.");
            return;
        }

        var wrap = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 12,
            LineSpacing = 12
        };

        int fallbackIdx = 1;
        foreach (var ctrl in activeControllers)
        {
            int order = ctrl.ControllerOrder ?? fallbackIdx++;
            var accent = ControllerVisualizerControl.GetPlayerAccentColor(order);
            var defaultBorder = Color.FromArgb(65, 128, 128, 128);

            var cardBorder = new Border
            {
                Width = 285,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10),
                BorderThickness = new Thickness(1.6),
                BorderBrush = new SolidColorBrush(defaultBorder),
                Background = new SolidColorBrush(Color.FromArgb(24, 15, 23, 42)),
                Cursor = new Cursor(StandardCursorType.Hand)
            };

            cardBorder.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(cardBorder).Properties.IsLeftButtonPressed && !IsInsideInteractiveControl(e.Source as Visual))
                {
                    SelectDevice(ctrl.Id);
                }
            };

            var stack = new StackPanel { Spacing = 6 };

            // Top card bar: Player order + Name + Connection
            var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 7 };
            var orderBadge = CreateBadge($"P{order}", GetPlayerHex(order));
            Grid.SetColumn(orderBadge, 0);
            headerGrid.Children.Add(orderBadge);

            var nameText = new TextBlock
            {
                Text = ctrl.Name,
                FontSize = 12.5,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(nameText, 1);
            headerGrid.Children.Add(nameText);

            var rumbleBtn = new Button
            {
                Content = "Rumble",
                Padding = new Thickness(7, 2),
                FontSize = 10.5,
                IsVisible = false,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(rumbleBtn, "Send a short vibration pulse to identify this physical controller");
            rumbleBtn.Click += async (_, _) =>
            {
                if (_latestLiveStates.TryGetValue(ctrl.Id, out var st) && st.SupportsRumble && OperatingSystem.IsWindows())
                {
                    rumbleBtn.IsEnabled = false;
                    try { await ControllerInputService.TriggerRumblePulseAsync(st.SlotIndex); }
                    finally { rumbleBtn.IsEnabled = true; }
                }
            };
            Grid.SetColumn(rumbleBtn, 2);
            headerGrid.Children.Add(rumbleBtn);
            stack.Children.Add(headerGrid);

            // Live Interactive Vector Controller Visualizer
            var visualizer = new ControllerVisualizerControl
            {
                Height = 148,
                ControllerStyle = ctrl.Style,
                PlayerOrder = order,
                IsDeviceConnected = ctrl.IsConnected,
                IsDeviceEnabled = ctrl.IsEnabled
            };
            if (_latestLiveStates.TryGetValue(ctrl.Id, out var initialState))
            {
                visualizer.UpdateState(initialState);
            }
            stack.Children.Add(visualizer);

            // Bottom live telemetry line
            var footerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
            var activeInputsText = new TextBlock
            {
                Text = "Idle - press any button or move stick",
                FontSize = 11,
                Opacity = 0.72,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(activeInputsText, 0);
            footerGrid.Children.Add(activeInputsText);

            var slotInfoText = new TextBlock
            {
                Text = ctrl.ConnectionType,
                FontSize = 10.5,
                FontWeight = FontWeight.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 110,
                Foreground = new SolidColorBrush(accent)
            };
            Grid.SetColumn(slotInfoText, 1);
            footerGrid.Children.Add(slotInfoText);
            stack.Children.Add(footerGrid);

            cardBorder.Child = stack;
            wrap.Children.Add(cardBorder);

            _liveControllerBindings.Add(new LiveControllerCardBinding(
                ctrl, cardBorder, visualizer, activeInputsText, slotInfoText, rumbleBtn, defaultBorder, accent));
        }

        BottomPanelContent.Content = wrap;
    }

    private void RenderSelectedControllerDetail(ControllerDevice ctrl)
    {
        int order = ctrl.ControllerOrder ?? 0;
        BottomPanelTitle.Text = ctrl.Name;
        BottomPanelSubtitle.Text = $"{ctrl.SubTypeLabel ?? "Game Controller"}  •  {(order > 0 ? $"Player #{order}" : "Inactive")}  •  {ctrl.ConnectionType}";
        LivePollingBadge.IsVisible = ctrl.IsConnected && ctrl.IsEnabled;
        LivePollingBadgeText.Text = "● LIVE TELEMETRY";

        var root = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("1.05*,1.25*"),
            ColumnSpacing = 18
        };

        // LEFT: Large Hero Interactive Controller Visualizer + Live Telemetry
        var leftCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)),
            Background = new SolidColorBrush(Color.FromArgb(24, 15, 23, 42))
        };

        var leftStack = new StackPanel { Spacing = 8 };
        var visualizer = new ControllerVisualizerControl
        {
            Height = 195,
            ControllerStyle = ctrl.Style,
            PlayerOrder = order > 0 ? order : 1,
            IsDeviceConnected = ctrl.IsConnected,
            IsDeviceEnabled = ctrl.IsEnabled
        };
        if (_latestLiveStates.TryGetValue(ctrl.Id, out var initialState))
        {
            visualizer.UpdateState(initialState);
        }
        leftStack.Children.Add(visualizer);

        var liveInputsText = new TextBlock
        {
            Text = ctrl.IsConnected && ctrl.IsEnabled
                ? "Active Inputs: None (press buttons or move sticks)"
                : (ctrl.IsConnected ? "Controller is currently disabled" : "Controller is disconnected"),
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        leftStack.Children.Add(liveInputsText);

        var stickReadoutText = new TextBlock
        {
            Text = "LS (0.00, 0.00)   •   RS (0.00, 0.00)   •   LT 0%   •   RT 0%",
            FontSize = 11,
            Opacity = 0.72,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        leftStack.Children.Add(stickReadoutText);

        var leftActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 8,
            Margin = new Thickness(0, 4, 0, 0)
        };

        var apiSlotText = new TextBlock
        {
            Text = ctrl.IsConnected && ctrl.IsEnabled ? "Polling XInput / WinMM..." : "Offline",
            FontSize = 11,
            Opacity = 0.72,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        var rumbleBtn = new Button
        {
            Content = "Test Rumble",
            Padding = new Thickness(12, 4),
            FontSize = 11.5,
            IsVisible = false
        };
        rumbleBtn.Click += async (_, _) =>
        {
            if (_latestLiveStates.TryGetValue(ctrl.Id, out var st) && st.SupportsRumble && OperatingSystem.IsWindows())
            {
                rumbleBtn.IsEnabled = false;
                try { await ControllerInputService.TriggerRumblePulseAsync(st.SlotIndex); }
                finally { rumbleBtn.IsEnabled = true; }
            }
        };

        leftActions.Children.Add(rumbleBtn);
        leftActions.Children.Add(apiSlotText);
        leftStack.Children.Add(leftActions);

        leftCard.Child = leftStack;
        Grid.SetColumn(leftCard, 0);
        root.Children.Add(leftCard);

        // RIGHT: Comprehensive Driver & Hardware Spec Inspector
        var rightPanel = BuildDeviceDetailMetadataPanel(ctrl, isController: true);
        Grid.SetColumn(rightPanel, 1);
        root.Children.Add(rightPanel);

        _activeDetailBinding = new LiveControllerDetailBinding(
            ctrl, visualizer, liveInputsText, stickReadoutText, apiSlotText, rumbleBtn);

        BottomPanelContent.Content = root;
    }

    private void RenderInputDevicesOverview()
    {
        var lightGuns = _snapshot.InputDevices.Where(d => d.IsLightGun).ToList();
        var connectedGuns = lightGuns.Where(d => d.IsConnected).ToList();
        var connectedVr = _snapshot.InputDevices.Where(d => d.IsVrDevice && d.IsConnected).ToList();
        var rawMice = _snapshot.RawInputEndpoints.Where(r => r.Kind == "Mouse").ToList();
        var rawLightGuns = _snapshot.RawInputEndpoints.Where(r => r.IsLikelyLightGun).ToList();

        BottomPanelTitle.Text = connectedVr.Count > 0
            ? "Gaming Input, VR & Light Gun Hub"
            : "Gaming Input & Multiplayer Light Gun Hub";
        BottomPanelSubtitle.Text = connectedVr.Count > 0
            ? $"{connectedVr.Count} VR device(s) connected • {rawMice.Count} Raw Input mouse/pointer endpoint(s) active • Click any device for details"
            : $"{rawMice.Count} Raw Input mouse/pointer endpoint(s) active • Click any device above for full hardware & driver details";
        LivePollingBadge.IsVisible = true;
        LivePollingBadgeText.Text = connectedGuns.Count >= 2
            ? $"🎯 {connectedGuns.Count}P LIGHT GUNS READY"
            : (connectedVr.Count > 0 ? $"🥽 VR ACTIVE ({connectedVr.Count})" : "● RAW INPUT ACTIVE");

        var mainStack = new StackPanel { Spacing = 12 };

        // 0. Connected VR Headset & Motion Controls Hub (strictly hidden / low-key when no VR gear is connected!)
        if (connectedVr.Count > 0)
        {
            mainStack.Children.Add(BuildConnectedVrHubBanner(connectedVr));
        }

        // 1. Multiplayer Light Gun Detection Section
        var lgBanner = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10),
            BorderThickness = new Thickness(1.4),
            BorderBrush = new SolidColorBrush(connectedGuns.Count > 0 ? Color.Parse("#FB7185") : Color.FromArgb(65, 244, 63, 94)),
            Background = new SolidColorBrush(Color.FromArgb(24, 244, 63, 94))
        };

        var lgStack = new StackPanel { Spacing = 8 };
        var lgHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        lgHeader.Children.Add(new TextBlock
        {
            Text = connectedGuns.Count > 0
                ? $"🎯 Multiplayer Light Gun Detection - {connectedGuns.Count} Gun(s) Connected ({lightGuns.Count} Installed)"
                : "🎯 Multiplayer Light Gun Detection (Sinden • GUN4IR • AimTrak • OpenFIRE • RetroShooter • DolphinBar)",
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });

        var readinessBadge = CreateBadge(
            connectedGuns.Count >= 2
                ? $"{connectedGuns.Count}P Multi-Gun Ready"
                : (rawMice.Count >= 2 ? $"{rawMice.Count} Independent Raw Mice" : "1 Raw Pointer"),
            connectedGuns.Count >= 2 ? "#16A34A" : "#F59E0B");
        Grid.SetColumn(readinessBadge, 1);
        lgHeader.Children.Add(readinessBadge);
        lgStack.Children.Add(lgHeader);

        if (lightGuns.Count > 0)
        {
            var gunsWrap = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 10 };
            foreach (var gun in lightGuns)
            {
                gunsWrap.Children.Add(BuildLiveLightGunCard(gun));
            }
            lgStack.Children.Add(gunsWrap);
        }
        else
        {
            lgStack.Children.Add(new TextBlock
            {
                Text = $"No dedicated light guns currently detected. Raw Input sees {rawMice.Count} mouse endpoint(s) and {rawLightGuns.Count} light gun HID endpoint(s). Plug in 1–4 light guns to automatically track Player 1–4 assignment, trigger fire, and aim coordinates.",
                FontSize = 11.5,
                Opacity = 0.78,
                TextWrapping = TextWrapping.Wrap
            });
        }

        lgBanner.Child = lgStack;
        mainStack.Children.Add(lgBanner);

        // 2. Input Arsenal Summary Cards
        var summaryWrap = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 10 };
        summaryWrap.Children.Add(BuildCategorySummaryCard("Game Controllers", DeviceCategory.GameController, _snapshot.InputDevices));
        summaryWrap.Children.Add(BuildCategorySummaryCard("Keyboards", DeviceCategory.Keyboard, _snapshot.InputDevices));
        summaryWrap.Children.Add(BuildCategorySummaryCard("Mice & Pointers", DeviceCategory.Mouse, _snapshot.InputDevices));
        summaryWrap.Children.Add(BuildCategorySummaryCard("Stylus & Touch", DeviceCategory.TouchPen, _snapshot.InputDevices));
        if (_snapshot.InputDevices.Any(d => d.Category == DeviceCategory.SmartIoT))
        {
            summaryWrap.Children.Add(BuildCategorySummaryCard("Smart Rings & IoT", DeviceCategory.SmartIoT, _snapshot.InputDevices));
        }
        mainStack.Children.Add(summaryWrap);

        BottomPanelContent.Content = mainStack;
    }

    private Border BuildLiveLightGunCard(ControllerDevice gun)
    {
        int pIdx = gun.LightGunPlayerIndex ?? 1;
        var accent = ControllerVisualizerControl.GetPlayerAccentColor(pIdx);
        var defaultBorder = Color.FromArgb(90, accent.R, accent.G, accent.B);

        var card = new Border
        {
            Width = 250,
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 8),
            BorderThickness = new Thickness(1.5),
            BorderBrush = new SolidColorBrush(defaultBorder),
            Background = new SolidColorBrush(Color.FromArgb(30, 15, 23, 42)),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        card.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) SelectDevice(gun.Id);
        };

        var stack = new StackPanel { Spacing = 5 };
        var topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        topRow.Children.Add(CreateBadge($"P{pIdx}", GetPlayerHex(pIdx)));
        topRow.Children.Add(new TextBlock
        {
            Text = gun.Name,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 175
        });
        stack.Children.Add(topRow);

        var art = new DeviceArtworkControl
        {
            Height = 112,
            Category = DeviceCategory.LightGun,
            PlayerIndex = pIdx,
            BrandHint = gun.Name,
            IsDeviceConnected = gun.IsConnected,
            IsDeviceEnabled = gun.IsEnabled
        };
        stack.Children.Add(art);

        var actText = new TextBlock
        {
            Text = gun.IsConnected
                ? $"{gun.HardwareTag ?? gun.ConnectionType} • Pull trigger to test"
                : "Disconnected",
            FontSize = 10.5,
            Opacity = 0.76,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        stack.Children.Add(actText);

        card.Child = stack;
        _liveArtworkBindings.Add(new LiveArtworkBinding(gun, card, art, actText, defaultBorder, accent));
        return card;
    }

    private Border BuildConnectedVrHubBanner(IReadOnlyList<ControllerDevice> connectedVr)
    {
        var vrRuntime = _snapshot.VrRuntime;
        int hmds = connectedVr.Count(d => string.Equals(d.VrRole, "Headset", StringComparison.OrdinalIgnoreCase));
        int ctrls = connectedVr.Count(d => string.Equals(d.VrRole, "Motion Controller", StringComparison.OrdinalIgnoreCase));
        int trackers = connectedVr.Count(d => string.Equals(d.VrRole, "Tracker / Base Station", StringComparison.OrdinalIgnoreCase));

        var summaryParts = new List<string>();
        if (hmds > 0) summaryParts.Add($"{hmds} Headset{(hmds == 1 ? "" : "s")}");
        if (ctrls > 0) summaryParts.Add($"{ctrls} Motion Controller{(ctrls == 1 ? "" : "s")}");
        if (trackers > 0) summaryParts.Add($"{trackers} Tracker{(trackers == 1 ? "" : "s")}/Base Station{(trackers == 1 ? "" : "s")}");
        if (summaryParts.Count == 0) summaryParts.Add($"{connectedVr.Count} VR Device{(connectedVr.Count == 1 ? "" : "s")}");

        var vrBanner = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10),
            BorderThickness = new Thickness(1.4),
            BorderBrush = new SolidColorBrush(Color.Parse("#8B5CF6")),
            Background = new SolidColorBrush(Color.FromArgb(26, 139, 92, 246))
        };

        var vrStack = new StackPanel { Spacing = 8 };
        var vrHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        vrHeader.Children.Add(new TextBlock
        {
            Text = $"🥽 Connected VR Hardware - {string.Join("  •  ", summaryParts)}",
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });

        var runtimeBadges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (vrRuntime?.RunningVrServices is { Count: > 0 } running)
        {
            runtimeBadges.Children.Add(CreateBadge($"● {string.Join(", ", running)} Running", "#22C55E"));
        }
        if (!string.IsNullOrWhiteSpace(vrRuntime?.ActiveOpenXrRuntime))
        {
            runtimeBadges.Children.Add(CreateBadge($"OpenXR: {vrRuntime.ActiveOpenXrRuntime}", "#8B5CF6"));
        }
        Grid.SetColumn(runtimeBadges, 1);
        vrHeader.Children.Add(runtimeBadges);
        vrStack.Children.Add(vrHeader);

        var vrWrap = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 10 };
        foreach (var vrDev in connectedVr)
        {
            vrWrap.Children.Add(BuildVrOverviewCard(vrDev));
        }
        vrStack.Children.Add(vrWrap);

        vrBanner.Child = vrStack;
        return vrBanner;
    }

    private Border BuildVrOverviewCard(ControllerDevice vrDev)
    {
        var card = new Border
        {
            Width = 248,
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 8),
            BorderThickness = new Thickness(1.4),
            BorderBrush = new SolidColorBrush(Color.FromArgb(110, 139, 92, 246)),
            Background = new SolidColorBrush(Color.FromArgb(30, 15, 23, 42)),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        card.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) SelectDevice(vrDev.Id);
        };

        var stack = new StackPanel { Spacing = 5 };
        var topRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
        string rolePill = vrDev.VrRole switch
        {
            "Headset" => "HMD",
            "Motion Controller" => "6DoF",
            "Tracker / Base Station" => "TRACK",
            _ => "VR"
        };
        var badge = CreateBadge(rolePill, "#8B5CF6");
        Grid.SetColumn(badge, 0);
        topRow.Children.Add(badge);

        var nameBlock = new TextBlock
        {
            Text = vrDev.Name,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(nameBlock, 1);
        topRow.Children.Add(nameBlock);
        stack.Children.Add(topRow);

        stack.Children.Add(new DeviceArtworkControl
        {
            Height = 108,
            Category = DeviceCategory.VrDevice,
            VrRole = vrDev.VrRole,
            BrandHint = $"{vrDev.Name} {vrDev.Manufacturer}",
            IsDeviceConnected = vrDev.IsConnected,
            IsDeviceEnabled = vrDev.IsEnabled
        });

        stack.Children.Add(new TextBlock
        {
            Text = $"{vrDev.SubTypeLabel ?? "VR Device"} • {(vrDev.IsEnabled ? vrDev.ConnectionType : "Disabled")}",
            FontSize = 10.5,
            Opacity = 0.76,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        card.Child = stack;
        return card;
    }

    private void RenderAllDevicesOverview()
    {
        var all = _snapshot.AllDevices;
        int connected = all.Count(d => d.IsConnected);
        int disabled = all.Count(d => !d.IsEnabled);
        int problems = all.Count(d => d.IsConnected && d.ProblemCode != 0 && d.ProblemCode != 22);

        BottomPanelTitle.Text = "Gaming Rig Hardware Overview";
        BottomPanelSubtitle.Text = $"{connected} active devices  •  {disabled} disabled  •  {problems} issue(s)  •  Click any card to filter or select a device above";
        LivePollingBadge.IsVisible = problems == 0;
        LivePollingBadgeText.Text = "● ALL HARDWARE HEALTHY";

        var wrap = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 10 };

        // Highlight primary hardware models directly on the overview cards!
        wrap.Children.Add(BuildCategorySummaryCard("Graphics (GPUs)", DeviceCategory.Gpu, all));
        wrap.Children.Add(BuildCategorySummaryCard("Processor (CPU)", DeviceCategory.Processor, all));
        wrap.Children.Add(BuildCategorySummaryCard("Game Controllers", DeviceCategory.GameController, all));
        if (all.Any(d => d.IsVrDevice && d.IsConnected))
        {
            wrap.Children.Add(BuildCategorySummaryCard("VR Headsets & Gear", DeviceCategory.VrDevice, all));
        }
        wrap.Children.Add(BuildCategorySummaryCard("Monitors & Displays", DeviceCategory.Monitor, all));
        wrap.Children.Add(BuildCategorySummaryCard("Gaming Audio", DeviceCategory.HeadsetAudio, all));
        wrap.Children.Add(BuildCategorySummaryCard("Keyboards", DeviceCategory.Keyboard, all));
        wrap.Children.Add(BuildCategorySummaryCard("Mice & Pointers", DeviceCategory.Mouse, all));
        if (all.Any(d => d.Category == DeviceCategory.SmartIoT && d.IsConnected))
        {
            wrap.Children.Add(BuildCategorySummaryCard("Smart Rings & IoT", DeviceCategory.SmartIoT, all));
        }
        wrap.Children.Add(BuildCategorySummaryCard("Storage & Drives", DeviceCategory.Storage, all));
        wrap.Children.Add(BuildCategorySummaryCard("Network & Wi-Fi", DeviceCategory.Network, all));
        wrap.Children.Add(BuildCategorySummaryCard("Bluetooth", DeviceCategory.Bluetooth, all));
        wrap.Children.Add(BuildCategorySummaryCard("Cameras & Webcams", DeviceCategory.Camera, all));
        wrap.Children.Add(BuildCategorySummaryCard("USB Controllers", DeviceCategory.UsbHub, all));

        BottomPanelContent.Content = wrap;
    }

    private void RenderUnknownDevicesOverview()
    {
        var unknown = _snapshot.UnknownDevices;
        int connected = unknown.Count(d => d.IsConnected);

        BottomPanelTitle.Text = $"Unknown & Missing-Driver Devices ({unknown.Count})";
        BottomPanelSubtitle.Text = $"{connected} active unknown device(s) detected • Click any item to inspect Hardware IDs for driver lookup";
        LivePollingBadge.IsVisible = unknown.Count > 0;
        LivePollingBadgeText.Text = $"⚠ {unknown.Count} NEED ATTENTION";

        if (unknown.Count == 0)
        {
            BottomPanelContent.Content = BuildCenteredOverviewEmpty(
                "No Unknown Devices",
                "All detected hardware has recognized Windows drivers installed.");
            return;
        }

        var stack = new StackPanel { Spacing = 10 };

        var infoBanner = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12, 9),
            BorderThickness = new Thickness(1.2),
            BorderBrush = new SolidColorBrush(Color.FromArgb(145, 245, 158, 11)),
            Background = new SolidColorBrush(Color.FromArgb(26, 245, 158, 11)),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = "These hardware nodes match Windows Device Manager's \"Other devices\" / Unknown class or have missing drivers (Code 28 / Code 43). Select a device to copy its Hardware IDs for driver lookup, or open Device Manager to install drivers.",
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };
        var openDmBtn = new Button
        {
            Content = "Open Device Manager",
            Padding = new Thickness(10, 5),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        openDmBtn.Click += OpenDeviceManagerButton_Click;
        Grid.SetColumn(openDmBtn, 1);
        ((Grid)infoBanner.Child).Children.Add(openDmBtn);
        stack.Children.Add(infoBanner);

        var wrap = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 10 };
        foreach (var dev in unknown)
        {
            var card = new Border
            {
                Width = 270,
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(11, 9),
                BorderThickness = new Thickness(1.2),
                BorderBrush = new SolidColorBrush(Color.FromArgb(115, 245, 158, 11)),
                Background = new SolidColorBrush(Color.FromArgb(24, 15, 23, 42)),
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            card.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) SelectDevice(dev.Id);
            };

            var cardStack = new StackPanel { Spacing = 4 };
            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
            head.Children.Add(new TextBlock
            {
                Text = dev.Name,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            var codeBadge = CreateBadge(
                dev.ProblemCode != 0 ? $"Code {dev.ProblemCode}" : "Unknown",
                "#F59E0B");
            Grid.SetColumn(codeBadge, 1);
            head.Children.Add(codeBadge);
            cardStack.Children.Add(head);

            cardStack.Children.Add(new TextBlock
            {
                Text = ControllerDeviceService.DescribeProblemCode(dev.ProblemCode),
                FontSize = 11,
                Opacity = 0.8,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            string hwidPreview = dev.HardwareIds.FirstOrDefault() ?? dev.HardwareTag ?? dev.Id;
            cardStack.Children.Add(new TextBlock
            {
                Text = hwidPreview,
                FontSize = 10.5,
                Opacity = 0.62,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            card.Child = cardStack;
            wrap.Children.Add(card);
        }

        stack.Children.Add(wrap);
        BottomPanelContent.Content = stack;
    }

    private Border BuildCategorySummaryCard(string title, DeviceCategory category, IReadOnlyList<ControllerDevice> source)
    {
        var items = source.Where(d => d.Category == category).ToList();
        var connected = items.Where(d => d.IsConnected).ToList();
        var featured = connected.FirstOrDefault() ?? items.FirstOrDefault();

        var card = new Border
        {
            Width = 224,
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(11, 9),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(55, 128, 128, 128)),
            Background = new SolidColorBrush(Color.FromArgb(22, 15, 23, 42)),
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        card.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
            {
                _activeCategoryFilter = category;
                RenderCategoryFilterChips();
                RenderDeviceList();
            }
        };

        var stack = new StackPanel { Spacing = 5 };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        var countBadge = CreateBadge($"{connected.Count} active", connected.Count > 0 ? GetCategoryBadgeHex(category) : "#6B7280");
        Grid.SetColumn(countBadge, 1);
        head.Children.Add(countBadge);
        stack.Children.Add(head);

        var art = new DeviceArtworkControl
        {
            Height = 82,
            Category = category,
            SubTypeHint = featured?.SubTypeLabel,
            BrandHint = featured?.Name ?? featured?.Manufacturer,
            IsDeviceConnected = connected.Count > 0,
            IsDeviceEnabled = connected.Any(d => d.IsEnabled)
        };
        stack.Children.Add(art);

        stack.Children.Add(new TextBlock
        {
            Text = featured is not null ? featured.Name : "None detected",
            FontSize = 11,
            Opacity = 0.78,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        card.Child = stack;
        return card;
    }

    private void RenderSelectedDeviceDetail(ControllerDevice device)
    {
        BottomPanelTitle.Text = device.Name;
        BottomPanelSubtitle.Text = $"{device.SubTypeLabel ?? device.DeviceClass ?? "Hardware Device"}  •  {device.ConnectionType}  •  {(device.IsConnected ? "Connected" : "Disconnected")}";

        bool isLiveMic = device.Category == DeviceCategory.HeadsetAudio && device.IsMicrophone;
        bool isLiveCamera = device.Category == DeviceCategory.Camera;

        if (isLiveMic)
        {
            LivePollingBadge.IsVisible = device.IsConnected && device.IsEnabled;
            LivePollingBadgeText.Text = "● LIVE MIC LISTENING";
        }
        else if (isLiveCamera)
        {
            LivePollingBadge.IsVisible = device.IsConnected && device.IsEnabled;
            LivePollingBadgeText.Text = "● LIVE CAMERA PREVIEW";
        }
        else
        {
            LivePollingBadge.IsVisible = device.Category is DeviceCategory.LightGun or DeviceCategory.Mouse or DeviceCategory.Keyboard or DeviceCategory.TouchPen or DeviceCategory.SmartIoT ||
                                         (device.IsVrDevice && device.IsConnected && device.IsEnabled);
            LivePollingBadgeText.Text = device.IsLightGun
                ? $"🎯 P{device.LightGunPlayerIndex ?? 1} LIVE TRACKING"
                : (device.IsVrDevice
                    ? "🥽 VR HARDWARE READY"
                    : (device.Category == DeviceCategory.SmartIoT ? "● HID / BLE MONITOR" : "● RAW INPUT MONITOR"));
        }

        var root = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("1.0*,1.3*"),
            ColumnSpacing = 18
        };

        var accent = Color.Parse(device.IsLightGun
            ? GetPlayerHex(device.LightGunPlayerIndex ?? 1)
            : GetCategoryBadgeHex(device.Category));
        var defaultBorder = Color.FromArgb(65, 128, 128, 128);

        var leftCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12),
            BorderThickness = new Thickness(1.5),
            BorderBrush = new SolidColorBrush(defaultBorder),
            Background = new SolidColorBrush(Color.FromArgb(24, 15, 23, 42))
        };

        var leftStack = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };

        if (isLiveCamera)
        {
            var previewHost = new Border
            {
                Height = 188,
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                Background = new SolidColorBrush(Color.Parse("#0B1120")),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128))
            };

            var previewGrid = new Grid();
            var fallbackArtwork = new DeviceArtworkControl
            {
                Height = 180,
                Category = DeviceCategory.Camera,
                BrandHint = $"{device.Name} {device.Manufacturer}",
                IsDeviceConnected = device.IsConnected,
                IsDeviceEnabled = device.IsEnabled
            };

            var videoImage = new Image
            {
                Stretch = Stretch.Uniform,
                IsVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var overlayBadgeText = new TextBlock
            {
                Text = "● LIVE",
                FontSize = 10,
                FontWeight = FontWeight.Bold,
                Foreground = Brushes.White
            };
            var overlayBadge = new Border
            {
                IsVisible = false,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(7, 2),
                Margin = new Thickness(8),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromArgb(190, 220, 38, 38)),
                Child = overlayBadgeText
            };

            previewGrid.Children.Add(fallbackArtwork);
            previewGrid.Children.Add(videoImage);
            previewGrid.Children.Add(overlayBadge);
            previewHost.Child = previewGrid;
            leftStack.Children.Add(previewHost);

            var camStatusText = new TextBlock
            {
                Text = device.IsConnected && device.IsEnabled
                    ? "Starting camera preview... (automatically turns off when deselected)"
                    : (device.IsConnected ? "Camera is currently disabled" : "Camera is disconnected"),
                FontSize = 11.5,
                Opacity = 0.78,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            leftStack.Children.Add(camStatusText);

            var toggleCamBtn = new Button
            {
                Content = "Stop Camera Preview",
                Padding = new Thickness(12, 4),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                IsVisible = device.IsConnected && device.IsEnabled && OperatingSystem.IsWindows()
            };
            toggleCamBtn.Click += (_, _) =>
            {
                if (!OperatingSystem.IsWindows()) return;
                if (_cameraPreview is not null)
                {
                    StopActiveCameraPreview();
                    camStatusText.Text = "Camera preview stopped - hardware deactivated.";
                    toggleCamBtn.Content = "Start Camera Preview";
                    LivePollingBadge.IsVisible = false;
                    leftCard.BorderBrush = new SolidColorBrush(defaultBorder);
                }
                else if (device.IsConnected && device.IsEnabled)
                {
                    StartCameraPreviewForDevice(device);
                    camStatusText.Text = "Starting camera preview...";
                    toggleCamBtn.Content = "Stop Camera Preview";
                    LivePollingBadge.IsVisible = true;
                }
            };
            leftStack.Children.Add(toggleCamBtn);

            _activeCameraBinding = new LiveCameraDetailBinding(
                device, leftCard, videoImage, fallbackArtwork, camStatusText, overlayBadge, overlayBadgeText, toggleCamBtn, defaultBorder, accent);

            if (device.IsConnected && device.IsEnabled && OperatingSystem.IsWindows() && IsVisible)
            {
                StartCameraPreviewForDevice(device);
            }
        }
        else if (isLiveMic)
        {
            var artwork = new DeviceArtworkControl
            {
                Height = 185,
                Category = device.Category,
                BrandHint = $"{device.Name} {device.Manufacturer}",
                IsMicrophone = true,
                IsDeviceConnected = device.IsConnected,
                IsDeviceEnabled = device.IsEnabled
            };
            leftStack.Children.Add(artwork);

            var micStatusText = new TextBlock
            {
                Text = device.IsConnected && device.IsEnabled
                    ? "Activating microphone monitor... (deactivates immediately when deselected)"
                    : (device.IsConnected ? "Microphone is currently disabled" : "Microphone is disconnected"),
                FontSize = 11.5,
                Opacity = 0.78,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            leftStack.Children.Add(micStatusText);

            var toggleMicBtn = new Button
            {
                Content = "Stop Listening",
                Padding = new Thickness(12, 4),
                FontSize = 11.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                IsVisible = device.IsConnected && device.IsEnabled && OperatingSystem.IsWindows()
            };
            toggleMicBtn.Click += (_, _) =>
            {
                if (!OperatingSystem.IsWindows()) return;
                if (_audioMonitor is not null)
                {
                    StopActiveAudioPreview();
                    artwork.UpdateAudioSnapshot(null);
                    micStatusText.Text = "Microphone deactivated - no longer listening.";
                    toggleMicBtn.Content = "Start Listening";
                    LivePollingBadge.IsVisible = false;
                    leftCard.BorderBrush = new SolidColorBrush(defaultBorder);
                }
                else if (device.IsConnected && device.IsEnabled)
                {
                    StartAudioPreviewForDevice(device);
                    micStatusText.Text = "Listening for audio input...";
                    toggleMicBtn.Content = "Stop Listening";
                    LivePollingBadge.IsVisible = true;
                }
            };
            leftStack.Children.Add(toggleMicBtn);

            _activeMicBinding = new LiveMicDetailBinding(
                device, leftCard, artwork, micStatusText, toggleMicBtn, defaultBorder, accent);

            if (device.IsConnected && device.IsEnabled && OperatingSystem.IsWindows() && IsVisible)
            {
                StartAudioPreviewForDevice(device);
            }
        }
        else
        {
            var artwork = new DeviceArtworkControl
            {
                Height = 185,
                Category = device.Category,
                SubTypeHint = device.SubTypeLabel,
                VrRole = device.VrRole,
                BrandHint = $"{device.Name} {device.Manufacturer}",
                PlayerIndex = device.LightGunPlayerIndex ?? 1,
                IsDeviceConnected = device.IsConnected,
                IsDeviceEnabled = device.IsEnabled
            };
            leftStack.Children.Add(artwork);

            var activityText = new TextBlock
            {
                Text = device.Category switch
                {
                    DeviceCategory.LightGun => $"Player {device.LightGunPlayerIndex ?? 1} Light Gun - Aim or pull trigger to see live response",
                    DeviceCategory.VrDevice => BuildVrDetailCaption(device),
                    DeviceCategory.Mouse when (device.SubTypeLabel ?? "").Contains("Pointer", StringComparison.OrdinalIgnoreCase) ||
                                              (device.SubTypeLabel ?? "").Contains("Presenter", StringComparison.OrdinalIgnoreCase)
                        => "Move pointer or press presenter buttons to see live Bluetooth / Raw Input response",
                    DeviceCategory.Mouse => "Move mouse, scroll, or click buttons to see live Raw Input response",
                    DeviceCategory.Keyboard => "Press any key on this keyboard to see live Raw Input activity",
                    DeviceCategory.TouchPen => BuildTouchPenIdleCaption(device),
                    DeviceCategory.SmartIoT => BuildSmartIoTIdleCaption(device),
                    DeviceCategory.Gpu => $"{device.Manufacturer ?? "Graphics"} PCIe Display Adapter",
                    _ => $"{device.SubTypeLabel ?? device.DeviceClass ?? "Device"} • {device.ConnectionType}"
                },
                FontSize = 11.5,
                Opacity = 0.78,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            leftStack.Children.Add(activityText);

            if (device.Category is DeviceCategory.LightGun or DeviceCategory.Mouse or DeviceCategory.Keyboard or DeviceCategory.TouchPen or DeviceCategory.SmartIoT)
            {
                _liveArtworkBindings.Add(new LiveArtworkBinding(device, leftCard, artwork, activityText, defaultBorder, accent));
            }
        }

        leftCard.Child = leftStack;
        Grid.SetColumn(leftCard, 0);
        root.Children.Add(leftCard);

        var rightPanel = BuildDeviceDetailMetadataPanel(device, isController: false);
        Grid.SetColumn(rightPanel, 1);
        root.Children.Add(rightPanel);

        BottomPanelContent.Content = root;
    }

    private void StartAudioPreviewForDevice(ControllerDevice device)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (string.Equals(_activeAudioDeviceId, device.Id, StringComparison.OrdinalIgnoreCase) && _audioMonitor is not null)
        {
            return;
        }

        StopActiveAudioPreview();
        var monitor = new AudioInputMonitor();
        monitor.Start(device);
        _audioMonitor = monitor;
        _activeAudioDeviceId = device.Id;
    }

    private void StartCameraPreviewForDevice(ControllerDevice device)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (string.Equals(_activeCameraDeviceId, device.Id, StringComparison.OrdinalIgnoreCase) && _cameraPreview is not null)
        {
            return;
        }

        StopActiveCameraPreview();
        var preview = new CameraPreviewService();
        preview.Start(device);
        _cameraPreview = preview;
        _activeCameraDeviceId = device.Id;
    }

    private Control BuildDeviceDetailMetadataPanel(ControllerDevice dev, bool isController)
    {
        var panel = new StackPanel { Spacing = 10 };

        // Status / Health Summary Row
        var badgeRow = new WrapPanel { Orientation = Orientation.Horizontal };
        badgeRow.Children.Add(CreateBadge(dev.IsConnected ? "Connected" : "Disconnected", dev.IsConnected ? "#16A34A" : "#6B7280"));
        badgeRow.Children.Add(CreateBadge(dev.IsEnabled ? "Enabled" : "Disabled", dev.IsEnabled ? "#2563EB" : "#DC2626"));
        if (dev.IsLightGun && dev.LightGunPlayerIndex is int lgp)
            badgeRow.Children.Add(CreateBadge($"🎯 Player {lgp} Light Gun", GetPlayerHex(lgp)));
        else if (dev.IsVrDevice)
            badgeRow.Children.Add(CreateBadge($"🥽 {dev.SubTypeLabel ?? "VR Hardware"}", "#8B5CF6"));
        else if (isController && dev.ControllerOrder is int order)
            badgeRow.Children.Add(CreateBadge($"Player Order #{order}", GetPlayerHex(order)));
        if (dev.IsUsbDeviceTarget)
            badgeRow.Children.Add(CreateBadge("USB Unplug Mode", "#0D9488"));
        if (dev.Category == DeviceCategory.GameController && _app?.IsDisableOnCloseEnabled(dev.Id) == true)
            badgeRow.Children.Add(CreateBadge("⏻ Disable on Close", "#8B5CF6"));
        if (dev.IsPrimaryDisplay)
            badgeRow.Children.Add(CreateBadge("⚠ Primary Display", "#F59E0B"));
        else if (dev.IsPrimaryInput)
            badgeRow.Children.Add(CreateBadge("⚠ Primary Input", "#F59E0B"));
        else if (dev.IsSystemCritical)
            badgeRow.Children.Add(CreateBadge("System Hardware", "#F59E0B"));
        panel.Children.Add(badgeRow);

        // Key-Value Specifications Table
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("135,*"),
            RowSpacing = 5,
            ColumnSpacing = 12
        };

        var rows = new List<(string Label, string Value)>
        {
            ("Device Type", dev.SubTypeLabel ?? dev.DeviceClass ?? "Hardware"),
            ("Status / Health", dev.NeedsRestart ? "Handle Locked (Restart Pending)" : ControllerDeviceService.DescribeProblemCode(dev.ProblemCode)),
            ("Connection / Bus", string.IsNullOrWhiteSpace(dev.EnumeratorName) ? dev.ConnectionType : $"{dev.ConnectionType} ({dev.EnumeratorName})"),
            ("Manufacturer", dev.Manufacturer ?? "Standard / Generic"),
            ("Driver Service", dev.DriverName),
            ("Driver Version", FormatDriverVersionAndDate(dev.DriverVersion, dev.DriverDate)),
            ("Driver Provider", dev.DriverProvider ?? dev.Manufacturer ?? "Microsoft / System")
        };

        if (dev.IsVrDevice && _snapshot.VrRuntime is { } vrRt)
        {
            if (!string.IsNullOrWhiteSpace(vrRt.ActiveOpenXrRuntime))
                rows.Add(("OpenXR Runtime", vrRt.ActiveOpenXrRuntime));
            if (vrRt.RunningVrServices.Count > 0)
                rows.Add(("Active VR Runtime", string.Join(", ", vrRt.RunningVrServices)));
        }

        if (!string.IsNullOrWhiteSpace(dev.DriverInfPath))
            rows.Add(("Driver INF", dev.DriverInfPath));
        if (!string.IsNullOrWhiteSpace(dev.HardwareTag))
            rows.Add(("Hardware Tag", dev.HardwareTag));
        if (dev.HardwareIds.Count > 0 && (dev.Category == DeviceCategory.Unknown || dev.ProblemCode == 28))
            rows.Add(("Hardware IDs", string.Join(Environment.NewLine, dev.HardwareIds.Take(4))));
        if (!string.IsNullOrWhiteSpace(dev.LocationInfo))
            rows.Add(("Port / Location", dev.LocationInfo));

        // Raw Input endpoint metadata if matched by VID/PID
        if (!string.IsNullOrWhiteSpace(dev.HardwareTag))
        {
            var matchedRaw = _snapshot.RawInputEndpoints
                .Where(r => string.Equals(r.HardwareTag, dev.HardwareTag, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matchedRaw.Count > 0)
            {
                string rawSummary = string.Join(", ", matchedRaw
                    .GroupBy(r => r.Kind)
                    .Select(g => $"{g.Count()} {g.Key}"));
                var mouseEp = matchedRaw.FirstOrDefault(r => r.Kind == "Mouse");
                if (mouseEp is not null && mouseEp.ButtonCount > 0)
                {
                    rawSummary += $" ({mouseEp.ButtonCount} buttons)";
                }
                rows.Add(("Raw Input API", rawSummary));
            }
        }

        rows.Add(("Instance ID", dev.Id));

        for (int i = 0; i < rows.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            var lbl = new TextBlock
            {
                Text = rows[i].Label,
                FontSize = 11.5,
                Opacity = 0.62,
                VerticalAlignment = VerticalAlignment.Top
            };
            Grid.SetRow(lbl, i);
            Grid.SetColumn(lbl, 0);
            grid.Children.Add(lbl);

            var val = new SelectableTextBlock
            {
                Text = rows[i].Value,
                FontSize = 11.5,
                FontWeight = i is 0 or 1 ? FontWeight.Medium : FontWeight.Normal,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetRow(val, i);
            Grid.SetColumn(val, 1);
            grid.Children.Add(val);
        }

        panel.Children.Add(grid);

        // Quick Action Buttons in Detail Inspector
        var actionBar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6, Margin = new Thickness(0, 4, 0, 0) };

        var copyIdBtn = new Button
        {
            Content = "Copy Instance ID",
            Padding = new Thickness(10, 4),
            FontSize = 11.5
        };
        copyIdBtn.Click += async (_, _) =>
        {
            if (Clipboard is not null)
            {
                await Clipboard.SetTextAsync(dev.Id);
                SetStatus($"Copied Instance ID for {dev.Name} to clipboard.", isError: false);
            }
        };
        actionBar.Children.Add(copyIdBtn);

        if (dev.HardwareIds.Count > 0 && (dev.Category == DeviceCategory.Unknown || dev.ProblemCode == 28))
        {
            var copyHwidsBtn = new Button
            {
                Content = "Copy Hardware IDs",
                Padding = new Thickness(10, 4),
                FontSize = 11.5
            };
            copyHwidsBtn.Click += async (_, _) =>
            {
                if (Clipboard is not null)
                {
                    await Clipboard.SetTextAsync(string.Join(Environment.NewLine, dev.HardwareIds));
                    SetStatus($"Copied {dev.HardwareIds.Count} Hardware ID(s) for {dev.Name} to clipboard.", isError: false);
                }
            };
            actionBar.Children.Add(copyHwidsBtn);
        }

        if (dev.IsConnected)
        {
            var inspectBtn = new Button
            {
                Content = "Inspect Locking Apps",
                Padding = new Thickness(10, 4),
                FontSize = 11.5
            };
            inspectBtn.Click += async (_, _) =>
            {
                inspectBtn.IsEnabled = false;
                try
                {
                    var dialogResult = await ShowLockingAppsDialogAsync(dev, null, inspectOnly: true);
                    if (dialogResult is not null && dialogResult.DisabledSuccessfully && _app is not null)
                    {
                        await _app.RefreshAllDevicesAsync();
                    }
                }
                finally
                {
                    inspectBtn.IsEnabled = true;
                }
            };
            actionBar.Children.Add(inspectBtn);
        }

        panel.Children.Add(actionBar);
        return panel;
    }

    private static string FormatDriverVersionAndDate(string? version, string? date)
    {
        if (!string.IsNullOrWhiteSpace(version) && !string.IsNullOrWhiteSpace(date))
            return $"{version}  ({date})";
        if (!string.IsNullOrWhiteSpace(version))
            return version;
        if (!string.IsNullOrWhiteSpace(date))
            return date;
        return "Windows Built-in / N/A";
    }

    // =========================================================================
    // LIVE 40Hz INPUT POLLING TICK (STICKS, BUTTONS, TRIGGERS, LIGHT GUNS)
    // =========================================================================
    private void LivePollTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible || !OperatingSystem.IsWindows())
        {
            return;
        }

        // 1. Poll live XInput + WinMM controller states
        if (_liveControllerBindings.Count > 0 || _activeDetailBinding is not null)
        {
            var liveSlots = ControllerInputService.PollAllLiveControllers();
            _latestLiveStates = ControllerInputService.CorrelateLiveStates(_snapshot.GameControllers, liveSlots);

            foreach (var binding in _liveControllerBindings)
            {
                _latestLiveStates.TryGetValue(binding.Device.Id, out var state);
                binding.Visualizer.UpdateState(state);

                bool active = state?.HasAnyActivity == true;
                binding.CardBorder.BorderBrush = new SolidColorBrush(active ? binding.AccentColor : binding.DefaultBorderColor);

                if (binding.RumbleButton is not null)
                {
                    binding.RumbleButton.IsVisible = state?.SupportsRumble == true;
                }

                if (state is not null)
                {
                    var pressed = state.GetActiveInputLabels(binding.Device.Style);
                    if (pressed.Count > 0)
                    {
                        binding.ActiveInputsText.Text = string.Join(" + ", pressed);
                        binding.ActiveInputsText.Opacity = 1.0;
                    }
                    else if (Math.Abs(state.LeftStickX) > 0.12 || Math.Abs(state.LeftStickY) > 0.12)
                    {
                        binding.ActiveInputsText.Text = $"LS ({state.LeftStickX:F2}, {state.LeftStickY:F2})";
                        binding.ActiveInputsText.Opacity = 0.92;
                    }
                    else if (Math.Abs(state.RightStickX) > 0.12 || Math.Abs(state.RightStickY) > 0.12)
                    {
                        binding.ActiveInputsText.Text = $"RS ({state.RightStickX:F2}, {state.RightStickY:F2})";
                        binding.ActiveInputsText.Opacity = 0.92;
                    }
                    else
                    {
                        binding.ActiveInputsText.Text = "Ready - press buttons or move sticks";
                        binding.ActiveInputsText.Opacity = 0.65;
                    }

                    string bat = string.IsNullOrWhiteSpace(state.BatteryLevel) ? "" : $" • {state.BatteryLevel}";
                    binding.SlotInfoText.Text = $"{state.ApiSource} #{state.SlotIndex + 1}{bat}";
                }
                else
                {
                    binding.ActiveInputsText.Text = "Connected (awaiting input stream)";
                    binding.ActiveInputsText.Opacity = 0.58;
                    binding.SlotInfoText.Text = binding.Device.ConnectionType;
                }
            }

            if (_activeDetailBinding is not null)
            {
                var detail = _activeDetailBinding;
                _latestLiveStates.TryGetValue(detail.Device.Id, out var state);
                detail.Visualizer.UpdateState(state);

                if (detail.RumbleButton is not null)
                {
                    detail.RumbleButton.IsVisible = state?.SupportsRumble == true;
                }

                if (state is not null)
                {
                    var pressed = state.GetActiveInputLabels(detail.Device.Style);
                    detail.LiveInputsText.Text = pressed.Count > 0
                        ? $"Pressed: {string.Join("  •  ", pressed)}"
                        : "Active Inputs: None (press any button or squeeze triggers)";
                    detail.StickReadoutText.Text =
                        $"LS ({state.LeftStickX:+0.00;-0.00;0.00}, {state.LeftStickY:+0.00;-0.00;0.00})   •   RS ({state.RightStickX:+0.00;-0.00;0.00}, {state.RightStickY:+0.00;-0.00;0.00})   •   LT {(int)(state.LeftTrigger * 100)}%   •   RT {(int)(state.RightTrigger * 100)}%";
                    string bat = string.IsNullOrWhiteSpace(state.BatteryLevel) ? "" : $"  •  Battery: {state.BatteryLevel}";
                    detail.ApiSlotText.Text = $"{state.ApiSource} Slot #{state.SlotIndex + 1}{bat}";
                }
                else if (detail.Device.IsConnected && detail.Device.IsEnabled)
                {
                    detail.ApiSlotText.Text = "No active XInput/WinMM slot matched yet";
                }
            }
        }

        // 2. Update live Raw Input / HID / BLE activity for Light Guns, Mice/Pointers, Keyboards, Styluses/Touch, and Smart Rings/IoT
        if (_rawInputMonitor is not null && _liveArtworkBindings.Count > 0)
        {
            foreach (var artBinding in _liveArtworkBindings)
            {
                var act = _rawInputMonitor.GetActivityForDevice(artBinding.Device);
                artBinding.Artwork.UpdateRawActivity(act);

                bool recentlyActive = _rawInputMonitor.IsRecentlyActive(artBinding.Device);
                artBinding.CardBorder.BorderBrush = new SolidColorBrush(recentlyActive ? artBinding.AccentColor : artBinding.DefaultBorderColor);

                if (artBinding.ActivityText is not null && act is not null && recentlyActive)
                {
                    if (artBinding.Device.IsLightGun)
                    {
                        string trig = act.PrimaryDown ? "🔥 TRIGGER!" : "Aiming";
                        artBinding.ActivityText.Text = $"{trig}  •  Reticle ({(int)(act.AimX * 100)}%, {(int)(act.AimY * 100)}%)  •  {act.EventCount} events";
                    }
                    else if (artBinding.Device.Category == DeviceCategory.Mouse)
                    {
                        string btns = (act.PrimaryDown, act.SecondaryDown, act.MiddleDown) switch
                        {
                            (true, true, _) => "LMB + RMB",
                            (true, false, _) => "Primary Click",
                            (false, true, _) => "Secondary Click",
                            (_, _, true) => "Middle Click",
                            _ => act.WheelDelta != 0 ? "Scroll / Motion" : "Moving"
                        };
                        string prefix = (artBinding.Device.SubTypeLabel ?? "").Contains("Pointer", StringComparison.OrdinalIgnoreCase) ||
                                        (artBinding.Device.SubTypeLabel ?? "").Contains("Presenter", StringComparison.OrdinalIgnoreCase)
                            ? "Live Pointer"
                            : "Live Raw Input";
                        artBinding.ActivityText.Text = $"{prefix}: {btns} ({act.EventCount} events)";
                    }
                    else if (artBinding.Device.Category == DeviceCategory.Keyboard)
                    {
                        artBinding.ActivityText.Text = $"Live Keystroke Detected ({act.EventCount} events)";
                    }
                    else if (artBinding.Device.Category == DeviceCategory.TouchPen)
                    {
                        string state = act.PrimaryDown ? "Contact / Pressed" : (act.SecondaryDown ? "Barrel / Secondary" : "Hover / Motion");
                        string coords = act.HasAbsoluteAim ? $"  •  ({(int)(act.AimX * 100)}%, {(int)(act.AimY * 100)}%)" : string.Empty;
                        artBinding.ActivityText.Text = $"Live {act.Kind}: {state}{coords} ({act.EventCount} events)";
                    }
                    else if (artBinding.Device.Category == DeviceCategory.SmartIoT)
                    {
                        string payload = !string.IsNullOrWhiteSpace(act.LastHidSummary) ? $"  •  HID [{act.LastHidSummary}]" : string.Empty;
                        artBinding.ActivityText.Text = $"Live {artBinding.Device.SubTypeLabel ?? "Smart / IoT"} Signal{payload} ({act.EventCount} events)";
                    }
                }
            }
        }

        // 3. Update live Microphone audio monitor (active ONLY while microphone is selected)
        if (_activeMicBinding is not null && _audioMonitor is not null)
        {
            var mic = _activeMicBinding;
            var snap = _audioMonitor.GetSnapshot();
            mic.Artwork.UpdateAudioSnapshot(snap);

            if (snap.IsActive)
            {
                bool speaking = snap.PeakLevel > 0.08;
                mic.CardBorder.BorderBrush = new SolidColorBrush(speaking ? mic.AccentColor : mic.DefaultBorderColor);
                mic.StatusText.Text = $"Listening ({snap.DeviceLabel})  •  Level: {snap.Decibels:F0} dB  •  Peak {(int)(snap.PeakLevel * 100)}%";
            }
            else if (!string.IsNullOrWhiteSpace(snap.ErrorMessage))
            {
                mic.CardBorder.BorderBrush = new SolidColorBrush(mic.DefaultBorderColor);
                mic.StatusText.Text = snap.ErrorMessage;
                LivePollingBadge.IsVisible = false;
            }
        }

        // 4. Update live Webcam / Camera preview (active ONLY while camera is selected)
        if (_activeCameraBinding is not null && _cameraPreview is not null)
        {
            var cam = _activeCameraBinding;
            var status = _cameraPreview.GetStatus();

            if (_cameraPreview.TryCopyLatestFrame(ref _cameraFrameBuffer, ref _lastCameraFrameSeq, out int fw, out int fh)
                && _cameraFrameBuffer is not null)
            {
                if (_cameraBitmap is null || _cameraBitmap.PixelSize.Width != fw || _cameraBitmap.PixelSize.Height != fh)
                {
                    _cameraBitmap?.Dispose();
                    _cameraBitmap = new WriteableBitmap(
                        new PixelSize(fw, fh),
                        new Vector(96, 96),
                        PixelFormat.Bgra8888,
                        AlphaFormat.Premul);
                    cam.VideoImage.Source = _cameraBitmap;
                }

                using (var fb = _cameraBitmap.Lock())
                {
                    int rowBytes = fw * 4;
                    if (fb.RowBytes == rowBytes)
                    {
                        Marshal.Copy(_cameraFrameBuffer, 0, fb.Address, _cameraFrameBuffer.Length);
                    }
                    else
                    {
                        for (int y = 0; y < fh; y++)
                        {
                            Marshal.Copy(_cameraFrameBuffer, y * rowBytes, IntPtr.Add(fb.Address, y * fb.RowBytes), rowBytes);
                        }
                    }
                }

                cam.VideoImage.IsVisible = true;
                cam.FallbackArtwork.IsVisible = false;
                cam.VideoImage.InvalidateVisual();
                cam.OverlayBadge.IsVisible = true;
                cam.OverlayBadgeText.Text = status.Fps > 0.5
                    ? $"● LIVE  {fw}×{fh}  {status.Fps:F0} FPS"
                    : $"● LIVE  {fw}×{fh}";
                cam.CardBorder.BorderBrush = new SolidColorBrush(cam.AccentColor);
                cam.StatusText.Text = $"Live preview active ({status.DeviceLabel}) - turns off automatically when deselected";
            }
            else if (!status.IsActive && !string.IsNullOrWhiteSpace(status.ErrorMessage))
            {
                cam.VideoImage.IsVisible = false;
                cam.FallbackArtwork.IsVisible = true;
                cam.OverlayBadge.IsVisible = false;
                cam.CardBorder.BorderBrush = new SolidColorBrush(cam.DefaultBorderColor);
                cam.StatusText.Text = status.ErrorMessage;
                LivePollingBadge.IsVisible = false;
            }
        }
    }

    private static Control BuildCenteredOverviewEmpty(string title, string subtitle)
    {
        return new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 6,
            Margin = new Thickness(24, 34),
            Children =
            {
                new TextBlock
                {
                    Text = title,
                    FontSize = 15,
                    FontWeight = FontWeight.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center
                },
                new TextBlock
                {
                    Text = subtitle,
                    FontSize = 12,
                    Opacity = 0.68,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    MaxWidth = 500
                }
            }
        };
    }

    private void UpdateSummaryStatus()
    {
        var current = GetCurrentTabDevices();
        int connectedCount = current.Count(c => c.IsConnected);
        int disconnectedCount = current.Count - connectedCount;
        string tabLabel = _activeTab switch
        {
            DeviceListTab.GameControllers => "game controllers",
            DeviceListTab.AllInputDevices => "input devices",
            DeviceListTab.UnknownDevices => "unknown devices",
            _ => "hardware devices"
        };

        string summary = current.Count == 0
            ? $"No {tabLabel} detected."
            : $"{connectedCount} connected, {disconnectedCount} disconnected ({tabLabel})";

        if (string.IsNullOrWhiteSpace(StatusTextBlock.Text) ||
            StatusTextBlock.Text.StartsWith("Scanning", StringComparison.Ordinal) ||
            StatusTextBlock.Text.Contains("connected,", StringComparison.Ordinal))
        {
            SetStatus(summary, isError: false);
        }
    }

    private static Border CreateBadge(string text, string hexColor)
    {
        var color = Color.Parse(hexColor);
        return new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(7, 2),
            Margin = new Thickness(0, 0, 5, 2),
            Background = new SolidColorBrush(Color.FromArgb(38, color.R, color.G, color.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(135, color.R, color.G, color.B)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 10.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(color)
            }
        };
    }

    private static string GetPlayerHex(int playerOrder) => playerOrder switch
    {
        1 => "#38BDF8",
        2 => "#FB7185",
        3 => "#34D399",
        4 => "#C084FC",
        _ => "#F59E0B"
    };

    private string BuildVrDetailCaption(ControllerDevice device)
    {
        string roleText = device.VrRole switch
        {
            "Headset" => "VR Headset (HMD)",
            "Motion Controller" => "6DoF VR Motion Controller",
            "Tracker / Base Station" => "VR Optical Tracking Hardware",
            _ => "VR Hardware"
        };

        var vrRt = _snapshot.VrRuntime;
        if (vrRt?.RunningVrServices is { Count: > 0 } running)
        {
            return $"{roleText}  •  Active runtime: {string.Join(", ", running)}";
        }
        if (!string.IsNullOrWhiteSpace(vrRt?.ActiveOpenXrRuntime))
        {
            return $"{roleText}  •  OpenXR: {vrRt.ActiveOpenXrRuntime}";
        }
        return $"{roleText}  •  {device.ConnectionType}";
    }

    private static string BuildTouchPenIdleCaption(ControllerDevice device)
    {
        string sub = device.SubTypeLabel ?? string.Empty;
        if (sub.Contains("Touchpad", StringComparison.OrdinalIgnoreCase))
            return "Move finger or click touchpad to see live Raw Input response";
        if (sub.Contains("Touchscreen", StringComparison.OrdinalIgnoreCase))
            return "Touch screen to see live digitizer contact & coordinates";
        if (sub.Contains("Stream Deck", StringComparison.OrdinalIgnoreCase) || sub.Contains("Macro", StringComparison.OrdinalIgnoreCase))
            return "Press macro keys to detect live HID input activity";
        if (sub.Contains("Dial", StringComparison.OrdinalIgnoreCase) || sub.Contains("3D", StringComparison.OrdinalIgnoreCase))
            return "Rotate or tilt controller to detect live multi-axis HID activity";
        return "Hover, draw, or press stylus buttons to see live pen & digitizer tracking";
    }

    private static string BuildSmartIoTIdleCaption(ControllerDevice device)
    {
        string sub = device.SubTypeLabel ?? string.Empty;
        if (sub.Contains("Ring", StringComparison.OrdinalIgnoreCase))
            return "Smart Ring - Tap, scroll, or trigger ring gestures to detect live Bluetooth HID events";
        if (sub.Contains("Remote", StringComparison.OrdinalIgnoreCase))
            return "Bluetooth Remote - Press buttons to detect live Consumer HID events";
        if (sub.Contains("Sensor", StringComparison.OrdinalIgnoreCase))
            return "HID Sensor / IMU - Active Windows motion & telemetry sensor node";
        return $"{device.SubTypeLabel ?? "IoT / Smart Device"} • {device.ConnectionType}";
    }

    private static string GetCategoryBadgeHex(DeviceCategory category) => category switch
    {
        DeviceCategory.GameController => "#38BDF8",
        DeviceCategory.LightGun => "#F43F5E",
        DeviceCategory.VrDevice => "#8B5CF6",
        DeviceCategory.Gpu => "#22C55E",
        DeviceCategory.Processor => "#0EA5E9",
        DeviceCategory.Keyboard => "#A855F7",
        DeviceCategory.Mouse => "#06B6D4",
        DeviceCategory.TouchPen => "#8B5CF6",
        DeviceCategory.SmartIoT => "#14B8A6",
        DeviceCategory.HeadsetAudio => "#EC4899",
        DeviceCategory.Monitor => "#6366F1",
        DeviceCategory.Storage => "#F59E0B",
        DeviceCategory.Network => "#10B981",
        DeviceCategory.Bluetooth => "#3B82F6",
        DeviceCategory.UsbHub => "#14B8A6",
        DeviceCategory.Camera => "#FB7185",
        DeviceCategory.Unknown => "#F59E0B",
        _ => "#64748B"
    };

    // =========================================================================
    // EVENT HANDLERS
    // =========================================================================
    private void TabButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        var next = tag switch
        {
            "AllInputDevices" => DeviceListTab.AllInputDevices,
            "AllDevices" => DeviceListTab.AllDevices,
            "UnknownDevices" => DeviceListTab.UnknownDevices,
            _ => DeviceListTab.GameControllers
        };

        if (_activeTab == next) return;
        StopActiveMediaPreviews();
        _activeTab = next;
        _activeCategoryFilter = null;
        _selectedDeviceId = null;

        UpdateTabButtonStyles();
        RenderCategoryFilterChips();
        RenderDeviceList();
        RenderBottomPanel();
        UpdateSummaryStatus();
    }

    private void ClearSelectionButton_Click(object? sender, RoutedEventArgs e)
    {
        SelectDevice(null);
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        bool hasQuery = !string.IsNullOrWhiteSpace(SearchBox.Text);
        if (MainMenuButton is not null)
        {
            if (hasQuery)
            {
                MainMenuButton.BorderBrush = new SolidColorBrush(Color.Parse("#38BDF8"));
                MainMenuButton.BorderThickness = new Thickness(1.4);
                ToolTip.SetTip(MainMenuButton, $"Filter active: \"{SearchBox.Text!.Trim()}\" — Click to edit search, display options & exit");
            }
            else
            {
                MainMenuButton.ClearValue(BorderBrushProperty);
                MainMenuButton.ClearValue(BorderThicknessProperty);
                ToolTip.SetTip(MainMenuButton, "Search, display options & exit");
            }
        }

        RenderDeviceList();
    }

    private void SyncSelectedDeviceMenuState(ControllerDevice? selected)
    {
        if (DisableOnCloseMenuSection is null || DisableOnCloseToggleSwitch is null)
        {
            return;
        }

        bool isGamepad = selected is not null && selected.Category == DeviceCategory.GameController;
        DisableOnCloseMenuSection.IsVisible = isGamepad;

        if (isGamepad && selected is not null)
        {
            _isSuppressingEvents = true;
            DisableOnCloseToggleSwitch.IsChecked = _app?.IsDisableOnCloseEnabled(selected.Id) == true;
            _isSuppressingEvents = false;

            if (DisableOnCloseAdminNote is not null)
            {
                DisableOnCloseAdminNote.IsVisible = OperatingSystem.IsWindows() && !ControllerDeviceService.IsAdministrator();
            }
        }
    }

    private void DisableOnCloseToggleSwitch_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_isSuppressingEvents || _app is null) return;

        var selected = GetSelectedDevice();
        if (selected is null || selected.Category != DeviceCategory.GameController)
        {
            return;
        }

        bool enabled = DisableOnCloseToggleSwitch.IsChecked == true;
        _app.SetDisableOnClose(selected, enabled);

        if (enabled && OperatingSystem.IsWindows() && !ControllerDeviceService.IsAdministrator())
        {
            SetStatus($"Armed 'Try Disable on Close' for {selected.Name} (Restart as Admin so it can disable on exit/shutdown).", isError: false);
        }
        else
        {
            SetStatus(enabled
                ? $"{selected.Name} will automatically try to disable when Controller Console exits or Windows restarts."
                : $"Disabled 'Try Disable on Close' for {selected.Name}.", isError: false);
        }
    }

    private void OpenDeviceDriverPropertiesButton_Click(object? sender, RoutedEventArgs e)
    {
        DeviceDetailsMenuButton?.Flyout?.Hide();

        var selected = GetSelectedDevice();
        if (selected is null) return;

        if (ControllerDeviceService.OpenWindowsDeviceProperties(selected.Id))
        {
            SetStatus($"Opened Windows Driver Details for {selected.Name}.", isError: false);
        }
        else
        {
            SetStatus($"Could not open Windows Driver Details for {selected.Name}.", isError: true);
        }
    }

    private async void RefreshButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_app is null) return;

        RefreshButton.IsEnabled = false;
        SetStatus("Scanning all gaming hardware and devices...", isError: false);
        try
        {
            await _app.RefreshAllDevicesAsync();
            UpdateSummaryStatus();
        }
        finally
        {
            RefreshButton.IsEnabled = true;
        }
    }

    private void ShowDisconnectedToggleSwitch_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_isSuppressingEvents) return;

        if (_app is not null)
        {
            _app.Settings.ShowDisconnectedControllers = ShowDisconnectedToggleSwitch.IsChecked ?? true;
            _app.Settings.Save();
        }

        UpdateTabCounts();
        RenderCategoryFilterChips();
        RenderDeviceList();
    }

    private void DarkModeToggleSwitch_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_isSuppressingEvents) return;

        bool dark = DarkModeToggleSwitch.IsChecked == true;
        if (_app is not null)
        {
            _app.SetDarkMode(dark);
        }
        else if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        }
    }

    private void RestartAdminButton_Click(object? sender, RoutedEventArgs e)
    {
        if (ControllerDeviceService.RestartAsAdministrator())
        {
            _app?.ExitApplication();
        }
    }

    private async void RelaunchPendingAppsButton_Click(object? sender, RoutedEventArgs e)
    {
        var toLaunch = _pendingRelaunchApps.ToList();
        _pendingRelaunchApps.Clear();
        UpdateRelaunchBanner();

        int launched = await ControllerDeviceService.RelaunchAppsAsync(toLaunch);
        SetStatus($"Relaunched {launched} application(s).", isError: false);
    }

    private void DismissRelaunchBannerButton_Click(object? sender, RoutedEventArgs e)
    {
        _pendingRelaunchApps.Clear();
        UpdateRelaunchBanner();
    }

    private void OpenJoyCplButton_Click(object? sender, RoutedEventArgs e)
    {
        LaunchShellTool("joy.cpl");
    }

    private void OpenDeviceManagerButton_Click(object? sender, RoutedEventArgs e)
    {
        LaunchShellTool("devmgmt.msc");
    }

    private void LaunchShellTool(string fileName)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = fileName, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetStatus($"Could not open {fileName}: {ex.Message}", isError: true);
        }
    }

    private void ExitButton_Click(object? sender, RoutedEventArgs e)
    {
        MainMenuButton?.Flyout?.Hide();
        _app?.ExitApplication();
    }

    private void TempUnitButton_Click(object? sender, RoutedEventArgs e)
    {
        bool useF = !(_app?.Settings.UseFahrenheit ?? false);
        if (_app is not null)
        {
            _app.Settings.UseFahrenheit = useF;
            _app.Settings.Save();
        }

        TempUnitButton.Content = useF ? "°F" : "°C";
        RenderTelemetryStatusBar(_latestTelemetry);
    }

    // =========================================================================
    // BOTTOM HARDWARE TELEMETRY STATUS BAR (TEMPERATURES & FAN SPEEDS)
    // =========================================================================
    private async Task PollHardwareTelemetryAsync()
    {
        if (!IsVisible || !OperatingSystem.IsWindows() || _telemetryPollInFlight || _telemetryService is null)
        {
            return;
        }

        _telemetryPollInFlight = true;
        var service = _telemetryService;
        try
        {
            var snap = await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindows())
                {
                    return HardwareTelemetrySnapshot.Empty;
                }
                return service.Sample();
            });

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _latestTelemetry = snap;
                RenderTelemetryStatusBar(snap);
            });
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Telemetry poll error: {ex.Message}");
        }
        finally
        {
            _telemetryPollInFlight = false;
        }
    }

    private void RenderTelemetryStatusBar(HardwareTelemetrySnapshot snap)
    {
        if (TelemetryReadingsPanel is null) return;
        TelemetryReadingsPanel.Children.Clear();

        bool useF = _app?.Settings.UseFahrenheit == true;
        string unit = useF ? "°F" : "°C";

        if (!snap.HasAnyReadings)
        {
            TelemetryReadingsPanel.Children.Add(new TextBlock
            {
                Text = "🌡 Hardware thermal & fan sensors unavailable",
                FontSize = 11.5,
                Opacity = 0.65,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            ToolTip.SetTip(
                TelemetryStatusBar,
                "No thermal or fan speed sensors were exposed by Windows or GPU drivers.\nTip: Running as Administrator or running LibreHardwareMonitor / OpenHardwareMonitor exposes full CPU and motherboard fan telemetry.");
            return;
        }

        // Temperatures section (show headline sensors in bar; full list in hover tooltip)
        var headlineTemps = snap.Temperatures.Where(t => t.IsHeadline).Take(5).ToList();
        if (headlineTemps.Count == 0 && snap.Temperatures.Count > 0)
        {
            headlineTemps = snap.Temperatures.Take(4).ToList();
        }

        if (headlineTemps.Count > 0)
        {
            TelemetryReadingsPanel.Children.Add(new TextBlock
            {
                Text = "🌡",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            });

            foreach (var temp in headlineTemps)
            {
                double displayTemp = useF ? (temp.Celsius * 9.0 / 5.0 + 32.0) : temp.Celsius;
                string colorHex = temp.Celsius switch
                {
                    >= 82.0 => "#EF4444",
                    >= 68.0 => "#F59E0B",
                    _ => "#38BDF8"
                };

                TelemetryReadingsPanel.Children.Add(CreateTelemetryPill(
                    temp.Label,
                    $"{displayTemp:F0}{unit}",
                    colorHex));
            }
        }

        // Separator between temperatures and fan speeds
        if (headlineTemps.Count > 0 && snap.Fans.Count > 0)
        {
            TelemetryReadingsPanel.Children.Add(new Border
            {
                Width = 1,
                Height = 14,
                Margin = new Thickness(2, 0),
                Background = new SolidColorBrush(Color.FromArgb(65, 128, 128, 128)),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        // Fan speeds section
        if (snap.Fans.Count > 0)
        {
            TelemetryReadingsPanel.Children.Add(new TextBlock
            {
                Text = "🌀",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            });

            foreach (var fan in snap.Fans.Take(5))
            {
                string valText = (fan.Rpm, fan.Percent) switch
                {
                    (int rpm, int pct) when rpm > 0 => $"{rpm:N0} RPM ({pct}%)",
                    (int rpm, int pct) when rpm == 0 && pct == 0 => "0 RPM (Idle)",
                    (int rpm, null) => rpm > 0 ? $"{rpm:N0} RPM" : "0 RPM",
                    (null, int pct) => $"{pct}%",
                    _ => "Active"
                };

                string fanColor = (fan.Rpm is 0 || fan.Percent is 0) ? "#94A3B8" : "#22C55E";
                TelemetryReadingsPanel.Children.Add(CreateTelemetryPill(fan.Label, valText, fanColor));
            }
        }
        else if (!ControllerDeviceService.IsAdministrator() && OperatingSystem.IsWindows())
        {
            TelemetryReadingsPanel.Children.Add(new Border
            {
                Width = 1,
                Height = 14,
                Margin = new Thickness(2, 0),
                Background = new SolidColorBrush(Color.FromArgb(65, 128, 128, 128)),
                VerticalAlignment = VerticalAlignment.Center
            });
            var adminFansBtn = new Button
            {
                Content = "🌀 Fans: Restart as Admin",
                Padding = new Thickness(7, 2),
                FontSize = 11,
                CornerRadius = new CornerRadius(5),
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(adminFansBtn, "Motherboard SuperIO and laptop EC fan RPM sensors require Administrator privileges.");
            adminFansBtn.Click += RestartAdminButton_Click;
            TelemetryReadingsPanel.Children.Add(adminFansBtn);
        }

        // Build detailed hover tooltip listing every detected sensor & its source
        var tipLines = new List<string>();
        if (snap.Temperatures.Count > 0)
        {
            tipLines.Add("Temperatures:");
            foreach (var t in snap.Temperatures)
            {
                double val = useF ? (t.Celsius * 9.0 / 5.0 + 32.0) : t.Celsius;
                tipLines.Add($"  • {t.Label}: {val:F1}{unit}  ({t.Source})");
            }
        }
        if (snap.Fans.Count > 0)
        {
            if (tipLines.Count > 0) tipLines.Add(string.Empty);
            tipLines.Add("Fan Speeds:");
            foreach (var f in snap.Fans)
            {
                string fVal = (f.Rpm, f.Percent) switch
                {
                    (int rpm, int pct) => $"{rpm:N0} RPM ({pct}%)",
                    (int rpm, null) => $"{rpm:N0} RPM",
                    (null, int pct) => $"{pct}%",
                    _ => "N/A"
                };
                tipLines.Add($"  • {f.Label}: {fVal}  ({f.Source})");
            }
        }
        ToolTip.SetTip(TelemetryStatusBar, string.Join(Environment.NewLine, tipLines));
    }

    private static Border CreateTelemetryPill(string label, string value, string hexColor)
    {
        var col = Color.Parse(hexColor);
        return new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 2),
            Background = new SolidColorBrush(Color.FromArgb(26, col.R, col.G, col.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(95, col.R, col.G, col.B)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new TextBlock
                    {
                        Text = label,
                        FontSize = 11,
                        Opacity = 0.78,
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = value,
                        FontSize = 11,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = new SolidColorBrush(col),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };
    }

    // =========================================================================
    // NON-ADMIN STARTUP MESSAGEBOX WITH RELAUNCH AS ADMIN BUTTON
    // =========================================================================
    private void MaybeShowElevationPrompt()
    {
        if (_elevationPromptShown ||
            !OperatingSystem.IsWindows() ||
            ControllerDeviceService.IsAdministrator() ||
            _app?.Settings.SuppressStartupAdminPrompt == true)
        {
            return;
        }

        _elevationPromptShown = true;
        Dispatcher.UIThread.Post(async () =>
        {
            await Task.Delay(120);
            if (IsVisible && !ControllerDeviceService.IsAdministrator())
            {
                await ShowElevationPromptAsync();
            }
        });
    }

    private async Task ShowElevationPromptAsync()
    {
        bool restartAsAdmin = false;
        var dlg = new Window
        {
            Title = "Administrator Privileges Recommended",
            Width = 470,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        if (_app?.AppIcon is not null)
        {
            dlg.Icon = _app.AppIcon;
        }

        var dontAskAgainCheck = new CheckBox
        {
            Content = "Don't ask again on startup",
            FontSize = 12,
            IsChecked = false
        };

        var restartBtn = new Button
        {
            Content = "Restart as Admin",
            Classes = { "accent" },
            Padding = new Thickness(14, 6),
            IsDefault = true
        };
        var continueBtn = new Button
        {
            Content = "Continue Without Admin",
            Padding = new Thickness(12, 6),
            IsCancel = true
        };

        restartBtn.Click += (_, _) => { restartAsAdmin = true; dlg.Close(); };
        continueBtn.Click += (_, _) => dlg.Close();

        dlg.Content = new Border
        {
            Padding = new Thickness(20),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new Border
                    {
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(12, 9),
                        Background = new SolidColorBrush(Color.FromArgb(30, 245, 158, 11)),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(130, 245, 158, 11)),
                        BorderThickness = new Thickness(1),
                        Child = new TextBlock
                        {
                            Text = "Running without Administrator privileges",
                            FontSize = 13.5,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = new SolidColorBrush(Color.Parse("#F59E0B"))
                        }
                    },
                    new TextBlock
                    {
                        Text = "You can browse hardware and view live controller telemetry right now. However, enabling/disabling device drivers, resolving locked handles, and reading certain system sensors require Administrator rights.",
                        FontSize = 12.5,
                        TextWrapping = TextWrapping.Wrap
                    },
                    dontAskAgainCheck,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Margin = new Thickness(0, 4, 0, 0),
                        Children = { continueBtn, restartBtn }
                    }
                }
            }
        };

        await dlg.ShowDialog(this);

        if (dontAskAgainCheck.IsChecked == true && _app is not null)
        {
            _app.Settings.SuppressStartupAdminPrompt = true;
            _app.Settings.Save();
        }

        if (restartAsAdmin && ControllerDeviceService.RestartAsAdministrator())
        {
            _app?.ExitApplication();
        }
    }

    internal async Task<bool> ConfirmCriticalDisableAsync(ControllerDevice device)
    {
        bool confirmed = false;

        string riskTitle;
        string riskHeadline;
        string extraSingleDeviceWarning = string.Empty;

        if (device.IsPrimaryDisplay || device.Category is DeviceCategory.Gpu or DeviceCategory.Monitor)
        {
            int activeGpus = _snapshot.AllDevices.Count(d => d.Category == DeviceCategory.Gpu && d.IsConnected && d.IsEnabled);
            int activeMonitors = _snapshot.AllDevices.Count(d => d.Category == DeviceCategory.Monitor && d.IsConnected && d.IsEnabled);

            riskTitle = device.Category == DeviceCategory.Monitor
                ? "Warning: Disable Display Monitor?"
                : "Warning: Disable Primary Display Adapter?";
            riskHeadline = "You may lose video output / your screen may go black";

            if (device.Category == DeviceCategory.Gpu && activeGpus <= 1)
            {
                extraSingleDeviceWarning = "This appears to be your ONLY active graphics adapter. Disabling it may immediately black out your display or force Windows into low-resolution Basic Display mode.";
            }
            else if (device.Category == DeviceCategory.Monitor && activeMonitors <= 1)
            {
                extraSingleDeviceWarning = "This appears to be your ONLY active display monitor.";
            }
        }
        else if (device.Category == DeviceCategory.Keyboard)
        {
            int activeKeyboards = _snapshot.InputDevices.Count(d => d.Category == DeviceCategory.Keyboard && d.IsPrimaryInput && d.IsConnected && d.IsEnabled);
            riskTitle = "Warning: Disable Primary Keyboard?";
            riskHeadline = "You may lose keyboard input";
            if (activeKeyboards <= 1)
            {
                extraSingleDeviceWarning = "This appears to be your ONLY active physical keyboard. You will not be able to type or use keyboard shortcuts until it is re-enabled or you restart your PC.";
            }
            else
            {
                extraSingleDeviceWarning = $"You currently have {activeKeyboards} active keyboards detected. Make sure this is not the keyboard you are actively using.";
            }
        }
        else if (device.Category == DeviceCategory.Mouse || (device.Category == DeviceCategory.TouchPen && device.IsPrimaryInput))
        {
            int activePointers = _snapshot.InputDevices.Count(d =>
                (d.Category == DeviceCategory.Mouse || d.Category == DeviceCategory.TouchPen) &&
                d.IsPrimaryInput && d.IsConnected && d.IsEnabled);
            string kind = device.Category == DeviceCategory.TouchPen ? "Touchpad" : "Mouse";
            riskTitle = $"Warning: Disable Primary {kind}?";
            riskHeadline = "You may lose mouse / cursor control";
            if (activePointers <= 1)
            {
                extraSingleDeviceWarning = $"This appears to be your ONLY active pointing device ({kind.ToLowerInvariant()}). Without cursor control, you will need a keyboard or a PC restart to re-enable it.";
            }
            else
            {
                extraSingleDeviceWarning = $"You have {activePointers} active pointing devices detected. Verify you have another mouse or touchpad ready before disabling this one.";
            }
        }
        else if (device.Category == DeviceCategory.UsbHub)
        {
            riskTitle = "Warning: Disable USB Controller / Hub?";
            riskHeadline = "Connected USB devices may disconnect";
        }
        else
        {
            riskTitle = "Warning: Disable Critical System Hardware?";
            riskHeadline = "System stability or bootability may be affected";
        }

        string primaryReason = !string.IsNullOrWhiteSpace(device.DisableWarningReason)
            ? device.DisableWarningReason
            : $"'{device.Name}' is marked as critical {device.SubTypeLabel ?? "system"} hardware. Disabling it could interrupt input, display output, storage, or system stability.";

        var dlg = new Window
        {
            Title = riskTitle,
            Width = 490,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        if (_app?.AppIcon is not null)
        {
            dlg.Icon = _app.AppIcon;
        }

        var warningBanner = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10),
            Background = new SolidColorBrush(Color.FromArgb(36, 239, 68, 68)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(145, 239, 68, 68)),
            BorderThickness = new Thickness(1.2),
            Child = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"⚠  {riskHeadline}",
                        FontSize = 13.5,
                        FontWeight = FontWeight.Bold,
                        Foreground = new SolidColorBrush(Color.Parse("#EF4444")),
                        TextWrapping = TextWrapping.Wrap
                    },
                    new TextBlock
                    {
                        Text = $"{device.Name}  •  {device.SubTypeLabel ?? device.DeviceClass ?? "Critical Device"}",
                        FontSize = 11.5,
                        Opacity = 0.85,
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            }
        };

        var bodyStack = new StackPanel { Spacing = 10 };
        bodyStack.Children.Add(warningBanner);
        bodyStack.Children.Add(new TextBlock
        {
            Text = primaryReason,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap
        });

        if (!string.IsNullOrWhiteSpace(extraSingleDeviceWarning))
        {
            bodyStack.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8),
                Background = new SolidColorBrush(Color.FromArgb(28, 245, 158, 11)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(120, 245, 158, 11)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = extraSingleDeviceWarning,
                    FontSize = 12,
                    FontWeight = FontWeight.Medium,
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }

        bodyStack.Children.Add(new TextBlock
        {
            Text = "Recovery tip: If you lose display or input control after disabling this device, restart your PC or connect a secondary keyboard, mouse, or display to re-enable it.",
            FontSize = 11.5,
            Opacity = 0.68,
            TextWrapping = TextWrapping.Wrap
        });

        var cancelBtn = new Button
        {
            Content = "Cancel (Keep Enabled)",
            Classes = { "accent" },
            Padding = new Thickness(14, 6),
            IsDefault = true,
            IsCancel = true
        };
        var disableBtn = new Button
        {
            Content = "Disable Anyway",
            Padding = new Thickness(14, 6),
            BorderBrush = new SolidColorBrush(Color.Parse("#EF4444")),
            BorderThickness = new Thickness(1.2),
            Foreground = new SolidColorBrush(Color.Parse("#EF4444"))
        };
        disableBtn.Click += (_, _) => { confirmed = true; dlg.Close(); };
        cancelBtn.Click += (_, _) => dlg.Close();

        bodyStack.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Margin = new Thickness(0, 6, 0, 0),
            Children = { disableBtn, cancelBtn }
        });

        dlg.Content = new Border
        {
            Padding = new Thickness(20),
            Child = bodyStack
        };

        await dlg.ShowDialog(this);
        return confirmed;
    }

    public async Task ShowErrorAsync(string title, string message)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    new Button
                    {
                        Content = "OK",
                        HorizontalAlignment = HorizontalAlignment.Right,
                        MinWidth = 84
                    }
                }
            }
        };

        var okButton = (Button)((StackPanel)dialog.Content).Children[1];
        okButton.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
    }
}
