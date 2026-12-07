using ControllerConsole.Native;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace ControllerConsole;

public enum DeviceCategory
{
    GameController,
    LightGun,
    VrDevice,
    Keyboard,
    Mouse,
    TouchPen,
    SmartIoT,
    HeadsetAudio,
    Gpu,
    Monitor,
    Network,
    Storage,
    UsbHub,
    Bluetooth,
    Processor,
    Camera,
    System,
    Unknown,
    Other
}

public enum ControllerStyle
{
    None,
    Xbox,
    PlayStation,
    NintendoSwitch,
    RacingWheel,
    FlightStick,
    ArcadeStick,
    GenericGamepad,
    LightGun,
    VrController
}

public enum DeviceListTab
{
    GameControllers,
    AllInputDevices,
    AllDevices,
    UnknownDevices
}

public sealed record RawInputEndpointInfo(
    nint DeviceHandle,
    string DevicePath,
    string Kind,
    string? HardwareTag,
    int ButtonCount,
    int SampleRate,
    bool IsHorizontalWheel,
    int UsagePage,
    int Usage,
    bool IsLikelyLightGun,
    string? LightGunBrand);

public sealed record VrRuntimeInfo(
    string? ActiveOpenXrRuntime,
    IReadOnlyList<string> RunningVrServices);

public sealed record DeviceSnapshot(
    IReadOnlyList<ControllerDevice> GameControllers,
    IReadOnlyList<ControllerDevice> InputDevices,
    IReadOnlyList<ControllerDevice> AllDevices,
    IReadOnlyList<RawInputEndpointInfo> RawInputEndpoints,
    VrRuntimeInfo? VrRuntime = null,
    IReadOnlyList<ControllerDevice>? UnknownDevices = null)
{
    public IReadOnlyList<ControllerDevice> UnknownDevices { get; init; } = UnknownDevices ?? [];
}

public sealed record ControllerDevice(
    string Id,
    string Name,
    string DeviceDescription,
    string ConnectionType,
    string DriverName,
    string? HardwareTag,
    bool IsConnected,
    bool IsEnabled,
    bool NeedsRestart,
    uint ProblemCode,
    string? ParentUsbDeviceId = null,
    bool IsUsbDeviceTarget = false,
    IReadOnlyList<string>? KernelPdoNames = null,
    DeviceCategory Category = DeviceCategory.GameController,
    ControllerStyle Style = ControllerStyle.GenericGamepad,
    string? DeviceClass = null,
    string? Manufacturer = null,
    string? DriverVersion = null,
    string? DriverDate = null,
    string? DriverProvider = null,
    string? DriverInfPath = null,
    string? LocationInfo = null,
    string? EnumeratorName = null,
    int? ControllerOrder = null,
    string? SubTypeLabel = null,
    bool IsLightGun = false,
    int? LightGunPlayerIndex = null,
    bool IsSystemCritical = false,
    bool IsDisableable = true,
    IReadOnlyList<string>? HardwareIds = null,
    bool IsPrimaryDisplay = false,
    bool IsPrimaryInput = false,
    string? DisableWarningReason = null,
    bool IsMicrophone = false,
    bool IsVrDevice = false,
    string? VrRole = null)
{
    public IReadOnlyList<string> KernelPdoNames { get; init; } = KernelPdoNames ?? [];
    public IReadOnlyList<string> HardwareIds { get; init; } = HardwareIds ?? [];
}

public sealed record DeviceToggleResult(
    bool Success,
    bool IsEnabled,
    bool RequiresRestart,
    string Message,
    string? TargetDeviceId = null,
    string? FallbackUsbDeviceId = null,
    string? VetoType = null,
    string? VetoName = null,
    bool IsLockedOrBlocked = false);

public sealed record LockingAppInfo(
    int ProcessId,
    string ProcessName,
    string DisplayName,
    string? ExecutablePath,
    string? CommandLine,
    int HandleCount,
    bool IsCriticalSystemProcess,
    string Reason,
    bool IsWindowsExplorer = false);

public sealed record RelaunchAppEntry(
    string DisplayName,
    string ExecutablePath,
    string? CommandLine,
    bool IsWindowsExplorer = false);

public sealed record CloseAndDisableOutcome(
    DeviceToggleResult ToggleResult,
    IReadOnlyList<RelaunchAppEntry> ClosedApps,
    int RelaunchedCount,
    bool ExplorerWasRestarted);

public static class ControllerDeviceService
{
    public static bool IsAdministrator()
    {
        return OperatingSystem.IsWindows() && WindowsDeviceApi.IsAdministrator();
    }

