using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ControllerConsole;

public sealed record LockingAppsDialogResult(
    bool DisabledSuccessfully,
    DeviceToggleResult? FinalToggleResult,
    IReadOnlyList<RelaunchAppEntry> PendingRelaunchApps,
    int RelaunchedCount,
    bool ExplorerWasRestarted = false);

public partial class LockingAppsDialog : Window
{
    private readonly ControllerDevice _controller;
    private readonly DeviceToggleResult? _initialFailure;
    private readonly bool _inspectOnlyMode;
    private readonly List<(LockingAppInfo App, CheckBox CheckBox)> _appRows = [];
    private readonly WindowPlacementTracker? _placementTracker;
    private string? _fallbackUsbDeviceId;

    // Parameterless constructor for XAML designer.
    public LockingAppsDialog() : this(
        new ControllerDevice("", "Controller", "Game Controller", "USB", "HidUsb", null, true, true, false, 0),
        null,
        [],
        inspectOnlyMode: true)
    {
    }

    public LockingAppsDialog(
        ControllerDevice controller,
        DeviceToggleResult? initialFailure,
        IReadOnlyList<LockingAppInfo> lockingApps,
        bool inspectOnlyMode = false)
    {
        _controller = controller;
        _initialFailure = initialFailure;
        _inspectOnlyMode = inspectOnlyMode;
        _fallbackUsbDeviceId = initialFailure?.FallbackUsbDeviceId ?? controller.ParentUsbDeviceId;

        InitializeComponent();

        if (Application.Current is App app)
        {
            _placementTracker = new WindowPlacementTracker(
                window: this,
                getter: () => app.Settings.LockingAppsWindowPlacement,
                setter: state => app.Settings.LockingAppsWindowPlacement = state,
                saveSettings: () => app.Settings.Save());
            _placementTracker.ApplySavedPlacement();
        }

        if (_inspectOnlyMode)
        {
            Title = $"Applications Using {controller.Name}";
            TitleTextBlock.Text = $"Applications using {controller.Name}";
            DescriptionTextBlock.Text = controller.NeedsRestart
                ? "This controller currently has a pending handle lock. Closing the apps below (Windows Explorer will briefly reload for ~1s) allows ControllerConsole to disable it cleanly while handles are released, or you can use Restart Driver / Restart PC."
                : "These running applications currently hold open handles to this controller. Closing them lets Windows disable the controller cleanly without requiring a restart.";
            DiagnosticBorder.IsVisible = controller.NeedsRestart;
            if (controller.NeedsRestart)
            {
                DiagnosticTextBlock.Text = $"Windows has flagged this controller as 'Handle Locked' (pending restart). Target Device: {controller.Id}";
            }
            RetryButton.IsVisible = controller.NeedsRestart;
        }
        else
        {
            Title = $"Unable to Disable {controller.Name}";
            TitleTextBlock.Text = $"{controller.Name} could not be disabled immediately";
            DescriptionTextBlock.Text = "Select the applications locking this controller and click 'Close Selected & Disable'. If Windows Explorer is selected, ControllerConsole will briefly pause the taskbar (~1s), disable the controller while no handles are held, and immediately reload the taskbar.";
            DiagnosticBorder.IsVisible = true;
            DiagnosticTextBlock.Text = BuildDiagnosticSummary(controller, initialFailure);
        }

        DisableUsbParentButton.IsVisible = !string.IsNullOrWhiteSpace(_fallbackUsbDeviceId) &&
            !string.Equals(_fallbackUsbDeviceId, controller.Id, StringComparison.OrdinalIgnoreCase);

        PopulateApps(lockingApps);
    }

