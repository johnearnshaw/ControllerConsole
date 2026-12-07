using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

namespace ControllerConsole.Native;

[SupportedOSPlatform("windows")]
internal static partial class WindowsDeviceApi
{
    private const uint DIGCF_ALLCLASSES = 0x00000004;

    private const uint SPDRP_CONFIGFLAGS = 0x0000000A;
    private const uint SPDRP_PHYSICAL_DEVICE_OBJECT_NAME = 0x0000000E;
    private const uint CONFIGFLAG_DISABLED = 0x00000001;

    private const uint DIF_PROPERTYCHANGE = 0x00000012;
    private const uint DICS_ENABLE = 0x00000001;
    private const uint DICS_DISABLE = 0x00000002;
    private const uint DICS_FLAG_GLOBAL = 0x00000001;

    private const uint DI_NEEDRESTART = 0x00000080;
    private const uint DI_NEEDREBOOT = 0x00000100;

    private const uint CM_LOCATE_DEVNODE_NORMAL = 0x00000000;
    private const uint CM_DISABLE_POLITE = 0x00000000;
    private const uint CM_DISABLE_ABSOLUTE = 0x00000001;
    private const uint CM_DISABLE_UI_NOT_OK = 0x00000004;
    private const uint CM_DISABLE_PERSIST = 0x00000008;
    private const uint CM_REMOVE_UI_NOT_OK = 0x00000001;
    private const uint CM_REMOVE_NO_RESTART = 0x00000002;
    private const uint CM_REENUMERATE_NORMAL = 0x00000000;
    private const uint CM_REENUMERATE_SYNCHRONOUS = 0x00000001;

    internal const uint CR_SUCCESS = 0x00000000;
    private const uint CR_INVALID_FLAG = 0x00000004;
    private const uint CR_FAILURE = 0x00000013;
    internal const uint CR_REMOVE_VETOED = 0x00000017;
    private const uint CR_NOT_DISABLEABLE = 0x00000028;
    private const uint CR_ACCESS_DENIED = 0x00000033;

    private const uint DN_STARTED = 0x00000008;
    private const uint DN_NEED_RESTART = 0x00000100;
    private const uint DN_HAS_PROBLEM = 0x00000400;
    private const uint DN_DISABLEABLE = 0x00002000;

    private const uint CM_PROB_NEED_RESTART = 14;
    private const uint CM_PROB_WILL_BE_REMOVED = 21;
    private const uint CM_PROB_DISABLED = 22;

    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    private const uint DEVPROP_TYPE_FILETIME = 0x00000010;
    private const uint DEVPROP_TYPE_BOOLEAN = 0x00000011;
    private const uint DEVPROP_TYPE_STRING = 0x00000012;
    private const uint DEVPROP_TYPE_STRING_LIST = 0x00002012;

    private static readonly nint INVALID_HANDLE_VALUE = new(-1);