    public static IReadOnlyList<ControllerDevice> FindControllers()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        return WindowsDeviceApi.EnumerateControllers();
    }

    public static Task<IReadOnlyList<ControllerDevice>> FindControllersAsync()
    {
        return Task.Run(FindControllers);
    }

    public static DeviceSnapshot ScanAllDevices()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new DeviceSnapshot([], [], [], []);
        }

        return WindowsDeviceApi.EnumerateDeviceSnapshot();
    }

    public static Task<DeviceSnapshot> ScanAllDevicesAsync()
    {
        return Task.Run(ScanAllDevices);
    }

    public static string DescribeProblemCode(uint problemCode)
    {
        return OperatingSystem.IsWindows()
            ? WindowsDeviceApi.FormatProblemCode(problemCode)
            : (problemCode == 0 ? "Working properly" : $"Problem code {problemCode}");
    }

    public static async Task<DeviceToggleResult> SetEnabledAsync(string deviceId, bool enabled)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new DeviceToggleResult(false, !enabled, false, "Windows driver management is available only on Windows.");
        }

        if (WindowsDeviceApi.IsAdministrator())
        {
            return await Task.Run(() =>
            {
                if (!OperatingSystem.IsWindows())
                {
                    return new DeviceToggleResult(false, !enabled, false, "Windows driver management is available only on Windows.");
                }

                return WindowsDeviceApi.SetDeviceEnabled(deviceId, enabled);
            });
        }

        return await RunElevatedHelperAsync(deviceId, enabled);
    }

    public static Task<IReadOnlyList<LockingAppInfo>> FindLockingAppsAsync(
        ControllerDevice controller,
        string? vetoType = null,
        string? vetoName = null)
    {
        return Task.Run<IReadOnlyList<LockingAppInfo>>(() =>
        {
            if (!OperatingSystem.IsWindows())
            {
                return [];
            }

            return ProcessLockService.FindLockingApps(controller, vetoType, vetoName);
        });
    }

    public static async Task<DeviceToggleResult> RestartDeviceAsync(string deviceId)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new DeviceToggleResult(false, false, false, "Windows driver management is available only on Windows.");
        }

        if (!WindowsDeviceApi.IsAdministrator())
        {
            return new DeviceToggleResult(false, true, false, "Administrator privileges are required to restart a controller driver.");
        }

        return await Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows())
            {
                return new DeviceToggleResult(false, false, false, "Windows driver management is available only on Windows.");
            }

            return WindowsDeviceApi.RestartDevice(deviceId);
        });
    }

    /// <summary>
    /// Atomically captures the desktop user token, closes the selected locking apps (including explorer.exe
    /// gracefully without winlogon racing to restart it), disables the controller while 0 handles are open,
    /// and immediately relaunches Explorer (always!) plus any other closed apps if autoRelaunch is enabled.
    /// </summary>
    public static async Task<CloseAndDisableOutcome> CloseAppsAndDisableAsync(
        string deviceId,
        IReadOnlyList<LockingAppInfo> selectedApps,
        bool autoRelaunchOtherApps)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new CloseAndDisableOutcome(
                new DeviceToggleResult(false, true, false, "Windows only."),
                [],
                0,
                false);
        }

        // Capture explorer.exe's normal-user token BEFORE stopping explorer.exe!
        using var savedToken = ProcessLockService.CaptureDesktopUserToken();

        var closedEntries = await ProcessLockService.CloseAppsAsync(selectedApps);
        bool closedExplorer = closedEntries.Any(e => e.IsWindowsExplorer);

        DeviceToggleResult toggleResult;
        try
        {
            toggleResult = await SetEnabledAsync(deviceId, false);
        }
        finally
        {
            // ALWAYS relaunch Windows Explorer immediately so the user's taskbar/desktop is never left closed!
            if (closedExplorer)
            {
                var explorerEntries = closedEntries.Where(e => e.IsWindowsExplorer).ToList();
                ProcessLockService.RelaunchApps(explorerEntries, savedToken);
            }
        }

        var otherApps = closedEntries.Where(e => !e.IsWindowsExplorer).ToList();
        int relaunchedCount = closedExplorer ? 1 : 0;
        IReadOnlyList<RelaunchAppEntry> pendingRelaunch = otherApps;

        if (autoRelaunchOtherApps && otherApps.Count > 0)
        {
            relaunchedCount += ProcessLockService.RelaunchApps(otherApps, savedToken);
            pendingRelaunch = [];
        }

        return new CloseAndDisableOutcome(
            ToggleResult: toggleResult,
            ClosedApps: pendingRelaunch,
            RelaunchedCount: relaunchedCount,
            ExplorerWasRestarted: closedExplorer);
    }

    public static bool RequestSystemRestart()
    {
        return OperatingSystem.IsWindows() && ProcessLockService.RequestSystemRestart();
    }

    /// <summary>
    /// Opens the native Windows Device Manager Properties dialog (General / Driver / Details / Events,
    /// including Update Driver, Roll Back Driver, Disable, and Uninstall buttons) for the exact device.
    /// </summary>
    public static bool OpenWindowsDeviceProperties(string deviceId)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(deviceId))
        {
            return false;
        }

        string safeId = deviceId.Replace("\"", string.Empty);
        string args = $"devmgr.dll,DeviceProperties_RunDLL /DeviceID \"{safeId}\"";

        try
        {
            // UseShellExecute = false inherits our current Administrator token when elevated so
            // Update Driver / Uninstall buttons are immediately active without an extra UAC step.
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "rundll32.exe"),
                Arguments = args,
                UseShellExecute = false
            });
            return true;
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "rundll32.exe",
                    Arguments = args,
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Could not open Windows device properties for '{deviceId}': {ex.Message}");
                return false;
            }
        }
    }

    public static async Task<IReadOnlyList<RelaunchAppEntry>> CloseLockingAppsAsync(IEnumerable<LockingAppInfo> apps)
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        return await ProcessLockService.CloseAppsAsync(apps);
    }

    public static Task<int> RelaunchAppsAsync(IEnumerable<RelaunchAppEntry> entries)
    {
        return Task.Run(() =>
        {
            if (!OperatingSystem.IsWindows())
            {
                return 0;
            }

            return ProcessLockService.RelaunchApps(entries);
        });
    }

    public static bool RestartAsAdministrator()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "--show",
                UseShellExecute = true,
                Verb = "runas"
            };

            Process.Start(startInfo);
            return true;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Could not restart elevated: {ex.Message}");
            return false;
        }
    }

    private static async Task<DeviceToggleResult> RunElevatedHelperAsync(string deviceId, bool enabled)
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return new DeviceToggleResult(false, !enabled, false, "Administrator privileges are required to enable or disable controllers.");
        }

        string action = enabled ? "enable" : "disable";
        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = $"--set-device {action} \"{deviceId}\"",
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return new DeviceToggleResult(false, !enabled, false, "Could not launch elevated device helper.");
            }

            await process.WaitForExitAsync();
            return process.ExitCode switch
            {
                0 => new DeviceToggleResult(true, enabled, false, enabled ? "Controller enabled." : "Controller disabled (no restart required)."),
                2 => new DeviceToggleResult(false, !enabled, true, "Another application locked the driver handle.", IsLockedOrBlocked: true),
                _ => new DeviceToggleResult(false, !enabled, false, $"Elevated driver update failed (exit code {process.ExitCode}).", IsLockedOrBlocked: !enabled)
            };
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new DeviceToggleResult(false, !enabled, false, "Elevation was canceled by the user.");
        }
        catch (Exception ex)
        {
            return new DeviceToggleResult(false, !enabled, false, ex.Message);
        }
    }
}