    private static string BuildDiagnosticSummary(ControllerDevice controller, DeviceToggleResult? failure)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(failure?.Message))
        {
            lines.Add(failure.Message);
        }

        lines.Add($"Target Device: {controller.Id}");
        return string.Join(Environment.NewLine, lines);
    }

    private void PopulateApps(IReadOnlyList<LockingAppInfo> apps)
    {
        _appRows.Clear();
        AppsPanel.Children.Clear();

        if (apps.Count == 0)
        {
            EmptyAppsPanel.IsVisible = true;
            AppsScrollViewer.IsVisible = false;
            CloseAndDisableButton.IsEnabled = false;
            ActionStatusTextBlock.Text = "No user-mode locking processes found.";
            return;
        }

        EmptyAppsPanel.IsVisible = false;
        AppsScrollViewer.IsVisible = true;

        foreach (var app in apps)
        {
            var checkBox = new CheckBox
            {
                IsChecked = !app.IsCriticalSystemProcess,
                IsEnabled = !app.IsCriticalSystemProcess,
                VerticalAlignment = VerticalAlignment.Center
            };

            var infoStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };

            var nameRow = new WrapPanel { Orientation = Orientation.Horizontal };
            nameRow.Children.Add(new TextBlock
            {
                Text = app.DisplayName,
                FontWeight = FontWeight.SemiBold,
                FontSize = 13.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 280,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            });

            nameRow.Children.Add(new TextBlock
            {
                Text = $"{app.ProcessName}.exe (PID {app.ProcessId})",
                FontSize = 11.5,
                Opacity = 0.7,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });

            if (app.IsWindowsExplorer)
            {
                nameRow.Children.Add(new TextBlock
                {
                    Text = "  [Taskbar reloads briefly (~1s) while disabling]",
                    FontSize = 11,
                    FontWeight = FontWeight.Medium,
                    Foreground = new SolidColorBrush(Color.Parse("#2563EB")),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            else if (app.IsCriticalSystemProcess)
            {
                nameRow.Children.Add(new TextBlock
                {
                    Text = "  [System Process - Protected]",
                    FontSize = 11,
                    FontWeight = FontWeight.Medium,
                    Foreground = new SolidColorBrush(Color.Parse("#EA580C")),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            infoStack.Children.Add(nameRow);

            string detailLine = app.HandleCount > 0
                ? $"{app.HandleCount} open handle(s)  •  {app.Reason}"
                : app.Reason;
            infoStack.Children.Add(new TextBlock
            {
                Text = detailLine,
                FontSize = 11.5,
                Opacity = 0.72,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            if (!string.IsNullOrWhiteSpace(app.ExecutablePath))
            {
                infoStack.Children.Add(new TextBlock
                {
                    Text = app.ExecutablePath,
                    FontSize = 10.5,
                    Opacity = 0.55,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = 10
            };
            Grid.SetColumn(checkBox, 0);
            Grid.SetColumn(infoStack, 1);
            rowGrid.Children.Add(checkBox);
            rowGrid.Children.Add(infoStack);

            var card = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
                Background = new SolidColorBrush(Color.FromArgb(14, 128, 128, 128)),
                Child = rowGrid
            };

            AppsPanel.Children.Add(card);
            _appRows.Add((app, checkBox));
        }

        bool anyClosable = _appRows.Any(r => !r.App.IsCriticalSystemProcess);
        CloseAndDisableButton.IsEnabled = anyClosable;
        ActionStatusTextBlock.Text = $"{apps.Count} process(es) holding handles to this controller.";
    }

    private void SetBusy(bool busy, string status)
    {
        ActionStatusTextBlock.Text = status;
        RescanButton.IsEnabled = !busy;
        RetryButton.IsEnabled = !busy;
        RestartDriverButton.IsEnabled = !busy;
        RestartPcButton.IsEnabled = !busy;
        DisableUsbParentButton.IsEnabled = !busy;
        CancelButton.IsEnabled = !busy;
        CloseAndDisableButton.IsEnabled = !busy && _appRows.Any(r => !r.App.IsCriticalSystemProcess);
    }

    private async void RescanButton_Click(object? sender, RoutedEventArgs e)
    {
        SetBusy(true, "Scanning open device handles...");
        try
        {
            var found = await ControllerDeviceService.FindLockingAppsAsync(
                _controller,
                _initialFailure?.VetoType,
                _initialFailure?.VetoName);
            PopulateApps(found);
        }
        finally
        {
            SetBusy(false, ActionStatusTextBlock.Text ?? string.Empty);
        }
    }

    private async void CloseAndDisableButton_Click(object? sender, RoutedEventArgs e)
    {
        var selected = _appRows
            .Where(r => (r.CheckBox.IsChecked ?? false) && !r.App.IsCriticalSystemProcess)
            .Select(r => r.App)
            .ToList();

        if (selected.Count == 0)
        {
            ActionStatusTextBlock.Text = "Select at least one application to close.";
            return;
        }

        if (_inspectOnlyMode && (_controller.IsSystemCritical || _controller.IsPrimaryDisplay || _controller.IsPrimaryInput) && Owner is MainWindow mainWin)
        {
            bool confirmed = await mainWin.ConfirmCriticalDisableAsync(_controller);
            if (!confirmed)
            {
                return;
            }
        }

        bool includesExplorer = selected.Any(a => a.IsWindowsExplorer);
        SetBusy(true, includesExplorer
            ? "Pausing Windows Explorer, disabling controller, and reloading taskbar..."
            : $"Closing {selected.Count} application(s) and disabling controller...");

        try
        {
            var outcome = await ControllerDeviceService.CloseAppsAndDisableAsync(
                _controller.Id,
                selected,
                autoRelaunchOtherApps: AutoRelaunchCheckBox.IsChecked == true);

            if (outcome.ExplorerWasRestarted)
            {
                // Brief pause so the reloaded Windows taskbar finishes registering, then restore our tray icon.
                await Task.Delay(1200);
                (Application.Current as App)?.RestoreTrayIconAfterShellRestart();
            }

            if (outcome.ToggleResult.Success && !outcome.ToggleResult.RequiresRestart)
            {
                Close(new LockingAppsDialogResult(
                    DisabledSuccessfully: true,
                    FinalToggleResult: outcome.ToggleResult,
                    PendingRelaunchApps: outcome.ClosedApps,
                    RelaunchedCount: outcome.RelaunchedCount,
                    ExplorerWasRestarted: outcome.ExplorerWasRestarted));
                return;
            }

            // Still failed or Windows still flagged a reboot.
            DiagnosticBorder.IsVisible = true;
            DiagnosticTextBlock.Text = BuildDiagnosticSummary(_controller, outcome.ToggleResult)
                + Environment.NewLine
                + "Tip: If Windows already marked this USB driver as 'Handle Locked' before Explorer closed, click 'Restart Driver' or 'Restart PC...' to clear the pending Windows state.";

            var remaining = await ControllerDeviceService.FindLockingAppsAsync(
                _controller,
                outcome.ToggleResult.VetoType,
                outcome.ToggleResult.VetoName);
            PopulateApps(remaining);
            ActionStatusTextBlock.Text = outcome.ToggleResult.RequiresRestart
                ? "Windows still requires a restart to clear this device lock."
                : "Still blocked after closing selected apps.";
        }
        finally
        {
            SetBusy(false, ActionStatusTextBlock.Text ?? string.Empty);
        }
    }

    private async void RestartDriverButton_Click(object? sender, RoutedEventArgs e)
    {
        SetBusy(true, $"Restarting driver for {_controller.Name}...");
        try
        {
            var result = await ControllerDeviceService.RestartDeviceAsync(_controller.Id);
            DiagnosticBorder.IsVisible = true;
            DiagnosticTextBlock.Text = BuildDiagnosticSummary(_controller, result);

            var remaining = await ControllerDeviceService.FindLockingAppsAsync(_controller, result.VetoType, result.VetoName);
            PopulateApps(remaining);
            ActionStatusTextBlock.Text = result.Success && !result.RequiresRestart
                ? "Driver restarted cleanly. You can now retry disabling or close."
                : "Driver restart did not clear the Windows lock - a PC restart may be required.";
        }
        finally
        {
            SetBusy(false, ActionStatusTextBlock.Text ?? string.Empty);
        }
    }

    private async void RestartPcButton_Click(object? sender, RoutedEventArgs e)
    {
        bool confirmed = await ConfirmRestartPcAsync();
        if (!confirmed)
        {
            return;
        }

        if (!ControllerDeviceService.RequestSystemRestart())
        {
            ActionStatusTextBlock.Text = "Could not trigger Windows restart. Please restart from the Start Menu.";
        }
    }

    private async Task<bool> ConfirmRestartPcAsync()
    {
        bool confirmed = false;
        var confirmWindow = new Window
        {
            Title = "Restart Windows?",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        var restartNowBtn = new Button
        {
            Content = "Restart Now",
            Classes = { "accent" },
            MinWidth = 100
        };
        var cancelBtn = new Button
        {
            Content = "Cancel",
            MinWidth = 84
        };

        restartNowBtn.Click += (_, _) =>
        {
            confirmed = true;
            confirmWindow.Close();
        };
        cancelBtn.Click += (_, _) => confirmWindow.Close();

        confirmWindow.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock
                {
                    Text = "Save your open work before restarting. Windows will reboot immediately to finish applying the controller driver change.",
                    TextWrapping = TextWrapping.Wrap
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { cancelBtn, restartNowBtn }
                }
            }
        };

        await confirmWindow.ShowDialog(this);
        return confirmed;
    }

    private async void RetryButton_Click(object? sender, RoutedEventArgs e)
    {
        await TryDisableTargetAsync(_controller.Id);
    }

    private async void DisableUsbParentButton_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_fallbackUsbDeviceId))
        {
            return;
        }

        await TryDisableTargetAsync(_fallbackUsbDeviceId);
    }

    private async Task TryDisableTargetAsync(string targetDeviceId)
    {
        SetBusy(true, $"Attempting to disable {targetDeviceId}...");
        try
        {
            var result = await ControllerDeviceService.SetEnabledAsync(targetDeviceId, false);
            if (result.Success && !result.RequiresRestart)
            {
                Close(new LockingAppsDialogResult(
                    DisabledSuccessfully: true,
                    FinalToggleResult: result,
                    PendingRelaunchApps: [],
                    RelaunchedCount: 0));
                return;
            }

            DiagnosticBorder.IsVisible = true;
            DiagnosticTextBlock.Text = BuildDiagnosticSummary(_controller with { Id = targetDeviceId }, result);
            var remaining = await ControllerDeviceService.FindLockingAppsAsync(_controller, result.VetoType, result.VetoName);
            PopulateApps(remaining);
            ActionStatusTextBlock.Text = result.RequiresRestart
                ? "Windows still requires a restart for this device."
                : "Disable still blocked - check the details above.";
        }
        finally
        {
            SetBusy(false, ActionStatusTextBlock.Text ?? string.Empty);
        }
    }

    private void CancelButton_Click(object? sender, RoutedEventArgs e)
    {
        Close(new LockingAppsDialogResult(false, null, [], 0));
    }
}