    private static readonly DEVPROPKEY DEVPKEY_Device_DeviceDesc = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);
    private static readonly DEVPROPKEY DEVPKEY_Device_HardwareIds = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 3);
    private static readonly DEVPROPKEY DEVPKEY_Device_CompatibleIds = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 4);
    private static readonly DEVPROPKEY DEVPKEY_Device_Service = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 6);
    private static readonly DEVPROPKEY DEVPKEY_Device_Class = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 9);
    private static readonly DEVPROPKEY DEVPKEY_Device_Manufacturer = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 13);
    private static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    private static readonly DEVPROPKEY DEVPKEY_Device_LocationInfo = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 15);
    private static readonly DEVPROPKEY DEVPKEY_Device_EnumeratorName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 24);
    private static readonly DEVPROPKEY DEVPKEY_Device_BusReportedDeviceDesc = new(new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), 4);
    private static readonly DEVPROPKEY DEVPKEY_Device_IsPresent = new(new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), 5);
    private static readonly DEVPROPKEY DEVPKEY_Device_Parent = new(new Guid("4340a6c5-93fa-4706-972c-7b648008a5a7"), 8);
    private static readonly DEVPROPKEY DEVPKEY_Device_DriverDate = new(new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), 2);
    private static readonly DEVPROPKEY DEVPKEY_Device_DriverVersion = new(new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), 3);
    private static readonly DEVPROPKEY DEVPKEY_Device_DriverInfPath = new(new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), 5);
    private static readonly DEVPROPKEY DEVPKEY_Device_DriverProvider = new(new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), 9);

    private static readonly nint HKEY_CURRENT_USER = unchecked((nint)0x80000001);
    private static readonly nint HKEY_LOCAL_MACHINE = unchecked((nint)0x80000002);
    private const uint RRF_RT_REG_SZ = 0x00000002;

    // Classes that are strictly NOT game controllers (prevents false positives on system/storage/network/USB host controllers).
    private static readonly HashSet<string> ExcludedClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "USB", "Net", "DiskDrive", "HDC", "SCSIAdapter", "Display",
        "MEDIA", "AudioEndpoint", "Keyboard", "Mouse", "Monitor", "Printer",
        "Ports", "Bluetooth", "Volume", "Firmware", "Processor", "Battery",
        "Computer", "Camera", "Image", "Modem", "SmartCardReader", "Biometric",
        "SoftwareDevice", "SoftwareComponent", "SecurityDevices", "Sensor"
    };

    // Classes that make a parent USB device UNSAFE to disable (we must never accidentally disable a keyboard, mouse, audio, or disk).
    private static readonly HashSet<string> UnsafeSiblingClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Keyboard", "Mouse", "MEDIA", "AudioEndpoint", "DiskDrive", "Volume",
        "Net", "Display", "Camera", "Image", "Ports", "Printer", "SmartCardReader",
        "Biometric", "Modem", "System"
    };

    private static readonly string[] UnsafeHidUsageTokens =
    [
        "HID_DEVICE_UP:0001_U:0002", // Mouse
        "HID_DEVICE_UP:0001_U:0006", // Keyboard
        "HID_DEVICE_UP:0001_U:0007", // Keypad
        "HID_DEVICE_UP:0001_U:0080"  // System Control (Power/Sleep)
    ];

    // Dedicated Windows game controller PnP classes.
    private static readonly HashSet<string> DedicatedControllerClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "XboxPeripherals",
        "XnaComposite",
        "XboxComposite",
        "GameController",
        "Xbox360"
    };

    // Dedicated game controller kernel drivers/services.
    private static readonly HashSet<string> DedicatedControllerServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "xusb22",
        "xusb21",
        "xboxgip",
        "xinputhid",
        "vjoy",
        "dc1-controller"
    };

    // HID Usage Page / Usage hardware ID prefixes that identify real game controllers/joysticks/sim controls.
    private static readonly string[] HidControllerUsageTokens =
    [
        "HID_DEVICE_UP:0001_U:0004", // Generic Desktop: Joystick
        "HID_DEVICE_UP:0001_U:0005", // Generic Desktop: Game Pad
        "HID_DEVICE_UP:0001_U:0008", // Generic Desktop: Multi-axis Controller
        "HID_DEVICE_UP:0002_U:",     // Simulation Controls (Flight Stick, Wheel, Throttle, Pedals)
        "HID_DEVICE_UP:0005_U:"      // Game Controls (3D Game Controller, Pinball, etc.)
    ];

    // Generic Windows descriptions that we try to replace with a real product name.
    private static readonly HashSet<string> GenericDescriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "HID-compliant game controller",
        "HID-compliant vendor-defined device",
        "HID-compliant device",
        "USB Input Device",
        "USB Composite Device",
        "Bluetooth HID Device",
        "Bluetooth LE Generic Attribute Service",
        "Bluetooth Low Energy GATT compliant HID device",
        "Bluetooth XINPUT compatible input device",
        "Microsoft Bluetooth LE Enumerator",
        "Virtual Gamepad Emulation Bus"
    };

    private static readonly Dictionary<string, string> KnownVidPidNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["VID_045E&PID_028E"] = "Xbox 360 Controller",
        ["VID_045E&PID_028F"] = "Xbox 360 Wireless Controller",
        ["VID_045E&PID_02A1"] = "Xbox 360 Wireless Controller",
        ["VID_045E&PID_02D1"] = "Xbox One Controller",
        ["VID_045E&PID_02DD"] = "Xbox One Controller",
        ["VID_045E&PID_02E0"] = "Xbox One S Controller (Bluetooth)",
        ["VID_045E&PID_02E3"] = "Xbox Elite Wireless Controller",
        ["VID_045E&PID_02EA"] = "Xbox One S Controller",
        ["VID_045E&PID_02FD"] = "Xbox One S Controller (Bluetooth)",
        ["VID_045E&PID_0B00"] = "Xbox Elite Wireless Controller Series 2",
        ["VID_045E&PID_0B05"] = "Xbox Elite Wireless Controller Series 2 (Bluetooth)",
        ["VID_045E&PID_0B12"] = "Xbox Series X|S Controller",
        ["VID_045E&PID_0B13"] = "Xbox Series X|S Controller (Bluetooth)",
        ["VID_045E&PID_0B20"] = "Xbox Wireless Controller (Bluetooth LE)",
        ["VID_045E&PID_0B22"] = "Xbox Elite Wireless Controller Series 2 (Bluetooth LE)",
        ["VID_054C&PID_0268"] = "PlayStation 3 DualShock 3 Controller",
        ["VID_054C&PID_05C4"] = "DualShock 4 Wireless Controller",
        ["VID_054C&PID_09CC"] = "DualShock 4 Wireless Controller (v2)",
        ["VID_054C&PID_0CE6"] = "DualSense Wireless Controller",
        ["VID_054C&PID_0DF2"] = "DualSense Edge Wireless Controller",
        ["VID_057E&PID_2006"] = "Nintendo Switch Joy-Con (L)",
        ["VID_057E&PID_2007"] = "Nintendo Switch Joy-Con (R)",
        ["VID_057E&PID_2009"] = "Nintendo Switch Pro Controller",
        ["VID_28DE&PID_1102"] = "Valve Steam Controller",
        ["VID_28DE&PID_1142"] = "Valve Steam Controller (Wireless)",
        ["VID_28DE&PID_1205"] = "Steam Deck Controller",
        ["VID_046D&PID_C21D"] = "Logitech Gamepad F310",
        ["VID_046D&PID_C21E"] = "Logitech Gamepad F510",
        ["VID_046D&PID_C21F"] = "Logitech Wireless Gamepad F710",
        ["VID_046D&PID_C24F"] = "Logitech G29 Driving Force Racing Wheel",
        ["VID_046D&PID_C262"] = "Logitech G920 Driving Force Racing Wheel",
        ["VID_046D&PID_C266"] = "Logitech G923 Racing Wheel"
    };

    private static readonly Regex VidPidRegex = new(
        @"VID[_&](?:[0-9A-Fa-f]{2,4})?(?<vid>[0-9A-Fa-f]{4})(?![0-9A-Fa-f]).*?PID[_&](?<pid>[0-9A-Fa-f]{4})(?![0-9A-Fa-f])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsAdministrator()
    {
        try
        {
            return IsUserAnAdmin();
        }
        catch
        {
            return false;
        }
    }

    public static IReadOnlyList<ControllerDevice> EnumerateControllers()
    {
        var allDevices = SnapshotAllPnPDevices();
        var childrenMap = BuildChildrenMap(allDevices);
        return EnumerateControllersFromSnapshot(allDevices, childrenMap);
    }

    private static IReadOnlyList<ControllerDevice> EnumerateControllersFromSnapshot(
        Dictionary<string, RawDeviceInfo> allDevices,
        Dictionary<string, List<RawDeviceInfo>> childrenMap)
    {

        // Step 1: Filter down to genuine game controller nodes.
        var candidates = allDevices.Values
            .Where(IsGameControllerNode)
            .ToList();

        // Step 2: Deduplicate Xbox/XInput child HID nodes whose parent is already a dedicated Xbox controller node.
        var dedicatedParentIds = new HashSet<string>(
            candidates
                .Where(IsDedicatedXboxOrControllerParent)
                .Select(d => d.InstanceId),
            StringComparer.OrdinalIgnoreCase);

        var filtered = new List<RawDeviceInfo>();
        foreach (var candidate in candidates)
        {
            if (IsChildOfDedicatedController(candidate, dedicatedParentIds, allDevices))
            {
                continue;
            }

            filtered.Add(candidate);
        }

        // Step 3: Resolve safe parent USB Input Device nodes.
        // Many USB HID child nodes cannot be disabled directly (DN_DISABLEABLE = 0 or ERROR_INVALID_DATA),
        // and disabling the dedicated USB Input Device node cleanly emulates unplugging the USB controller.
        var emittedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var built = new List<ControllerDevice>(filtered.Count);

        foreach (var raw in filtered)
        {
            RawDeviceInfo? safeUsbParent = FindSafeUsbControllerParent(raw, allDevices, childrenMap);

            // Promote to the safe USB parent automatically when:
            //  - the HID child itself is NOT disableable, OR
            //  - the USB parent is a dedicated USB Input Device (HidUsb) that only owns this controller (no keyboard/mouse/audio).
            // This cleanly emulates unplugging the USB controller and avoids ERROR_INVALID_DATA on non-disableable HID PDOs.
            bool hidDirectlyDisableable = !raw.IsPresent || (raw.Status & DN_DISABLEABLE) != 0;
            bool promoteToUsbParent = safeUsbParent is not null &&
                (!hidDirectlyDisableable ||
                 string.Equals(safeUsbParent.Service, "HidUsb", StringComparison.OrdinalIgnoreCase));

            RawDeviceInfo targetNode = promoteToUsbParent ? safeUsbParent! : raw;
            if (!emittedTargets.Add(targetNode.InstanceId))
            {
                continue;
            }

            string? alternateUsbParentId = (!promoteToUsbParent && safeUsbParent is not null)
                ? safeUsbParent.InstanceId
                : null;

            string displayName = ResolveFriendlyName(raw, allDevices);
            string? vidPid = ExtractVidPid(raw, allDevices) ?? ExtractVidPid(targetNode, allDevices);
            string connectionType = DetermineConnectionType(targetNode, allDevices);
            string driverName = !string.IsNullOrWhiteSpace(targetNode.Service)
                ? targetNode.Service
                : (!string.IsNullOrWhiteSpace(targetNode.DeviceClass) ? targetNode.DeviceClass : "HID");

            bool isDisabledByProblem = targetNode.IsPresent &&
                (targetNode.Status & DN_HAS_PROBLEM) != 0 &&
                targetNode.ProblemCode == CM_PROB_DISABLED;
            bool isDisabledByConfig = (targetNode.ConfigFlags & CONFIGFLAG_DISABLED) != 0;
            bool isEnabled = !(isDisabledByProblem || isDisabledByConfig);

            bool needsRestart = targetNode.IsPresent && (
                (targetNode.Status & DN_NEED_RESTART) != 0 ||
                ((targetNode.Status & DN_HAS_PROBLEM) != 0 &&
                 (targetNode.ProblemCode == CM_PROB_NEED_RESTART || targetNode.ProblemCode == CM_PROB_WILL_BE_REMOVED)));

            // Collect all NT kernel PDO names in this controller's subtree so we can detect locking processes.
            var pdoNames = CollectSubtreePdoNames(targetNode.InstanceId, allDevices, childrenMap);
            if (!string.IsNullOrWhiteSpace(raw.PdoName) && !pdoNames.Contains(raw.PdoName, StringComparer.OrdinalIgnoreCase))
            {
                pdoNames.Add(raw.PdoName);
            }

            var style = DetectControllerStyle(displayName, vidPid, targetNode, raw);
            bool isLightGun = TryDetectLightGun(raw, targetNode, allDevices, out string? lightGunBrand);
            var category = isLightGun ? DeviceCategory.LightGun : DeviceCategory.GameController;
            if (isLightGun)
            {
                style = ControllerStyle.LightGun;
            }

            built.Add(new ControllerDevice(
                Id: targetNode.InstanceId,
                Name: displayName,
                DeviceDescription: targetNode.DeviceDesc ?? raw.DeviceDesc ?? "Game Controller",
                ConnectionType: connectionType,
                DriverName: driverName,
                HardwareTag: vidPid,
                IsConnected: targetNode.IsPresent,
                IsEnabled: isEnabled,
                NeedsRestart: needsRestart,
                ProblemCode: targetNode.ProblemCode,
                ParentUsbDeviceId: alternateUsbParentId,
                IsUsbDeviceTarget: targetNode.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase),
                KernelPdoNames: pdoNames,
                Category: category,
                Style: style,
                DeviceClass: targetNode.DeviceClass ?? raw.DeviceClass,
                Manufacturer: ResolveManufacturer(targetNode, raw, allDevices),
                DriverVersion: targetNode.DriverVersion ?? raw.DriverVersion,
                DriverDate: targetNode.DriverDate ?? raw.DriverDate,
                DriverProvider: targetNode.DriverProvider ?? raw.DriverProvider,
                DriverInfPath: targetNode.DriverInfPath ?? raw.DriverInfPath,
                LocationInfo: targetNode.LocationInfo ?? raw.LocationInfo,
                EnumeratorName: targetNode.EnumeratorName ?? raw.EnumeratorName,
                SubTypeLabel: isLightGun ? (lightGunBrand ?? "Light Gun") : FormatControllerStyleLabel(style),
                IsLightGun: isLightGun,
                IsSystemCritical: false,
                IsDisableable: !targetNode.IsPresent || (targetNode.Status & DN_DISABLEABLE) != 0,
                HardwareIds: targetNode.HardwareIds.Length > 0 ? targetNode.HardwareIds : raw.HardwareIds));
        }

        // Step 4: Disambiguate identical display names (e.g., two identical controllers) and assign player order.
        var nameCounts = built
            .GroupBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.CurrentCultureIgnoreCase);

        var nameIndices = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
        int activeOrder = 0;
        return built
            .OrderByDescending(c => c.IsConnected && c.IsEnabled)
            .ThenByDescending(c => c.IsConnected)
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .Select(c =>
            {
                int? order = (c.IsConnected && c.IsEnabled) ? ++activeOrder : null;
                if (nameCounts[c.Name] > 1)
                {
                    int num = nameIndices.GetValueOrDefault(c.Name) + 1;
                    nameIndices[c.Name] = num;
                    return c with { Name = $"{c.Name} #{num}", ControllerOrder = order };
                }

                return c with { ControllerOrder = order };
            })
            .ToArray();
    }

    public static IReadOnlyList<string> GetSubtreePdoNames(string deviceInstanceId)
    {
        var allDevices = SnapshotAllPnPDevices();
        var childrenMap = BuildChildrenMap(allDevices);
        return CollectSubtreePdoNames(deviceInstanceId, allDevices, childrenMap);
    }

    public static string? FindSafeUsbParentForDevice(string deviceInstanceId)
    {
        var allDevices = SnapshotAllPnPDevices();
        if (!allDevices.TryGetValue(deviceInstanceId, out var raw))
        {
            return null;
        }

        var childrenMap = BuildChildrenMap(allDevices);
        return FindSafeUsbControllerParent(raw, allDevices, childrenMap)?.InstanceId;
    }

    public static DeviceToggleResult RestartDevice(string deviceInstanceId)
    {
        if (string.IsNullOrWhiteSpace(deviceInstanceId))
        {
            return new DeviceToggleResult(false, false, false, "Device instance ID was empty.");
        }

        // Attempt a clean stop + start cycle to clear stale driver states.
        var disableResult = SetSingleDeviceEnabled(deviceInstanceId, enable: false);
        System.Threading.Thread.Sleep(250);
        var enableResult = SetSingleDeviceEnabled(deviceInstanceId, enable: true);

        if (enableResult.Success && !enableResult.RequiresRestart)
        {
            return enableResult with { Message = "Controller driver restarted cleanly." };
        }

        return enableResult.Success
            ? enableResult
            : (disableResult.RequiresRestart ? disableResult : enableResult);
    }

    public static DeviceToggleResult SetDeviceEnabled(string deviceInstanceId, bool enable)
    {
        if (string.IsNullOrWhiteSpace(deviceInstanceId))
        {
            return new DeviceToggleResult(false, false, false, "Device instance ID was empty.");
        }

        var result = SetSingleDeviceEnabled(deviceInstanceId, enable);
        if (result.Success || enable)
        {
            return result;
        }

        // If disabling a child HID node failed (e.g. ERROR_INVALID_DATA / not disableable),
        // automatically check if there is a safe dedicated parent USB Input Device we can disable instead.
        if (deviceInstanceId.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase))
        {
            string? safeUsbParent = FindSafeUsbParentForDevice(deviceInstanceId);
            if (!string.IsNullOrWhiteSpace(safeUsbParent) &&
                !string.Equals(safeUsbParent, deviceInstanceId, StringComparison.OrdinalIgnoreCase))
            {
                var parentResult = SetSingleDeviceEnabled(safeUsbParent, false);
                if (parentResult.Success)
                {
                    return parentResult with
                    {
                        TargetDeviceId = safeUsbParent,
                        Message = "Disabled parent USB controller device (emulates unplugging; no restart required)."
                    };
                }

                // Return the richer diagnostic (including any veto name from the parent USB node).
                return parentResult with
                {
                    FallbackUsbDeviceId = safeUsbParent
                };
            }
        }

        return result;
    }

    private static DeviceToggleResult SetSingleDeviceEnabled(string deviceInstanceId, bool enable)
    {
        nint devInfoSet = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (devInfoSet == INVALID_HANDLE_VALUE || devInfoSet == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            return new DeviceToggleResult(false, !enable, false, new Win32Exception(err).Message, TargetDeviceId: deviceInstanceId);
        }

        try
        {
            var devInfoData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            if (!SetupDiOpenDeviceInfoW(devInfoSet, deviceInstanceId, IntPtr.Zero, 0, ref devInfoData))
            {
                int err = Marshal.GetLastWin32Error();
                return new DeviceToggleResult(
                    false,
                    !enable,
                    false,
                    $"Device not found ({new Win32Exception(err).Message}).",
                    TargetDeviceId: deviceInstanceId);
            }

            ClearInstallRestartFlags(devInfoSet, ref devInfoData);

            var propChange = new SP_PROPCHANGE_PARAMS
            {
                ClassInstallHeader = new SP_CLASSINSTALL_HEADER
                {
                    cbSize = (uint)Marshal.SizeOf<SP_CLASSINSTALL_HEADER>(),
                    InstallFunction = DIF_PROPERTYCHANGE
                },
                StateChange = enable ? DICS_ENABLE : DICS_DISABLE,
                Scope = DICS_FLAG_GLOBAL,
                HwProfile = 0
            };

            bool installerSucceeded = false;
            int installerError = 0;

            if (SetupDiSetClassInstallParamsW(
                devInfoSet,
                ref devInfoData,
                ref propChange,
                (uint)Marshal.SizeOf<SP_PROPCHANGE_PARAMS>()))
            {
                installerSucceeded = SetupDiCallClassInstaller(DIF_PROPERTYCHANGE, devInfoSet, ref devInfoData);
                if (!installerSucceeded)
                {
                    installerError = Marshal.GetLastWin32Error();
                    // Fallback: invoke SetupDiChangeState directly in case the class installer rejected DIF_PROPERTYCHANGE.
                    if (SetupDiChangeState(devInfoSet, ref devInfoData))
                    {
                        installerSucceeded = true;
                        installerError = 0;
                    }
                }
            }
            else
            {
                installerError = Marshal.GetLastWin32Error();
            }

            bool flaggedRestart = CheckAndClearInstallRestartFlags(devInfoSet, ref devInfoData);
            bool isPresent = CM_Locate_DevNodeW(out uint liveDevInst, deviceInstanceId, CM_LOCATE_DEVNODE_NORMAL) == CR_SUCCESS;

            string? vetoTypeName = null;
            string? vetoObjectName = null;
            uint lastCmResult = CR_SUCCESS;

            if (isPresent)
            {
                bool liveStatusOk = CM_Get_DevNode_Status(out uint status, out uint problem, liveDevInst, 0) == CR_SUCCESS;
                bool liveNeedsRestart = liveStatusOk && (
                    (status & DN_NEED_RESTART) != 0 ||
                    ((status & DN_HAS_PROBLEM) != 0 && (problem == CM_PROB_NEED_RESTART || problem == CM_PROB_WILL_BE_REMOVED)));

                if (!enable)
                {
                    bool alreadyDisabledCleanly = liveStatusOk &&
                        (status & DN_HAS_PROBLEM) != 0 &&
                        problem == CM_PROB_DISABLED &&
                        !liveNeedsRestart &&
                        !flaggedRestart;

                    if (!alreadyDisabledCleanly)
                    {
                        // If the device is already flagged as needing restart from an earlier locked attempt,
                        // try CM_Query_And_Remove_SubTreeW first now that handles may have been closed -
                        // if nothing vetoes it, this cleanly tears down the stuck devnode without a reboot.
                        if (liveNeedsRestart)
                        {
                            var probeVetoBuf = new char[512];
                            uint probeRemove = CM_Query_And_Remove_SubTreeW(
                                liveDevInst,
                                out uint probeVetoType,
                                probeVetoBuf,
                                (uint)probeVetoBuf.Length,
                                CM_REMOVE_UI_NOT_OK | CM_REMOVE_NO_RESTART);

                            if (probeRemove == CR_SUCCESS)
                            {
                                SetConfigFlagDisabled(devInfoSet, ref devInfoData, disabled: true);
                                installerSucceeded = true;
                                installerError = 0;
                                lastCmResult = CR_SUCCESS;
                            }
                            else if (probeRemove == CR_REMOVE_VETOED)
                            {
                                lastCmResult = probeRemove;
                                vetoTypeName = FormatVetoType(probeVetoType);
                                vetoObjectName = new string(probeVetoBuf).TrimEnd('\0');
                            }
                        }

                        if (!installerSucceeded)
                        {
                            // Attempt 1: Persistent polite disable (no UI).
                            lastCmResult = CM_Disable_DevNode(liveDevInst, CM_DISABLE_UI_NOT_OK | CM_DISABLE_PERSIST);

                            // Attempt 2: Absolute (force) disable without CM_DISABLE_PERSIST (combining ABSOLUTE + PERSIST
                            // can return CR_INVALID_FLAG on some Windows builds), then persist CONFIGFLAG_DISABLED directly.
                            if (lastCmResult != CR_SUCCESS)
                            {
                                lastCmResult = CM_Disable_DevNode(liveDevInst, CM_DISABLE_ABSOLUTE | CM_DISABLE_UI_NOT_OK);
                            }

                            if (lastCmResult == CR_SUCCESS)
                            {
                                SetConfigFlagDisabled(devInfoSet, ref devInfoData, disabled: true);
                                installerSucceeded = true;
                                installerError = 0;
                            }
                            else
                            {
                                // Attempt 3: Probe removal via CM_Query_And_Remove_SubTreeW.
                                // If nothing vetoes it, this cleanly stops & unplugs the USB/HID subtree right now!
                                // If an application vetoes it, Windows tells us the EXACT veto type and app/driver name!
                                var vetoBuffer = new char[512];
                                uint removeRes = CM_Query_And_Remove_SubTreeW(
                                    liveDevInst,
                                    out uint vetoType,
                                    vetoBuffer,
                                    (uint)vetoBuffer.Length,
                                    CM_REMOVE_UI_NOT_OK | CM_REMOVE_NO_RESTART);

                                if (removeRes == CR_SUCCESS)
                                {
                                    SetConfigFlagDisabled(devInfoSet, ref devInfoData, disabled: true);
                                    installerSucceeded = true;
                                    installerError = 0;
                                    lastCmResult = CR_SUCCESS;
                                }
                                else if (removeRes == CR_REMOVE_VETOED)
                                {
                                    lastCmResult = removeRes;
                                    vetoTypeName = FormatVetoType(vetoType);
                                    vetoObjectName = new string(vetoBuffer).TrimEnd('\0');
                                }
                            }
                        }
                    }
                }
                else
                {
                    // Enabling a present device: clear CONFIGFLAG_DISABLED and start the devnode immediately.
                    SetConfigFlagDisabled(devInfoSet, ref devInfoData, disabled: false);

                    bool stillDisabled = liveStatusOk && (status & DN_HAS_PROBLEM) != 0 && problem == CM_PROB_DISABLED;
                    if (!installerSucceeded || stillDisabled)
                    {
                        lastCmResult = CM_Enable_DevNode(liveDevInst, 0);
                        if (lastCmResult == CR_SUCCESS)
                        {
                            installerSucceeded = true;
                            installerError = 0;
                        }
                    }

                    // If the device is enabled but hasn't started yet, re-enumerate its parent so Windows starts it live.
                    if (CM_Get_DevNode_Status(out uint postStatus, out uint postProblem, liveDevInst, 0) == CR_SUCCESS &&
                        (postStatus & DN_STARTED) == 0 &&
                        postProblem == 0)
                    {
                        if (CM_Get_Parent(out uint parentDevInst, liveDevInst, 0) == CR_SUCCESS)
                        {
                            CM_Reenumerate_DevNode(parentDevInst, CM_REENUMERATE_SYNCHRONOUS);
                        }
                    }
                }

                // Re-read authoritative live status (note: if CM_Query_And_Remove_SubTreeW unplugged it, it is no longer present!).
                bool stillPresent = CM_Locate_DevNodeW(out uint postDevInst, deviceInstanceId, CM_LOCATE_DEVNODE_NORMAL) == CR_SUCCESS;
                if (!stillPresent && !enable && installerSucceeded)
                {
                    return new DeviceToggleResult(
                        Success: true,
                        IsEnabled: false,
                        RequiresRestart: false,
                        Message: "Controller stopped and virtually unplugged (no restart required).",
                        TargetDeviceId: deviceInstanceId);
                }

                if (stillPresent && CM_Get_DevNode_Status(out uint finalStatus, out uint finalProblem, postDevInst, 0) == CR_SUCCESS)
                {
                    bool finalDisabled = (finalStatus & DN_HAS_PROBLEM) != 0 && finalProblem == CM_PROB_DISABLED;
                    bool finalNeedsRestart = (finalStatus & DN_NEED_RESTART) != 0 ||
                        ((finalStatus & DN_HAS_PROBLEM) != 0 &&
                         (finalProblem == CM_PROB_NEED_RESTART || finalProblem == CM_PROB_WILL_BE_REMOVED));

                    if (!installerSucceeded && finalDisabled == !enable)
                    {
                        installerSucceeded = true;
                    }

                    if (!installerSucceeded)
                    {
                        string detail = BuildFailureMessage(enable, installerError, lastCmResult, vetoTypeName, vetoObjectName);
                        bool isLocked = finalNeedsRestart ||
                            lastCmResult == CR_REMOVE_VETOED ||
                            installerError == 13 || // ERROR_INVALID_DATA often occurs when a device/driver rejects disable
                            lastCmResult == CR_NOT_DISABLEABLE;

                        return new DeviceToggleResult(
                            Success: false,
                            IsEnabled: !finalDisabled,
                            RequiresRestart: finalNeedsRestart,
                            Message: detail,
                            TargetDeviceId: deviceInstanceId,
                            VetoType: vetoTypeName,
                            VetoName: vetoObjectName,
                            IsLockedOrBlocked: isLocked);
                    }

                    if (finalNeedsRestart)
                    {
                        return new DeviceToggleResult(
                            Success: false,
                            IsEnabled: !finalDisabled,
                            RequiresRestart: true,
                            Message: "Another running application is holding an open handle to this controller. Close the locking app(s) and retry to disable without restarting Windows.",
                            TargetDeviceId: deviceInstanceId,
                            VetoType: vetoTypeName,
                            VetoName: vetoObjectName,
                            IsLockedOrBlocked: true);
                    }

                    return new DeviceToggleResult(
                        Success: true,
                        IsEnabled: !finalDisabled,
                        RequiresRestart: false,
                        Message: enable ? "Controller enabled (active immediately)." : "Controller disabled (no restart required).",
                        TargetDeviceId: deviceInstanceId);
                }
            }

            // Disconnected (installed/phantom) or virtually-unplugged device: update persisted ConfigFlags.
            if (enable)
            {
                SetConfigFlagDisabled(devInfoSet, ref devInfoData, disabled: false);
                // Re-enumerate the parent (e.g., USB hub/controller) so a virtually-unplugged USB controller comes right back!
                string? parentId = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_Parent);
                if (!string.IsNullOrWhiteSpace(parentId) &&
                    CM_Locate_DevNodeW(out uint parentDevInst, parentId, CM_LOCATE_DEVNODE_NORMAL) == CR_SUCCESS)
                {
                    CM_Reenumerate_DevNode(parentDevInst, CM_REENUMERATE_SYNCHRONOUS);
                }
            }

            if (!installerSucceeded)
            {
                return new DeviceToggleResult(
                    Success: false,
                    IsEnabled: !enable,
                    RequiresRestart: false,
                    Message: BuildFailureMessage(enable, installerError, lastCmResult, vetoTypeName, vetoObjectName),
                    TargetDeviceId: deviceInstanceId,
                    IsLockedOrBlocked: !enable);
            }

            uint finalConfigFlags = GetConfigFlags(devInfoSet, ref devInfoData);
            bool configDisabled = (finalConfigFlags & CONFIGFLAG_DISABLED) != 0;

            return new DeviceToggleResult(
                Success: true,
                IsEnabled: !configDisabled,
                RequiresRestart: false,
                Message: enable
                    ? "Controller enabled."
                    : "Installed controller disabled (will remain disabled when connected).",
                TargetDeviceId: deviceInstanceId);
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfoSet);
        }
    }

    private static string BuildFailureMessage(bool enable, int win32Error, uint cmResult, string? vetoType, string? vetoName)
    {
        string verb = enable ? "enable" : "disable";
        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(vetoType))
        {
            string vetoDetail = string.IsNullOrWhiteSpace(vetoName)
                ? $"Blocked by {vetoType}."
                : $"Blocked by {vetoType}: {vetoName}.";
            parts.Add(vetoDetail);
        }

        if (cmResult == CR_NOT_DISABLEABLE)
        {
            parts.Add("Windows marked this device node as non-disableable.");
        }
        else if (cmResult != CR_SUCCESS && cmResult != CR_REMOVE_VETOED)
        {
            parts.Add($"PnP Configuration Manager returned code 0x{cmResult:X}.");
        }

        if (win32Error != 0)
        {
            parts.Add($"Windows error ({win32Error}): {new Win32Exception(win32Error).Message}");
        }

        return parts.Count == 0
            ? $"Could not {verb} device."
            : $"Could not {verb} device. {string.Join(" ", parts)}";
    }

    private static string FormatVetoType(uint vetoType) => vetoType switch
    {
        1 => "Legacy Device",
        2 => "Pending Close",
        3 => "Running Application",
        4 => "Windows Service",
        5 => "Open Device Handle",
        6 => "Device",
        7 => "Driver",
        8 => "Illegal Device Request",
        9 => "Insufficient Power",
        10 => "Non-Disableable Device",
        11 => "Legacy Driver",
        12 => "Insufficient Rights",
        13 => "Already Removed",
        _ => $"PnP Veto ({vetoType})"
    };

    private static Dictionary<string, RawDeviceInfo> SnapshotAllPnPDevices()
    {
        nint devInfoSet = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_ALLCLASSES);
        if (devInfoSet == INVALID_HANDLE_VALUE || devInfoSet == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to query Windows PnP devices.");
        }

        try
        {
            var allDevices = new Dictionary<string, RawDeviceInfo>(StringComparer.OrdinalIgnoreCase);
            var devInfoData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };

            for (uint index = 0; SetupDiEnumDeviceInfo(devInfoSet, index, ref devInfoData); index++)
            {
                string? instanceId = GetDeviceInstanceId(devInfoSet, ref devInfoData);
                if (string.IsNullOrWhiteSpace(instanceId))
                {
                    continue;
                }

                string? deviceClass = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_Class);
                string? service = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_Service);
                string? deviceDesc = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_DeviceDesc);
                string? friendlyName = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_FriendlyName);
                string? busDesc = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_BusReportedDeviceDesc);
                string? manufacturer = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_Manufacturer);
                string? parentId = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_Parent);
                string? locationInfo = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_LocationInfo);
                string? enumeratorName = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_EnumeratorName);
                string? driverVersion = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_DriverVersion);
                string? driverDate = GetFileTimeDateProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_DriverDate);
                string? driverProvider = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_DriverProvider);
                string? driverInfPath = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_DriverInfPath);
                string[] hardwareIds = GetMultiStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_HardwareIds);
                string[] compatibleIds = GetMultiStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_CompatibleIds);
                bool isPresent = GetBooleanProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_IsPresent) ?? false;
                uint configFlags = GetConfigFlags(devInfoSet, ref devInfoData);
                string? pdoName = GetRegistryStringProperty(devInfoSet, ref devInfoData, SPDRP_PHYSICAL_DEVICE_OBJECT_NAME);

                uint status = 0;
                uint problemCode = 0;
                bool hasLiveNode = CM_Locate_DevNodeW(out uint liveDevInst, instanceId, CM_LOCATE_DEVNODE_NORMAL) == CR_SUCCESS;
                if (hasLiveNode)
                {
                    isPresent = true;
                    if (CM_Get_DevNode_Status(out uint s, out uint p, liveDevInst, 0) == CR_SUCCESS)
                    {
                        status = s;
                        problemCode = p;
                    }
                }

                allDevices[instanceId] = new RawDeviceInfo(
                    InstanceId: instanceId,
                    DeviceClass: deviceClass,
                    Service: service,
                    DeviceDesc: deviceDesc,
                    FriendlyName: friendlyName,
                    BusReportedDesc: busDesc,
                    Manufacturer: manufacturer,
                    ParentId: parentId,
                    HardwareIds: hardwareIds,
                    CompatibleIds: compatibleIds,
                    IsPresent: isPresent,
                    ConfigFlags: configFlags,
                    Status: status,
                    ProblemCode: problemCode,
                    PdoName: pdoName,
                    DriverVersion: driverVersion,
                    DriverDate: driverDate,
                    DriverProvider: driverProvider,
                    DriverInfPath: driverInfPath,
                    LocationInfo: locationInfo,
                    EnumeratorName: enumeratorName);
            }

            return allDevices;
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfoSet);
        }
    }

    private static Dictionary<string, List<RawDeviceInfo>> BuildChildrenMap(Dictionary<string, RawDeviceInfo> allDevices)
    {
        var map = new Dictionary<string, List<RawDeviceInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var dev in allDevices.Values)
        {
            if (string.IsNullOrWhiteSpace(dev.ParentId))
            {
                continue;
            }

            if (!map.TryGetValue(dev.ParentId, out var list))
            {
                list = [];
                map[dev.ParentId] = list;
            }

            list.Add(dev);
        }

        return map;
    }

    private static List<string> CollectSubtreePdoNames(
        string rootInstanceId,
        Dictionary<string, RawDeviceInfo> allDevices,
        Dictionary<string, List<RawDeviceInfo>> childrenMap)
    {
        var result = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();
        queue.Enqueue(rootInstanceId);

        while (queue.Count > 0)
        {
            string currentId = queue.Dequeue();
            if (!visited.Add(currentId))
            {
                continue;
            }

            if (allDevices.TryGetValue(currentId, out var dev) && !string.IsNullOrWhiteSpace(dev.PdoName))
            {
                if (!result.Contains(dev.PdoName, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(dev.PdoName);
                }
            }

            if (childrenMap.TryGetValue(currentId, out var children))
            {
                foreach (var child in children)
                {
                    queue.Enqueue(child.InstanceId);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Finds a safe parent USB controller device (such as "USB Input Device" USB\VID_... or USB\VID_...&MI_xx)
    /// that can be disabled to emulate physically unplugging the controller WITHOUT affecting any keyboard,
    /// mouse, audio, storage, or USB hub devices.
    /// </summary>
    private static RawDeviceInfo? FindSafeUsbControllerParent(
        RawDeviceInfo controllerNode,
        Dictionary<string, RawDeviceInfo> allDevices,
        Dictionary<string, List<RawDeviceInfo>> childrenMap)
    {
        // Already a USB device node (e.g., Xbox 360 / Xbox Gaming Device).
        if (controllerNode.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string? parentId = controllerNode.ParentId;
        if (string.IsNullOrWhiteSpace(parentId) || !allDevices.TryGetValue(parentId, out var parent))
        {
            return null;
        }

        // Only consider direct USB device nodes (never hubs, root hubs, or host controllers).
        if (!parent.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string parentDesc = parent.DeviceDesc ?? string.Empty;
        if (parentDesc.Contains("Hub", StringComparison.OrdinalIgnoreCase) ||
            parentDesc.Contains("Host Controller", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Verify that NO descendant of this USB parent is a keyboard, mouse, audio, disk, network, or camera device.
        if (!IsUsbSubtreeSafeForControllerDisable(parent.InstanceId, allDevices, childrenMap))
        {
            return null;
        }

        return parent;
    }

    private static bool IsUsbSubtreeSafeForControllerDisable(
        string usbInstanceId,
        Dictionary<string, RawDeviceInfo> allDevices,
        Dictionary<string, List<RawDeviceInfo>> childrenMap)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();
        queue.Enqueue(usbInstanceId);

        while (queue.Count > 0)
        {
            string id = queue.Dequeue();
            if (!visited.Add(id))
            {
                continue;
            }

            if (allDevices.TryGetValue(id, out var node))
            {
                if (!string.IsNullOrWhiteSpace(node.DeviceClass) && UnsafeSiblingClasses.Contains(node.DeviceClass))
                {
                    return false;
                }

                foreach (string hwid in node.HardwareIds.Concat(node.CompatibleIds))
                {
                    foreach (string unsafeToken in UnsafeHidUsageTokens)
                    {
                        if (hwid.Contains(unsafeToken, StringComparison.OrdinalIgnoreCase))
                        {
                            return false;
                        }
                    }
                }
            }

            if (childrenMap.TryGetValue(id, out var children))
            {
                foreach (var child in children)
                {
                    queue.Enqueue(child.InstanceId);
                }
            }
        }

        return true;
    }

    private static bool IsGameControllerNode(RawDeviceInfo dev)
    {
        if (!string.IsNullOrWhiteSpace(dev.DeviceClass) && ExcludedClasses.Contains(dev.DeviceClass))
        {
            return false;
        }

        string desc = dev.DeviceDesc ?? string.Empty;
        string friendly = dev.FriendlyName ?? string.Empty;

        // Never treat wireless radio adapter dongles/receivers as gamepads themselves.
        if (desc.Contains("Wireless Adapter", StringComparison.OrdinalIgnoreCase) ||
            desc.Contains("Wireless Receiver", StringComparison.OrdinalIgnoreCase) ||
            friendly.Contains("Wireless Adapter", StringComparison.OrdinalIgnoreCase) ||
            friendly.Contains("Wireless Receiver", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // 1. Standardized HID Usage Page / Usage hardware & compatible IDs.
        foreach (string id in dev.HardwareIds.Concat(dev.CompatibleIds))
        {
            foreach (string token in HidControllerUsageTokens)
            {
                if (id.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        // 2. Dedicated game controller classes.
        if (!string.IsNullOrWhiteSpace(dev.DeviceClass) && DedicatedControllerClasses.Contains(dev.DeviceClass))
        {
            return true;
        }

        // 3. Dedicated game controller kernel drivers/services.
        if (!string.IsNullOrWhiteSpace(dev.Service) && DedicatedControllerServices.Contains(dev.Service))
        {
            return true;
        }

        // 4. Explicit Windows HID game controller descriptions.
        if (string.Equals(dev.DeviceClass, "HIDClass", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(desc, "HID-compliant game controller", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(desc, "Bluetooth XINPUT compatible input device", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDedicatedXboxOrControllerParent(RawDeviceInfo dev)
    {
        if (!string.IsNullOrWhiteSpace(dev.Service) && DedicatedControllerServices.Contains(dev.Service))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(dev.DeviceClass) && DedicatedControllerClasses.Contains(dev.DeviceClass))
        {
            return true;
        }

        return false;
    }

    private static bool IsChildOfDedicatedController(
        RawDeviceInfo dev,
        HashSet<string> dedicatedParentIds,
        Dictionary<string, RawDeviceInfo> allDevices)
    {
        string? currentParentId = dev.ParentId;
        int depth = 0;

        while (!string.IsNullOrWhiteSpace(currentParentId) && depth < 3)
        {
            if (dedicatedParentIds.Contains(currentParentId))
            {
                return true;
            }

            if (!allDevices.TryGetValue(currentParentId, out var parent))
            {
                break;
            }

            currentParentId = parent.ParentId;
            depth++;
        }

        return false;
    }

    private static string ResolveFriendlyName(RawDeviceInfo dev, Dictionary<string, RawDeviceInfo> allDevices)
    {
        if (IsUsefulName(dev.FriendlyName))
        {
            return dev.FriendlyName!.Trim();
        }

        if (IsUsefulName(dev.BusReportedDesc))
        {
            return dev.BusReportedDesc!.Trim();
        }

        string? parentId = dev.ParentId;
        for (int depth = 0; depth < 3 && !string.IsNullOrWhiteSpace(parentId); depth++)
        {
            if (!allDevices.TryGetValue(parentId, out var parent))
            {
                break;
            }

            if (IsUsefulName(parent.FriendlyName))
            {
                return parent.FriendlyName!.Trim();
            }

            if (IsUsefulName(parent.BusReportedDesc))
            {
                return parent.BusReportedDesc!.Trim();
            }

            parentId = parent.ParentId;
        }

        string? vidPid = ExtractVidPid(dev, allDevices);
        if (!string.IsNullOrWhiteSpace(vidPid))
        {
            string? oemName = TryGetJoystickOemName(vidPid);
            if (IsUsefulName(oemName))
            {
                return oemName!.Trim();
            }

            if (KnownVidPidNames.TryGetValue(vidPid, out string? knownName))
            {
                return knownName;
            }
        }

        string desc = !string.IsNullOrWhiteSpace(dev.DeviceDesc) ? dev.DeviceDesc.Trim() : "Game Controller";
        if (GenericDescriptions.Contains(desc))
        {
            if (!string.IsNullOrWhiteSpace(dev.Manufacturer) &&
                !dev.Manufacturer.StartsWith("(", StringComparison.Ordinal) &&
                !dev.Manufacturer.Equals("Microsoft", StringComparison.OrdinalIgnoreCase))
            {
                return $"{dev.Manufacturer.Trim()} Game Controller";
            }

            if (!string.IsNullOrWhiteSpace(vidPid))
            {
                return $"Game Controller ({vidPid})";
            }
        }

        return desc;
    }

    private static bool IsUsefulName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        string trimmed = name.Trim();
        if (trimmed.Length < 2 || GenericDescriptions.Contains(trimmed))
        {
            return false;
        }

        if (trimmed.Contains("Root Hub", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Host Controller", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Generic USB Hub", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("Bluetooth LE Service", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("Bluetooth LE Generic", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Xbox Gaming Device", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static string? ExtractVidPid(RawDeviceInfo dev, Dictionary<string, RawDeviceInfo> allDevices)
    {
        string? found = MatchVidPid(dev.InstanceId);
        if (found is not null)
        {
            return found;
        }

        foreach (string hwid in dev.HardwareIds)
        {
            found = MatchVidPid(hwid);
            if (found is not null)
            {
                return found;
            }
        }

        if (!string.IsNullOrWhiteSpace(dev.ParentId) && allDevices.TryGetValue(dev.ParentId, out var parent))
        {
            return MatchVidPid(parent.InstanceId);
        }

        return null;
    }

    private static string? MatchVidPid(string text)
    {
        var match = VidPidRegex.Match(text);
        if (!match.Success)
        {
            return null;
        }

        return $"VID_{match.Groups["vid"].Value.ToUpperInvariant()}&PID_{match.Groups["pid"].Value.ToUpperInvariant()}";
    }

    private static string DetermineConnectionType(RawDeviceInfo dev, Dictionary<string, RawDeviceInfo> allDevices)
    {
        string id = dev.InstanceId;
        string? parentId = dev.ParentId;

        if (id.Contains("BTH", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("{00001812-", StringComparison.OrdinalIgnoreCase) ||
            (parentId?.Contains("BTH", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            return "Bluetooth";
        }

        if (id.StartsWith("ROOT\\", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("VIGEM", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("VJOY", StringComparison.OrdinalIgnoreCase) ||
            (parentId?.Contains("VIGEM", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            return "Virtual";
        }

        if (id.StartsWith("XGIP", StringComparison.OrdinalIgnoreCase) ||
            (parentId?.Contains("XBOXGIP", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            return "Xbox Wireless";
        }

        if (id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) ||
            (parentId?.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            return "USB";
        }

        if (!string.IsNullOrWhiteSpace(parentId) && allDevices.TryGetValue(parentId, out var parent))
        {
            if (parent.InstanceId.Contains("BTH", StringComparison.OrdinalIgnoreCase))
            {
                return "Bluetooth";
            }

            if (parent.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
            {
                return "USB";
            }
        }

        return "HID";
    }

    private static string? TryGetJoystickOemName(string vidPid)
    {
        string subKey = $@"System\CurrentControlSet\Control\MediaProperties\PrivateProperties\Joystick\OEM\{vidPid}";
        return ReadRegistryString(HKEY_CURRENT_USER, subKey, "OEMName")
            ?? ReadRegistryString(HKEY_LOCAL_MACHINE, subKey, "OEMName");
    }

    private static string? ReadRegistryString(nint hKey, string subKey, string valueName)
    {
        uint size = 0;
        int status = RegGetValueW(hKey, subKey, valueName, RRF_RT_REG_SZ, out _, IntPtr.Zero, ref size);
        if (status != 0 || size < 2)
        {
            return null;
        }

        nint buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            status = RegGetValueW(hKey, subKey, valueName, RRF_RT_REG_SZ, out _, buffer, ref size);
            if (status != 0)
            {
                return null;
            }

            return Marshal.PtrToStringUni(buffer)?.TrimEnd('\0');
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void ClearInstallRestartFlags(nint devInfoSet, ref SP_DEVINFO_DATA devInfoData)
    {
        var devParams = new SP_DEVINSTALL_PARAMS { cbSize = (uint)Marshal.SizeOf<SP_DEVINSTALL_PARAMS>() };
        if (SetupDiGetDeviceInstallParamsW(devInfoSet, ref devInfoData, ref devParams))
        {
            devParams.Flags &= ~(DI_NEEDRESTART | DI_NEEDREBOOT);
            SetupDiSetDeviceInstallParamsW(devInfoSet, ref devInfoData, ref devParams);
        }
    }

    private static bool CheckAndClearInstallRestartFlags(nint devInfoSet, ref SP_DEVINFO_DATA devInfoData)
    {
        var devParams = new SP_DEVINSTALL_PARAMS { cbSize = (uint)Marshal.SizeOf<SP_DEVINSTALL_PARAMS>() };
        if (!SetupDiGetDeviceInstallParamsW(devInfoSet, ref devInfoData, ref devParams))
        {
            return false;
        }

        bool flagged = (devParams.Flags & (DI_NEEDRESTART | DI_NEEDREBOOT)) != 0;
        if (flagged)
        {
            devParams.Flags &= ~(DI_NEEDRESTART | DI_NEEDREBOOT);
            SetupDiSetDeviceInstallParamsW(devInfoSet, ref devInfoData, ref devParams);
        }

        return flagged;
    }

    private static string? GetDeviceInstanceId(nint devInfoSet, ref SP_DEVINFO_DATA devInfoData)
    {
        SetupDiGetDeviceInstanceIdW(devInfoSet, ref devInfoData, null, 0, out uint requiredChars);
        if (requiredChars == 0)
        {
            return null;
        }

        var buffer = new char[requiredChars];
        if (!SetupDiGetDeviceInstanceIdW(devInfoSet, ref devInfoData, buffer, requiredChars, out _))
        {
            return null;
        }

        return new string(buffer).TrimEnd('\0');
    }

    private static uint GetConfigFlags(nint devInfoSet, ref SP_DEVINFO_DATA devInfoData)
    {
        byte[] buffer = new byte[4];
        if (SetupDiGetDeviceRegistryPropertyW(devInfoSet, ref devInfoData, SPDRP_CONFIGFLAGS, out _, buffer, (uint)buffer.Length, out _))
        {
            return BitConverter.ToUInt32(buffer, 0);
        }

        return 0;
    }

    private static void SetConfigFlagDisabled(nint devInfoSet, ref SP_DEVINFO_DATA devInfoData, bool disabled)
    {
        uint flags = GetConfigFlags(devInfoSet, ref devInfoData);
        flags = disabled ? (flags | CONFIGFLAG_DISABLED) : (flags & ~CONFIGFLAG_DISABLED);
        byte[] bytes = BitConverter.GetBytes(flags);
        SetupDiSetDeviceRegistryPropertyW(devInfoSet, ref devInfoData, SPDRP_CONFIGFLAGS, bytes, (uint)bytes.Length);
    }

    private static string? GetRegistryStringProperty(nint devInfoSet, ref SP_DEVINFO_DATA devInfoData, uint property)
    {
        SetupDiGetDeviceRegistryPropertyW(devInfoSet, ref devInfoData, property, out _, null, 0, out uint requiredSize);
        if (requiredSize < 2)
        {
            return null;
        }

        byte[] buffer = new byte[requiredSize];
        if (!SetupDiGetDeviceRegistryPropertyW(devInfoSet, ref devInfoData, property, out _, buffer, requiredSize, out _))
        {
            return null;
        }

        return Encoding.Unicode.GetString(buffer).TrimEnd('\0');
    }

    private static string? GetStringProperty(nint devInfoSet, ref SP_DEVINFO_DATA devInfoData, DEVPROPKEY key)
    {
        SetupDiGetDevicePropertyW(devInfoSet, ref devInfoData, ref key, out uint propType, null, 0, out uint requiredSize, 0);
        if (requiredSize == 0 || Marshal.GetLastWin32Error() != ERROR_INSUFFICIENT_BUFFER)
        {
            return null;
        }

        byte[] buffer = new byte[requiredSize];
        if (!SetupDiGetDevicePropertyW(devInfoSet, ref devInfoData, ref key, out propType, buffer, requiredSize, out _, 0))
        {
            return null;
        }

        if (propType != DEVPROP_TYPE_STRING)
        {
            return null;
        }

        return Encoding.Unicode.GetString(buffer).TrimEnd('\0');
    }

    private static string[] GetMultiStringProperty(nint devInfoSet, ref SP_DEVINFO_DATA devInfoData, DEVPROPKEY key)
    {
        SetupDiGetDevicePropertyW(devInfoSet, ref devInfoData, ref key, out uint propType, null, 0, out uint requiredSize, 0);
        if (requiredSize == 0 || Marshal.GetLastWin32Error() != ERROR_INSUFFICIENT_BUFFER)
        {
            return [];
        }

        byte[] buffer = new byte[requiredSize];
        if (!SetupDiGetDevicePropertyW(devInfoSet, ref devInfoData, ref key, out propType, buffer, requiredSize, out _, 0))
        {
            return [];
        }

        if (propType != DEVPROP_TYPE_STRING_LIST && propType != DEVPROP_TYPE_STRING)
        {
            return [];
        }

        string raw = Encoding.Unicode.GetString(buffer);
        return raw.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static bool? GetBooleanProperty(nint devInfoSet, ref SP_DEVINFO_DATA devInfoData, DEVPROPKEY key)
    {
        byte[] buffer = new byte[1];
        if (!SetupDiGetDevicePropertyW(devInfoSet, ref devInfoData, ref key, out uint propType, buffer, 1, out _, 0))
        {
            return null;
        }

        if (propType != DEVPROP_TYPE_BOOLEAN)
        {
            return null;
        }

        return buffer[0] != 0;
    }

    private static string? GetFileTimeDateProperty(nint devInfoSet, ref SP_DEVINFO_DATA devInfoData, DEVPROPKEY key)
    {
        byte[] buffer = new byte[8];
        if (!SetupDiGetDevicePropertyW(devInfoSet, ref devInfoData, ref key, out uint propType, buffer, 8, out _, 0))
        {
            return null;
        }

        if (propType != DEVPROP_TYPE_FILETIME)
        {
            return null;
        }

        long fileTime = BitConverter.ToInt64(buffer, 0);
        if (fileTime <= 0)
        {
            return null;
        }

        try
        {
            return DateTime.FromFileTimeUtc(fileTime).ToString("yyyy-MM-dd");
        }
        catch
        {
            return null;
        }
    }

    private sealed record RawDeviceInfo(
        string InstanceId,
        string? DeviceClass,
        string? Service,
        string? DeviceDesc,
        string? FriendlyName,
        string? BusReportedDesc,
        string? Manufacturer,
        string? ParentId,
        string[] HardwareIds,
        string[] CompatibleIds,
        bool IsPresent,
        uint ConfigFlags,
        uint Status,
        uint ProblemCode,
        string? PdoName,
        string? DriverVersion = null,
        string? DriverDate = null,
        string? DriverProvider = null,
        string? DriverInfPath = null,
        string? LocationInfo = null,
        string? EnumeratorName = null);

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public nint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_CLASSINSTALL_HEADER
    {
        public uint cbSize;
        public uint InstallFunction;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_PROPCHANGE_PARAMS
    {
        public SP_CLASSINSTALL_HEADER ClassInstallHeader;
        public uint StateChange;
        public uint Scope;
        public uint HwProfile;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SP_DEVINSTALL_PARAMS
    {
        public uint cbSize;
        public uint Flags;
        public uint FlagsEx;
        public nint hwndParent;
        public nint InstallMsgHandler;
        public nint InstallMsgHandlerContext;
        public nint FileQueue;
        public nuint ClassInstallReserved;
        public uint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DriverPath;
    }

    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsUserAnAdmin();

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegGetValueW(
        nint hKey,
        string lpSubKey,
        string lpValue,
        uint dwFlags,
        out uint pdwType,
        nint pvData,
        ref uint pcbData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SetupDiGetClassDevsW(
        nint classGuid,
        string? enumerator,
        nint hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern nint SetupDiCreateDeviceInfoList(nint classGuid, nint hwndParent);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiOpenDeviceInfoW(
        nint deviceInfoSet,
        string deviceInstanceId,
        nint hwndParent,
        uint openFlags,
        ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(
        nint deviceInfoSet,
        uint memberIndex,
        ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInstanceIdW(
        nint deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        [Out] char[]? deviceInstanceId,
        uint deviceInstanceIdSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDevicePropertyW(
        nint deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        ref DEVPROPKEY propertyKey,
        out uint propertyType,
        [Out] byte[]? propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize,
        uint flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(
        nint deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        uint property,
        out uint propertyRegDataType,
        [Out] byte[]? propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiSetDeviceRegistryPropertyW(
        nint deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        uint property,
        byte[] propertyBuffer,
        uint propertyBufferSize);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiSetClassInstallParamsW(
        nint deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        ref SP_PROPCHANGE_PARAMS classInstallParams,
        uint classInstallParamsSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiCallClassInstaller(
        uint installFunction,
        nint deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiChangeState(
        nint deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInstallParamsW(
        nint deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        ref SP_DEVINSTALL_PARAMS deviceInstallParams);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiSetDeviceInstallParamsW(
        nint deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        ref SP_DEVINSTALL_PARAMS deviceInstallParams);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(nint deviceInfoSet);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Disable_DevNode(uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Enable_DevNode(uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Query_And_Remove_SubTreeW(
        uint dnAncestor,
        out uint pVetoType,
        [Out] char[] pszVetoName,
        uint ulNameLength,
        uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Reenumerate_DevNode(uint dnDevInst, uint ulFlags);

    // Live PnP device notification watcher (no hidden HWND needed).
    internal sealed class PnPDeviceWatcher : IDisposable
    {
        private const uint CM_NOTIFY_FILTER_FLAG_ALL_INTERFACE_CLASSES = 0x00000001;
        private const uint CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE = 0;

        private readonly CmNotifyCallback _callback;
        private nint _notifyHandle;
        private bool _disposed;

        public event Action? DevicesChanged;

        public PnPDeviceWatcher()
        {
            _callback = OnNotify;
            var filter = new CM_NOTIFY_FILTER
            {
                cbSize = (uint)Marshal.SizeOf<CM_NOTIFY_FILTER>(),
                Flags = CM_NOTIFY_FILTER_FLAG_ALL_INTERFACE_CLASSES,
                FilterType = CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE,
                Reserved = 0,
                ClassGuid = Guid.Empty
            };

            uint result = CM_Register_Notification(ref filter, IntPtr.Zero, _callback, out _notifyHandle);
            if (result != CR_SUCCESS)
            {
                _notifyHandle = IntPtr.Zero;
            }
        }

        private uint OnNotify(nint hNotify, nint context, uint action, nint eventData, uint eventDataSize)
        {
            if (action is 0 or 1)
            {
                DevicesChanged?.Invoke();
            }

            return 0;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_notifyHandle != IntPtr.Zero)
            {
                CM_Unregister_Notification(_notifyHandle);
                _notifyHandle = IntPtr.Zero;
            }
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint CmNotifyCallback(nint hNotify, nint context, uint action, nint eventData, uint eventDataSize);

        [InlineArray(384)]
        private struct UnionPadding384
        {
            private byte _element0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CM_NOTIFY_FILTER
        {
            public uint cbSize;
            public uint Flags;
            public uint FilterType;
            public uint Reserved;
            public Guid ClassGuid;
            private UnionPadding384 _unionPadding;
        }

        [DllImport("cfgmgr32.dll")]
        private static extern uint CM_Register_Notification(
            ref CM_NOTIFY_FILTER pFilter,
            nint pContext,
            CmNotifyCallback pCallback,
            out nint pNotifyContext);

        [DllImport("cfgmgr32.dll")]
        private static extern uint CM_Unregister_Notification(nint hNotifyContext);
    }
}