public sealed class WindowPlacementState
{
    public int? X { get; set; }
    public int? Y { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool IsMaximized { get; set; }
    public double? TopPaneRatio { get; set; }
}

public sealed class ControllerSettings
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ControllerConsole",
        "settings.json");

    public string? DefaultControllerId { get; set; }

    public bool ShowDisconnectedControllers { get; set; } = true;

    /// <summary>
    /// Persisted Dark Mode preference. Null follows the Windows system theme until toggled.
    /// </summary>
    public bool? UseDarkMode { get; set; }

    public WindowPlacementState? MainWindowPlacement { get; set; }

    public WindowPlacementState? LockingAppsWindowPlacement { get; set; }

    public bool SuppressStartupAdminPrompt { get; set; }

    public bool UseFahrenheit { get; set; }

    /// <summary>
    /// Game controller Instance IDs that Controller Console will attempt to disable
    /// automatically when exiting or when Windows shuts down/restarts (requires Administrator rights).
    /// </summary>
    public List<string> DisableOnCloseControllerIds { get; set; } = [];

    public static ControllerSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                return JsonSerializer.Deserialize<ControllerSettings>(File.ReadAllText(SettingsPath))
                    ?? new ControllerSettings();
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            Trace.WriteLine($"Could not load controller settings: {exception.Message}");
        }

        return new ControllerSettings();
    }

    public void Save()
    {
        try
        {
            string? directory = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (IOException exception)
        {
            Trace.WriteLine($"Could not save controller settings: {exception.Message}");
        }
    }
}
