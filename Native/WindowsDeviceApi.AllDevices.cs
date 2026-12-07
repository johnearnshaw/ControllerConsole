using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace ControllerConsole.Native;

internal static partial class WindowsDeviceApi
{
    private const uint RIM_TYPEMOUSE = 0;
    private const uint RIM_TYPEKEYBOARD = 1;
    private const uint RIM_TYPEHID = 2;
    private const uint RIDI_DEVICENAME = 0x20000007;
    private const uint RIDI_DEVICEINFO = 0x2000000B;

    // Known Light Gun VID/PID signatures (supports multiplayer P1-P4 distinction!).
    private static readonly Dictionary<string, (string Brand, int? DefaultPlayer)> KnownLightGunVidPids = new(StringComparer.OrdinalIgnoreCase)
    {
        // Sinden Lightgun (Black, Blue, Red, Recoil variants)
        ["VID_16C0&PID_0F01"] = ("Sinden Lightgun (Black)", 1),
        ["VID_16C0&PID_0F02"] = ("Sinden Lightgun (Blue)", 1),
        ["VID_16C0&PID_0F38"] = ("Sinden Lightgun (Red)", 2),
        ["VID_16C0&PID_0F39"] = ("Sinden Lightgun (P2)", 2),
        ["VID_16D0&PID_0F38"] = ("Sinden Lightgun (Blue)", 1),
        ["VID_16D0&PID_0F39"] = ("Sinden Lightgun (Red)", 2),
        ["VID_16D0&PID_1094"] = ("Sinden Lightgun (Black)", 1),
        ["VID_16D0&PID_1095"] = ("Sinden Lightgun (Blue)", 1),
        ["VID_16D0&PID_1096"] = ("Sinden Lightgun (Red)", 2),
        ["VID_16D0&PID_1097"] = ("Sinden Lightgun (Player 3)", 3),
        ["VID_16D0&PID_1098"] = ("Sinden Lightgun (Player 4)", 4),
        // Ultimarc AimTrak (PID 1601..1604 map directly to Gun ID 1..4)
        ["VID_D209&PID_1601"] = ("Ultimarc AimTrak Light Gun", 1),
        ["VID_D209&PID_1602"] = ("Ultimarc AimTrak Light Gun", 2),
        ["VID_D209&PID_1603"] = ("Ultimarc AimTrak Light Gun", 3),
        ["VID_D209&PID_1604"] = ("Ultimarc AimTrak Light Gun", 4),
        // GUN4IR (Pro Micro / Arduino Leonardo custom PIDs 8042-8047)
        ["VID_2341&PID_8042"] = ("GUN4IR Light Gun", 1),
        ["VID_2341&PID_8043"] = ("GUN4IR Light Gun", 2),
        ["VID_2341&PID_8044"] = ("GUN4IR Light Gun", 3),
        ["VID_2341&PID_8045"] = ("GUN4IR Light Gun", 4),
        ["VID_2341&PID_8046"] = ("GUN4IR Light Gun", 1),
        ["VID_2341&PID_8047"] = ("GUN4IR Light Gun", 2),
        // OpenFIRE (RP2040 open-source IR light gun)
        ["VID_F143&PID_1998"] = ("OpenFIRE Light Gun", 1),
        ["VID_F143&PID_1999"] = ("OpenFIRE Light Gun", 2),
        ["VID_F143&PID_199A"] = ("OpenFIRE Light Gun", 3),
        ["VID_F143&PID_199B"] = ("OpenFIRE Light Gun", 4),
        // Mayflash DolphinBar / Wiimote IR
        ["VID_057E&PID_0306"] = ("Nintendo Wiimote IR Light Gun", null),
        ["VID_057E&PID_0330"] = ("Nintendo Wiimote Plus IR Light Gun", null),
        ["VID_0079&PID_1802"] = ("Mayflash DolphinBar", null),
        // RetroShooter / RS3 Reaper / EMS TopGun
        ["VID_0483&PID_5750"] = ("RetroShooter / IR Light Gun", null),
        ["VID_0B9A&PID_0163"] = ("EMS TopGun Light Gun", null),
        ["VID_061C&PID_A800"] = ("Act Labs USB Light Gun", null),
    };

    private static readonly string[] LightGunNameKeywords =
    [
        "Sinden", "GUN4IR", "AimTrak", "OpenFIRE", "Blamcon",
        "RetroShooter", "RS3 Reaper", "Lightgun", "Light Gun", "Light-Gun",
        "DolphinBar", "GunCon", "TopGun", "X-Gunner", "Samco", "LICH"
    ];

    // Known VR Headset, VR Motion Controller, Base Station, and Tracker VID/PID signatures.
    private static readonly Dictionary<string, (string Label, string Role)> KnownVrVidPids = new(StringComparer.OrdinalIgnoreCase)
    {
        // Meta / Oculus
        ["VID_2833&PID_0186"] = ("Meta Quest Headset (Link)", "Headset"),
        ["VID_2833&PID_0183"] = ("Meta Quest Headset", "Headset"),
        ["VID_2833&PID_0137"] = ("Meta Quest Headset", "Headset"),
        ["VID_2833&PID_0031"] = ("Oculus Rift CV1", "Headset"),
        ["VID_2833&PID_0051"] = ("Oculus Rift S", "Headset"),
        ["VID_2833&PID_0021"] = ("Oculus Rift DK2", "Headset"),
        ["VID_2833&PID_0211"] = ("Oculus Rift Tracking Sensor", "Tracker / Base Station"),
        ["VID_2833&PID_0330"] = ("Meta Quest Link Interface", "Headset"),
        // Valve Index & SteamVR Lighthouse
        ["VID_28DE&PID_2000"] = ("Valve Index / SteamVR Headset", "Headset"),
        ["VID_28DE&PID_2300"] = ("Valve Index HMD Sensors", "Headset"),
        ["VID_28DE&PID_2101"] = ("SteamVR Watchman Receiver", "Tracker / Base Station"),
        ["VID_28DE&PID_2102"] = ("Valve Index Controller (Knuckles)", "Motion Controller"),
        ["VID_28DE&PID_2400"] = ("SteamVR Base Station 2.0", "Tracker / Base Station"),
        ["VID_28DE&PID_2022"] = ("Tundra VR Tracker", "Tracker / Base Station"),
        ["VID_28DE&PID_2023"] = ("Tundra VR Super Dongle", "Tracker / Base Station"),
        // HTC Vive
        ["VID_0BB4&PID_2C87"] = ("HTC Vive Headset", "Headset"),
        ["VID_0BB4&PID_0306"] = ("HTC Vive Pro Headset", "Headset"),
        ["VID_0BB4&PID_0309"] = ("HTC Vive Pro Eye Headset", "Headset"),
        ["VID_0BB4&PID_030E"] = ("HTC Vive Cosmos Headset", "Headset"),
        ["VID_0BB4&PID_0313"] = ("HTC Vive Cosmos Controller", "Motion Controller"),
        ["VID_0BB4&PID_0321"] = ("HTC Vive Pro 2 Headset", "Headset"),
        ["VID_0BB4&PID_0322"] = ("HTC Vive XR / Focus Headset", "Headset"),
        ["VID_0BB4&PID_0344"] = ("HTC Vive Ultimate Tracker", "Tracker / Base Station"),
        ["VID_0BB4&PID_2134"] = ("HTC Vive Link Box", "VR Link / Runtime"),
        // Sony PlayStation VR / VR2
        ["VID_054C&PID_0CDE"] = ("PlayStation VR2 Headset", "Headset"),
        ["VID_054C&PID_0E45"] = ("PlayStation VR2 Sense Controller (Left)", "Motion Controller"),
        ["VID_054C&PID_0E46"] = ("PlayStation VR2 Sense Controller (Right)", "Motion Controller"),
        ["VID_054C&PID_0E47"] = ("PlayStation VR2 PC Adapter", "VR Link / Runtime"),
        ["VID_054C&PID_09AF"] = ("PlayStation VR Headset", "Headset"),
        // Bigscreen Beyond
        ["VID_35BD&PID_0101"] = ("Bigscreen Beyond Headset", "Headset"),
        ["VID_35BD&PID_0202"] = ("Bigscreen Beyond Audio Strap", "Headset"),
        // Windows Mixed Reality (HP Reverb, Samsung Odyssey, Motion Controllers)
        ["VID_03F0&PID_0580"] = ("HP Reverb G2 VR Headset", "Headset"),
        ["VID_03F0&PID_0C6A"] = ("HP Reverb VR Headset", "Headset"),
        ["VID_04E8&PID_7310"] = ("Samsung HMD Odyssey", "Headset"),
        ["VID_04E8&PID_7312"] = ("Samsung HMD Odyssey+", "Headset"),
        ["VID_045E&PID_065B"] = ("Windows Mixed Reality Controller", "Motion Controller"),
        ["VID_045E&PID_065D"] = ("Windows Mixed Reality Controller", "Motion Controller"),
        ["VID_045E&PID_0659"] = ("HoloLens / WMR Spatial Sensor", "Headset"),
    };

    private static readonly HashSet<string> DedicatedVrVendorIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "2833", // Meta / Oculus
        "35BD", // Bigscreen Beyond
        "2D40", // Pico XR
        "34A4", // Pimax
        "2F07", // Varjo
    };

    private static readonly string[] VrNameKeywords =
    [
        "Meta Quest", "Oculus Quest", "Oculus Rift", "Rift S", "Oculus Touch", "Quest Pro", "Quest 2", "Quest 3",
        "Valve Index", "Index Controller", "Knuckles", "SteamVR", "Watchman Dongle", "Lighthouse",
        "HTC Vive", "VIVE Pro", "VIVE Cosmos", "VIVE Focus", "VIVE XR", "VIVE Tracker", "VIVE Wand",
        "PlayStation VR", "PS VR2", "PSVR2", "Sense Controller",
        "Bigscreen Beyond", "HP Reverb", "Mixed Reality", "HMD Odyssey",
        "Pimax", "Varjo", "Pico 4", "Pico Neo", "SlimeVR", "Tundra Tracker", "bHaptics", "KAT VR", "MeganeX"
    ];

    private static readonly HashSet<string> CriticalSystemClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Processor", "Computer", "DiskDrive", "Volume", "HDC",
        "SCSIAdapter", "Display", "Firmware", "SecurityDevices", "Memory"
    };

    private static readonly HashSet<string> GenericInputDescriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "HID Keyboard Device",
        "HID-compliant mouse",
        "HID-compliant consumer control device",
        "HID-compliant system controller",
        "HID-compliant vendor-defined device",
        "HID-compliant device",
        "HID-compliant game controller",
        "HID-compliant touch screen",
        "HID-compliant touch pad",
        "HID-compliant pen",
        "USB Input Device",
        "USB Composite Device",
        "Standard PS/2 Keyboard",
        "PS/2 Compatible Mouse",
        "Bluetooth HID Device"
    };

    private static readonly Dictionary<string, string> KnownInputVendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["046D"] = "Logitech",
        ["1532"] = "Razer",
        ["1B1C"] = "Corsair",
        ["1038"] = "SteelSeries",
        ["0951"] = "HyperX",
        ["045E"] = "Microsoft",
        ["054C"] = "Sony",
        ["057E"] = "Nintendo",
        ["0B05"] = "ASUS ROG",
        ["3434"] = "Keychron",
        ["05AC"] = "Apple",
        ["258A"] = "Glorious / SINO",
        ["28DE"] = "Valve",
        ["2DC8"] = "8BitDo",
        ["0FD9"] = "Elgato",
        ["056A"] = "Wacom",
        ["256C"] = "Huion",
        ["28BD"] = "XP-Pen",
        ["D209"] = "Ultimarc",
        ["16D0"] = "Sinden",
        ["16C0"] = "Sinden / V-USB",
        ["F143"] = "OpenFIRE",
        ["044F"] = "Thrustmaster",
        ["0EB7"] = "Fanatec",
        ["346E"] = "MOZA Racing",
        ["231D"] = "VKB-Sim",
        ["3344"] = "VIRPIL",
        ["0F0D"] = "HORI",
        ["0079"] = "Mayflash / DragonRise",
        ["10DE"] = "NVIDIA",
        ["1002"] = "AMD",
        ["8086"] = "Intel",
        ["04F3"] = "ELAN",
        ["06CB"] = "Synaptics",
        ["1235"] = "Focusrite",
        ["0D8C"] = "C-Media",
        ["2516"] = "Cooler Master",
        ["320F"] = "Wooting",
        ["31E3"] = "Wooting",
        ["04D9"] = "Ducky / Holtek",
        ["2833"] = "Meta / Oculus",
        ["0BB4"] = "HTC Vive",
        ["35BD"] = "Bigscreen",
        ["2D40"] = "Pico XR",
        ["34A4"] = "Pimax",
        ["2F07"] = "Varjo",
        ["047D"] = "Kensington",
        ["16D0"] = "Sinden / Simagic",
        ["0483"] = "STMicro / Simagic / IoT",
        ["10C4"] = "Silicon Labs (IoT / Zigbee)",
        ["1A86"] = "WCH (CH340 / IoT)",
        ["0403"] = "FTDI (Serial / IoT)",
        ["303A"] = "Espressif (ESP32 IoT)",
        ["2E8A"] = "Raspberry Pi (RP2040 / Pico)",
        ["2341"] = "Arduino",
        ["1915"] = "Nordic Semiconductor (BLE / IoT)",
        ["1CF1"] = "dresden elektronik (ConBee Zigbee)",
        ["0658"] = "Sigma Designs (Z-Wave)",
        ["2EC2"] = "Loupedeck",
        ["C251"] = "TourBox",
        ["28BD"] = "XP-Pen / Xencelabs",
        ["0502"] = "Acer",
        ["091E"] = "Garmin"
    };

    public static DeviceSnapshot EnumerateDeviceSnapshot()
    {
        var allDevices = SnapshotAllPnPDevices();
        var childrenMap = BuildChildrenMap(allDevices);

        var gameControllers = EnumerateControllersFromSnapshot(allDevices, childrenMap);
        var inputDevices = EnumerateInputDevicesFromSnapshot(allDevices, childrenMap, gameControllers);
        var unknownDevices = EnumerateUnknownDevicesFromSnapshot(allDevices, childrenMap);
        var allSystemDevices = EnumerateAllDevicesFromSnapshot(allDevices, childrenMap, gameControllers, inputDevices);
        var rawEndpoints = EnumerateRawInputEndpoints();
        var vrRuntime = ProbeVrRuntimeInfo();

        return new DeviceSnapshot(gameControllers, inputDevices, allSystemDevices, rawEndpoints, vrRuntime, unknownDevices);
    }

    private static IReadOnlyList<ControllerDevice> EnumerateInputDevicesFromSnapshot(
        Dictionary<string, RawDeviceInfo> allDevices,
        Dictionary<string, List<RawDeviceInfo>> childrenMap,
        IReadOnlyList<ControllerDevice> gameControllers)
    {
        var result = new List<ControllerDevice>();
        var emittedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var claimedPhysicalUsbParents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Detect Multiplayer Light Guns first so composite Mouse+Keyboard+Gamepad light guns
        //    are promoted into clear, dedicated Light Gun entries (P1, P2, P3, P4...).
        var detectedLightGuns = DetectMultiplayerLightGuns(allDevices, childrenMap, emittedIds, claimedPhysicalUsbParents);
        result.AddRange(detectedLightGuns);

        // 1b. Detect VR Headsets, VR Motion Controllers, Base Stations, and Trackers cleanly
        //     (grouping composite USB interfaces per physical HMD while keeping separate L/R controllers distinct).
        var detectedVrDevices = DetectVrDevices(allDevices, childrenMap, emittedIds, claimedPhysicalUsbParents);
        result.AddRange(detectedVrDevices);

        // 2. Include all Game Controllers (skipping any already emitted as a dedicated Light Gun or VR device).
        foreach (var gc in gameControllers)
        {
            if (emittedIds.Add(gc.Id))
            {
                result.Add(gc);
            }
        }

        // 3. Collect Keyboards, Mice, Trackballs, Touchpads, Drawing Tablets, Pens, Stream Decks & VR/Macro HIDs.
        foreach (var raw in allDevices.Values)
        {
            if (emittedIds.Contains(raw.InstanceId))
            {
                continue;
            }

            // Skip sub-nodes belonging to an already-claimed physical light gun USB parent
            // (so a Sinden/GUN4IR light gun doesn't also spam phantom mouse/keyboard duplicates).
            if (HasAncestorInSet(raw, claimedPhysicalUsbParents, allDevices))
            {
                continue;
            }

            if (!TryClassifyInputDevice(raw, allDevices, out var category, out var subTypeLabel))
            {
                continue;
            }

            // Skip generic virtual terminal/remote desktop or ACPI power button pseudo-keyboards if disconnected or purely internal
            if (raw.InstanceId.StartsWith("ROOT\\RDP_", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!emittedIds.Add(raw.InstanceId))
            {
                continue;
            }

            string displayName = ResolveGeneralDeviceName(raw, allDevices, category, subTypeLabel);
            string? vidPid = ExtractVidPid(raw, allDevices);
            string connectionType = DetermineGeneralConnectionType(raw, allDevices);
            string driverName = !string.IsNullOrWhiteSpace(raw.Service)
                ? raw.Service
                : (!string.IsNullOrWhiteSpace(raw.DeviceClass) ? raw.DeviceClass : "HID");

            GetEnabledAndRestartState(raw, out bool isEnabled, out bool needsRestart);
            var pdoNames = CollectSubtreePdoNames(raw.InstanceId, allDevices, childrenMap);
            bool isPrimaryInput = IsPrimaryNonGamingInputDevice(category, subTypeLabel, displayName);
            string? warningReason = isPrimaryInput
                ? BuildPrimaryInputWarningReason(category, subTypeLabel)
                : null;

            result.Add(new ControllerDevice(
                Id: raw.InstanceId,
                Name: displayName,
                DeviceDescription: raw.DeviceDesc ?? subTypeLabel,
                ConnectionType: connectionType,
                DriverName: driverName,
                HardwareTag: vidPid,
                IsConnected: raw.IsPresent,
                IsEnabled: isEnabled,
                NeedsRestart: needsRestart,
                ProblemCode: raw.ProblemCode,
                ParentUsbDeviceId: null,
                IsUsbDeviceTarget: raw.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase),
                KernelPdoNames: pdoNames,
                Category: category,
                Style: ControllerStyle.None,
                DeviceClass: raw.DeviceClass,
                Manufacturer: ResolveManufacturer(raw, raw, allDevices),
                DriverVersion: raw.DriverVersion,
                DriverDate: raw.DriverDate,
                DriverProvider: raw.DriverProvider,
                DriverInfPath: raw.DriverInfPath,
                LocationInfo: raw.LocationInfo,
                EnumeratorName: raw.EnumeratorName,
                SubTypeLabel: subTypeLabel,
                IsLightGun: false,
                IsSystemCritical: isPrimaryInput,
                IsDisableable: !raw.IsPresent || (raw.Status & DN_DISABLEABLE) != 0,
                HardwareIds: raw.HardwareIds,
                IsPrimaryDisplay: false,
                IsPrimaryInput: isPrimaryInput,
                DisableWarningReason: warningReason));
        }

        // Disambiguate duplicate names cleanly.
        return DisambiguateAndSortDevices(
            result,
            d => d.Category switch
            {
                DeviceCategory.LightGun => 0,
                DeviceCategory.VrDevice => 1,
                DeviceCategory.GameController => 2,
                DeviceCategory.Mouse => 3,
                DeviceCategory.Keyboard => 4,
                DeviceCategory.TouchPen => 5,
                DeviceCategory.SmartIoT => 6,
                _ => 7
            });
    }

    private static List<ControllerDevice> DetectMultiplayerLightGuns(
        Dictionary<string, RawDeviceInfo> allDevices,
        Dictionary<string, List<RawDeviceInfo>> childrenMap,
        HashSet<string> emittedIds,
        HashSet<string> claimedUsbParents)
    {
        var lightGunGroups = new Dictionary<string, (RawDeviceInfo Target, RawDeviceInfo Representative, string Brand, int? PreferredPlayer)>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in allDevices.Values)
        {
            if (!TryDetectLightGun(raw, raw, allDevices, out string? brand, out int? preferredPlayer))
            {
                continue;
            }

            // Walk up to the top USB device node (non-hub) representing the physical light gun
            // so composite interfaces (Mouse + Keyboard + Gamepad + COM) group into ONE physical light gun,
            // while two separate light guns plugged into different USB ports / PIDs stay DISTINCT (P1, P2, P3, P4)!
            RawDeviceInfo physicalTarget = FindPhysicalUsbDeviceAncestor(raw, allDevices) ?? raw;
            if (!lightGunGroups.TryGetValue(physicalTarget.InstanceId, out var existing))
            {
                lightGunGroups[physicalTarget.InstanceId] = (physicalTarget, raw, brand ?? "Arcade Light Gun", preferredPlayer);
            }
            else if (existing.PreferredPlayer is null && preferredPlayer is not null)
            {
                lightGunGroups[physicalTarget.InstanceId] = (existing.Target, existing.Representative, existing.Brand, preferredPlayer);
            }
        }

        var orderedGroups = lightGunGroups.Values
            .OrderByDescending(g => g.Target.IsPresent)
            .ThenBy(g => g.PreferredPlayer ?? 99)
            .ThenBy(g => g.Target.InstanceId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var built = new List<ControllerDevice>();
        var usedPlayers = new HashSet<int>();
        int nextPlayer = 1;

        foreach (var group in orderedGroups)
        {
            var target = group.Target;
            var rep = group.Representative;

            int playerNum;
            if (group.PreferredPlayer is int pref && pref is >= 1 and <= 8 && usedPlayers.Add(pref))
            {
                playerNum = pref;
            }
            else
            {
                while (!usedPlayers.Add(nextPlayer))
                {
                    nextPlayer++;
                }
                playerNum = nextPlayer;
            }

            emittedIds.Add(target.InstanceId);
            emittedIds.Add(rep.InstanceId);
            if (target.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
            {
                claimedUsbParents.Add(target.InstanceId);
            }

            string? vidPid = ExtractVidPid(target, allDevices) ?? ExtractVidPid(rep, allDevices);
            string connectionType = DetermineGeneralConnectionType(target, allDevices);
            string driverName = !string.IsNullOrWhiteSpace(target.Service)
                ? target.Service
                : (!string.IsNullOrWhiteSpace(rep.Service) ? rep.Service : "HidUsb");

            GetEnabledAndRestartState(target, out bool isEnabled, out bool needsRestart);
            var pdoNames = CollectSubtreePdoNames(target.InstanceId, allDevices, childrenMap);

            string baseName = ResolveFriendlyName(target, allDevices);
            if (string.IsNullOrWhiteSpace(baseName) || GenericDescriptions.Contains(baseName) || GenericInputDescriptions.Contains(baseName))
            {
                baseName = group.Brand;
            }

            if (!baseName.Contains("Light", StringComparison.OrdinalIgnoreCase) &&
                !baseName.Contains("Gun", StringComparison.OrdinalIgnoreCase) &&
                !baseName.Contains("AimTrak", StringComparison.OrdinalIgnoreCase) &&
                !baseName.Contains("Sinden", StringComparison.OrdinalIgnoreCase) &&
                !baseName.Contains("OpenFIRE", StringComparison.OrdinalIgnoreCase) &&
                !baseName.Contains("DolphinBar", StringComparison.OrdinalIgnoreCase))
            {
                baseName = $"{baseName} ({group.Brand})";
            }

            built.Add(new ControllerDevice(
                Id: target.InstanceId,
                Name: baseName,
                DeviceDescription: target.DeviceDesc ?? rep.DeviceDesc ?? "Arcade Light Gun",
                ConnectionType: connectionType,
                DriverName: driverName,
                HardwareTag: vidPid,
                IsConnected: target.IsPresent,
                IsEnabled: isEnabled,
                NeedsRestart: needsRestart,
                ProblemCode: target.ProblemCode,
                ParentUsbDeviceId: null,
                IsUsbDeviceTarget: target.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase),
                KernelPdoNames: pdoNames,
                Category: DeviceCategory.LightGun,
                Style: ControllerStyle.LightGun,
                DeviceClass: target.DeviceClass ?? rep.DeviceClass ?? "HIDClass",
                Manufacturer: ResolveManufacturer(target, rep, allDevices),
                DriverVersion: target.DriverVersion ?? rep.DriverVersion,
                DriverDate: target.DriverDate ?? rep.DriverDate,
                DriverProvider: target.DriverProvider ?? rep.DriverProvider,
                DriverInfPath: target.DriverInfPath ?? rep.DriverInfPath,
                LocationInfo: target.LocationInfo ?? rep.LocationInfo,
                EnumeratorName: target.EnumeratorName ?? rep.EnumeratorName,
                ControllerOrder: target.IsPresent && isEnabled ? playerNum : null,
                SubTypeLabel: $"{group.Brand} • Player {playerNum}",
                IsLightGun: true,
                LightGunPlayerIndex: playerNum,
                IsSystemCritical: false,
                IsDisableable: !target.IsPresent || (target.Status & DN_DISABLEABLE) != 0,
                HardwareIds: target.HardwareIds.Length > 0 ? target.HardwareIds : rep.HardwareIds));
        }

        return built;
    }

    private static List<ControllerDevice> DetectVrDevices(
        Dictionary<string, RawDeviceInfo> allDevices,
        Dictionary<string, List<RawDeviceInfo>> childrenMap,
        HashSet<string> emittedIds,
        HashSet<string> claimedUsbParents)
    {
        var vrGroups = new Dictionary<string, (RawDeviceInfo Target, RawDeviceInfo Representative, string Label, string Role)>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in allDevices.Values)
        {
            if (emittedIds.Contains(raw.InstanceId))
            {
                continue;
            }

            if (!TryDetectVrDevice(raw, allDevices, out string? label, out string? role))
            {
                continue;
            }

            // Group composite USB sub-interfaces under the physical USB headset/dongle node so
            // one Quest/Index/Vive/PSVR2 appears cleanly as 1 headset instead of 5 raw USB interfaces,
            // while separate Bluetooth motion controllers & separate trackers stay distinct.
            RawDeviceInfo physicalTarget = raw.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) ||
                                           raw.InstanceId.StartsWith("HID\\VID_", StringComparison.OrdinalIgnoreCase)
                ? (FindPhysicalUsbDeviceAncestor(raw, allDevices) ?? raw)
                : raw;

            if (!vrGroups.TryGetValue(physicalTarget.InstanceId, out var existing))
            {
                vrGroups[physicalTarget.InstanceId] = (physicalTarget, raw, label ?? "VR Device", role ?? "Headset");
            }
            else if (existing.Role != "Headset" && role == "Headset")
            {
                vrGroups[physicalTarget.InstanceId] = (existing.Target, raw, label ?? existing.Label, "Headset");
            }
        }

        var built = new List<ControllerDevice>();
        var ordered = vrGroups.Values
            .OrderByDescending(g => g.Target.IsPresent)
            .ThenBy(g => g.Role switch
            {
                "Headset" => 0,
                "Motion Controller" => 1,
                "Tracker / Base Station" => 2,
                _ => 3
            })
            .ThenBy(g => g.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        foreach (var group in ordered)
        {
            var target = group.Target;
            var rep = group.Representative;

            emittedIds.Add(target.InstanceId);
            emittedIds.Add(rep.InstanceId);
            if (target.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
            {
                claimedUsbParents.Add(target.InstanceId);
            }

            string? vidPid = ExtractVidPid(target, allDevices) ?? ExtractVidPid(rep, allDevices);
            string connectionType = DetermineGeneralConnectionType(target, allDevices);
            string driverName = !string.IsNullOrWhiteSpace(target.Service)
                ? target.Service
                : (!string.IsNullOrWhiteSpace(rep.Service) ? rep.Service : "WinUSB");

            GetEnabledAndRestartState(target, out bool isEnabled, out bool needsRestart);
            var pdoNames = CollectSubtreePdoNames(target.InstanceId, allDevices, childrenMap);

            string displayName = ResolveFriendlyName(target, allDevices);
            if (string.IsNullOrWhiteSpace(displayName) ||
                GenericDescriptions.Contains(displayName) ||
                GenericInputDescriptions.Contains(displayName))
            {
                displayName = group.Label;
            }

            var style = group.Role == "Motion Controller"
                ? ControllerStyle.VrController
                : ControllerStyle.None;

            string subType = group.Role switch
            {
                "Headset" => "VR Headset (HMD)",
                "Motion Controller" => "VR Motion Controller",
                "Tracker / Base Station" => "VR Tracker / Base Station",
                _ => "VR Link / Bridge"
            };

            built.Add(new ControllerDevice(
                Id: target.InstanceId,
                Name: displayName,
                DeviceDescription: target.DeviceDesc ?? rep.DeviceDesc ?? subType,
                ConnectionType: connectionType,
                DriverName: driverName,
                HardwareTag: vidPid,
                IsConnected: target.IsPresent,
                IsEnabled: isEnabled,
                NeedsRestart: needsRestart,
                ProblemCode: target.ProblemCode,
                ParentUsbDeviceId: null,
                IsUsbDeviceTarget: target.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase),
                KernelPdoNames: pdoNames,
                Category: DeviceCategory.VrDevice,
                Style: style,
                DeviceClass: target.DeviceClass ?? rep.DeviceClass ?? "Holographic",
                Manufacturer: ResolveManufacturer(target, rep, allDevices),
                DriverVersion: target.DriverVersion ?? rep.DriverVersion,
                DriverDate: target.DriverDate ?? rep.DriverDate,
                DriverProvider: target.DriverProvider ?? rep.DriverProvider,
                DriverInfPath: target.DriverInfPath ?? rep.DriverInfPath,
                LocationInfo: target.LocationInfo ?? rep.LocationInfo,
                EnumeratorName: target.EnumeratorName ?? rep.EnumeratorName,
                SubTypeLabel: subType,
                IsLightGun: false,
                IsSystemCritical: false,
                IsDisableable: !target.IsPresent || (target.Status & DN_DISABLEABLE) != 0,
                HardwareIds: target.HardwareIds.Length > 0 ? target.HardwareIds : rep.HardwareIds,
                IsVrDevice: true,
                VrRole: group.Role));
        }

        return built;
    }

    private static bool TryDetectVrDevice(
        RawDeviceInfo raw,
        Dictionary<string, RawDeviceInfo> allDevices,
        out string? label,
        out string? role)
    {
        label = null;
        role = null;

        string cls = raw.DeviceClass ?? string.Empty;

        // Keep standard audio endpoints, monitors, software components, and print queues in their own categories
        // so always-installed virtual VR audio drivers don't trigger false-positive "VR Connected" UI when no HMD is plugged in.
        if (cls.Equals("AudioEndpoint", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("MEDIA", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("Sound", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("SoftwareComponent", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("SoftwareDevice", StringComparison.OrdinalIgnoreCase) ||
            raw.InstanceId.StartsWith("SWD\\", StringComparison.OrdinalIgnoreCase) ||
            raw.InstanceId.StartsWith("ROOT\\", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // 1. Dedicated Windows Holographic / Mixed Reality device classes
        if (cls.Equals("Holographic", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("MixedReality", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("Spatial", StringComparison.OrdinalIgnoreCase))
        {
            string desc = $"{raw.FriendlyName} {raw.BusReportedDesc} {raw.DeviceDesc}";
            role = InferVrRoleFromText(desc, defaultRole: "Headset");
            label = !string.IsNullOrWhiteSpace(raw.FriendlyName) ? raw.FriendlyName.Trim() : "VR Headset";
            return true;
        }

        // 2. Exact known VR VID/PID matches
        string? vidPid = ExtractVidPid(raw, allDevices);
        if (!string.IsNullOrWhiteSpace(vidPid))
        {
            if (KnownVrVidPids.TryGetValue(vidPid, out var known))
            {
                label = known.Label;
                role = known.Role;
                return true;
            }

            // Dedicated VR-only vendor IDs (Meta/Oculus, Bigscreen, Pico, Pimax, Varjo)
            int vidIdx = vidPid.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
            if (vidIdx >= 0 && vidIdx + 8 <= vidPid.Length)
            {
                string vid = vidPid.Substring(vidIdx + 4, 4);
                if (DedicatedVrVendorIds.Contains(vid))
                {
                    string ancestorText = CollectAncestorNames(raw, allDevices);
                    role = InferVrRoleFromText(ancestorText, defaultRole: "Headset");
                    label = ResolveVendorFromVidPid(vidPid) is string v ? $"{v} VR {role}" : $"VR {role}";
                    return true;
                }
            }
        }

        // 3. Explicit VR hardware keywords (headsets, motion controllers, trackers, base stations)
        string text = $"{raw.FriendlyName} {raw.BusReportedDesc} {raw.DeviceDesc}";
        foreach (string kw in VrNameKeywords)
        {
            if (text.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                // Ignore pure virtual monitor/display stubs or generic SteamVR null stubs if not physical hardware
                if (cls.Equals("Monitor", StringComparison.OrdinalIgnoreCase) ||
                    cls.Equals("Display", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                role = InferVrRoleFromText(text, defaultRole: "Headset");
                label = !string.IsNullOrWhiteSpace(raw.FriendlyName)
                    ? raw.FriendlyName.Trim()
                    : (!string.IsNullOrWhiteSpace(raw.BusReportedDesc) ? raw.BusReportedDesc.Trim() : $"{kw} ({role})");
                return true;
            }
        }

        return false;
    }

    private static string InferVrRoleFromText(string text, string defaultRole)
    {
        if (text.Contains("Controller", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Touch", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Knuckles", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Wand", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Sense", StringComparison.OrdinalIgnoreCase))
        {
            return "Motion Controller";
        }

        if (text.Contains("Tracker", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Base Station", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Lighthouse", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Watchman", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Dongle", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Sensor", StringComparison.OrdinalIgnoreCase))
        {
            return "Tracker / Base Station";
        }

        if (text.Contains("Link Box", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("PC Adapter", StringComparison.OrdinalIgnoreCase))
        {
            return "VR Link / Runtime";
        }

        return defaultRole;
    }

    private static VrRuntimeInfo ProbeVrRuntimeInfo()
    {
        string? openXrName = null;
        try
        {
            string? runtimePath = Microsoft.Win32.Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Khronos\OpenXR\1",
                "ActiveRuntime",
                null) as string;

            if (!string.IsNullOrWhiteSpace(runtimePath))
            {
                string lower = runtimePath.ToLowerInvariant();
                if (lower.Contains("steamvr") || lower.Contains("steamxr"))
                    openXrName = "SteamVR";
                else if (lower.Contains("oculus") || lower.Contains("meta"))
                    openXrName = "Meta Quest Link (Oculus)";
                else if (lower.Contains("virtualdesktop") || lower.Contains("vdxr"))
                    openXrName = "Virtual Desktop (VDXR)";
                else if (lower.Contains("mixedreality"))
                    openXrName = "Windows Mixed Reality";
                else if (lower.Contains("pimax"))
                    openXrName = "PimaxXR";
                else if (lower.Contains("varjo"))
                    openXrName = "Varjo OpenXR";
                else if (lower.Contains("monado"))
                    openXrName = "Monado";
                else
                    openXrName = Path.GetFileNameWithoutExtension(runtimePath);
            }
        }
        catch
        {
            // Registry read optional
        }

        var running = new List<string>();
        try
        {
            (string ProcName, string Label)[] knownServers =
            [
                ("vrserver", "SteamVR"),
                ("OVRServer_x64", "Meta Quest Link"),
                ("VirtualDesktop.Streamer", "Virtual Desktop"),
                ("alvr_dashboard", "ALVR"),
                ("PimaxClient", "Pimax Play"),
                ("MixedRealityPortal", "Windows Mixed Reality"),
                ("VarjoBase", "Varjo Base")
            ];

            var activeNames = new HashSet<string>(
                Process.GetProcesses().Select(p =>
                {
                    try { return p.ProcessName; }
                    catch { return string.Empty; }
                }),
                StringComparer.OrdinalIgnoreCase);

            foreach (var (procName, label) in knownServers)
            {
                if (activeNames.Contains(procName))
                {
                    running.Add(label);
                }
            }
        }
        catch
        {
            // Process inspection optional
        }

        return new VrRuntimeInfo(openXrName, running);
    }

    /// <summary>
    /// Enumerates unknown / missing-driver hardware nodes (matching Windows Device Manager's "Other devices"
    /// and Code 28 / Unknown class / driverless problem devices).
    /// </summary>
    private static IReadOnlyList<ControllerDevice> EnumerateUnknownDevicesFromSnapshot(
        Dictionary<string, RawDeviceInfo> allDevices,
        Dictionary<string, List<RawDeviceInfo>> childrenMap)
    {
        var result = new List<ControllerDevice>();

        foreach (var raw in allDevices.Values)
        {
            if (!IsUnknownOrUninstalledDevice(raw))
            {
                continue;
            }

            string? vidPid = ExtractVidPid(raw, allDevices) ?? ExtractPciVenDev(raw);
            string connectionType = DetermineGeneralConnectionType(raw, allDevices);
            string driverName = !string.IsNullOrWhiteSpace(raw.Service) ? raw.Service : "None (No driver)";
            GetEnabledAndRestartState(raw, out bool isEnabled, out bool needsRestart);
            var pdoNames = CollectSubtreePdoNames(raw.InstanceId, allDevices, childrenMap);

            string displayName = !string.IsNullOrWhiteSpace(raw.FriendlyName)
                ? raw.FriendlyName.Trim()
                : (!string.IsNullOrWhiteSpace(raw.BusReportedDesc)
                    ? raw.BusReportedDesc.Trim()
                    : (!string.IsNullOrWhiteSpace(raw.DeviceDesc)
                        ? raw.DeviceDesc.Trim()
                        : (vidPid is not null ? $"Unknown Device ({vidPid})" : "Unknown Device")));

            string subType = raw.ProblemCode switch
            {
                28 => "Missing Driver (Code 28)",
                1 => "Not Configured (Code 1)",
                18 => "Reinstall Drivers (Code 18)",
                43 => "Device Descriptor Failed (Code 43)",
                _ => string.Equals(raw.DeviceClass, "Unknown", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(raw.DeviceClass)
                    ? "Unknown Device"
                    : $"Unidentified ({raw.DeviceClass})"
            };

            result.Add(new ControllerDevice(
                Id: raw.InstanceId,
                Name: displayName,
                DeviceDescription: raw.DeviceDesc ?? "Unknown / Unidentified Hardware Device",
                ConnectionType: connectionType,
                DriverName: driverName,
                HardwareTag: vidPid ?? raw.HardwareIds.FirstOrDefault(),
                IsConnected: raw.IsPresent,
                IsEnabled: isEnabled,
                NeedsRestart: needsRestart,
                ProblemCode: raw.ProblemCode,
                ParentUsbDeviceId: null,
                IsUsbDeviceTarget: raw.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase),
                KernelPdoNames: pdoNames,
                Category: DeviceCategory.Unknown,
                Style: ControllerStyle.None,
                DeviceClass: string.IsNullOrWhiteSpace(raw.DeviceClass) ? "Unknown" : raw.DeviceClass,
                Manufacturer: ResolveManufacturer(raw, raw, allDevices) ?? "Unknown",
                DriverVersion: raw.DriverVersion,
                DriverDate: raw.DriverDate,
                DriverProvider: raw.DriverProvider,
                DriverInfPath: raw.DriverInfPath,
                LocationInfo: raw.LocationInfo,
                EnumeratorName: raw.EnumeratorName,
                SubTypeLabel: subType,
                IsLightGun: false,
                IsSystemCritical: false,
                IsDisableable: !raw.IsPresent || (raw.Status & DN_DISABLEABLE) != 0,
                HardwareIds: raw.HardwareIds));
        }

        return DisambiguateAndSortDevices(result, _ => 0);
    }

    private static bool IsUnknownOrUninstalledDevice(RawDeviceInfo raw)
    {
        // Exclude internal root/software/print tree noise that Device Manager does not list under "Other devices".
        if (raw.InstanceId.StartsWith("HTREE\\", StringComparison.OrdinalIgnoreCase) ||
            raw.InstanceId.StartsWith("SWD\\PRINTENUM", StringComparison.OrdinalIgnoreCase) ||
            raw.InstanceId.StartsWith("ROOT\\RDP_", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string cls = raw.DeviceClass ?? string.Empty;
        if (cls.Equals("SoftwareComponent", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("SoftwareDevice", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("PrintQueue", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("VolumeSnapshot", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        bool hasProblem = raw.IsPresent && (raw.Status & DN_HAS_PROBLEM) != 0;

        // 1. Explicit "Unknown" class or missing class on a present hardware node (Device Manager "Other devices")
        if (cls.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(cls) && raw.IsPresent &&
            (hasProblem || string.IsNullOrWhiteSpace(raw.Service)))
        {
            return true;
        }

        // 2. Code 28 (Drivers not installed), Code 1 (Not configured), or Code 18 (Reinstall drivers) without an active driver
        if (hasProblem && (raw.ProblemCode == 28 ||
                           ((raw.ProblemCode == 1 || raw.ProblemCode == 18) && string.IsNullOrWhiteSpace(raw.Service))))
        {
            return true;
        }

        // 3. Explicit "Unknown USB Device" / "Unknown device" descriptor failure (e.g., Code 43 USB descriptor request failed)
        string desc = $"{raw.FriendlyName} {raw.DeviceDesc}";
        if (desc.Contains("Unknown USB Device", StringComparison.OrdinalIgnoreCase) ||
            string.Equals((raw.DeviceDesc ?? string.Empty).Trim(), "Unknown device", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static IReadOnlyList<ControllerDevice> EnumerateAllDevicesFromSnapshot(
        Dictionary<string, RawDeviceInfo> allDevices,
        Dictionary<string, List<RawDeviceInfo>> childrenMap,
        IReadOnlyList<ControllerDevice> gameControllers,
        IReadOnlyList<ControllerDevice> inputDevices)
    {
        var result = new List<ControllerDevice>();
        var emittedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Seed with our curated Input Devices (Light Guns, Game Controllers, Keyboards, Mice, Touch)
        // so All Devices has the exact same clean names & badges for gaming peripherals.
        foreach (var dev in inputDevices)
        {
            if (emittedIds.Add(dev.Id))
            {
                result.Add(dev);
            }
        }

        // Group identical Processor nodes (e.g. 16/24/32 identical logical cores) into 1 clean CPU card per model.
        var processorGroups = allDevices.Values
            .Where(d => string.Equals(d.DeviceClass, "Processor", StringComparison.OrdinalIgnoreCase))
            .GroupBy(d => (d.FriendlyName ?? d.DeviceDesc ?? "Processor").Trim(), StringComparer.OrdinalIgnoreCase);

        foreach (var cpuGroup in processorGroups)
        {
            var primary = cpuGroup.FirstOrDefault(d => d.IsPresent) ?? cpuGroup.First();
            foreach (var item in cpuGroup)
            {
                emittedIds.Add(item.InstanceId);
            }

            int coreCount = cpuGroup.Count();
            GetEnabledAndRestartState(primary, out bool isEnabled, out bool needsRestart);
            string cpuName = coreCount > 1 ? $"{cpuGroup.Key} ({coreCount} Threads)" : cpuGroup.Key;

            result.Add(new ControllerDevice(
                Id: primary.InstanceId,
                Name: cpuName,
                DeviceDescription: primary.DeviceDesc ?? "Processor",
                ConnectionType: "CPU / ACPI",
                DriverName: primary.Service ?? "intelppm",
                HardwareTag: $"{coreCount} Logical Processors",
                IsConnected: primary.IsPresent,
                IsEnabled: isEnabled,
                NeedsRestart: needsRestart,
                ProblemCode: primary.ProblemCode,
                KernelPdoNames: [],
                Category: DeviceCategory.Processor,
                Style: ControllerStyle.None,
                DeviceClass: "Processor",
                Manufacturer: ResolveManufacturer(primary, primary, allDevices),
                DriverVersion: primary.DriverVersion,
                DriverDate: primary.DriverDate,
                DriverProvider: primary.DriverProvider,
                DriverInfPath: primary.DriverInfPath,
                LocationInfo: primary.LocationInfo,
                EnumeratorName: primary.EnumeratorName ?? "ACPI",
                SubTypeLabel: "Processor",
                IsSystemCritical: true,
                IsDisableable: false,
                HardwareIds: primary.HardwareIds));
        }

        // Query Windows for the primary display adapter so we can tag it clearly for safety warnings.
        var (primaryDisplayDeviceId, primaryDisplayAdapterName) = GetPrimaryDisplayAdapterHints();

        // Enumerate all other meaningful hardware and system devices.
        foreach (var raw in allDevices.Values)
        {
            if (emittedIds.Contains(raw.InstanceId))
            {
                continue;
            }

            // Skip raw internal software components, print queues, and unnamed phantom noise.
            if (ShouldHideFromAllDevices(raw))
            {
                continue;
            }

            var category = ClassifyGeneralDeviceCategory(raw, allDevices);
            bool isMicrophone = category == DeviceCategory.HeadsetAudio && IsMicrophoneAudioDevice(raw);
            string subType = FormatCategoryLabel(category, raw, isMicrophone);
            string displayName = ResolveGeneralDeviceName(raw, allDevices, category, subType);
            if (string.IsNullOrWhiteSpace(displayName))
            {
                continue;
            }

            emittedIds.Add(raw.InstanceId);

            string? vidPid = ExtractVidPid(raw, allDevices) ?? ExtractPciVenDev(raw);
            string connectionType = DetermineGeneralConnectionType(raw, allDevices);
            string driverName = !string.IsNullOrWhiteSpace(raw.Service)
                ? raw.Service
                : (!string.IsNullOrWhiteSpace(raw.DeviceClass) ? raw.DeviceClass : "Kernel");

            GetEnabledAndRestartState(raw, out bool isEnabled, out bool needsRestart);

            bool isPrimaryDisplay = false;
            if (category == DeviceCategory.Gpu && raw.IsPresent)
            {
                isPrimaryDisplay = MatchesPrimaryDisplayAdapter(raw, displayName, primaryDisplayDeviceId, primaryDisplayAdapterName);
            }
            else if (category == DeviceCategory.Monitor && raw.IsPresent)
            {
                isPrimaryDisplay = true;
            }

            bool isPrimaryInput = IsPrimaryNonGamingInputDevice(category, subType, displayName);
            bool isUsbRootOrHost = category == DeviceCategory.UsbHub &&
                ((raw.DeviceDesc?.Contains("Host Controller", StringComparison.OrdinalIgnoreCase) ?? false) ||
                 displayName.Contains("Host Controller", StringComparison.OrdinalIgnoreCase) ||
                 displayName.Contains("Root Hub", StringComparison.OrdinalIgnoreCase));

            bool isCritical = (!string.IsNullOrWhiteSpace(raw.DeviceClass) && CriticalSystemClasses.Contains(raw.DeviceClass))
                || category is DeviceCategory.Gpu or DeviceCategory.Processor or DeviceCategory.Storage or DeviceCategory.System
                || isPrimaryDisplay
                || isPrimaryInput
                || isUsbRootOrHost;

            string? warningReason = BuildGeneralDisableWarningReason(category, subType, isPrimaryDisplay, isPrimaryInput, isUsbRootOrHost);
            bool isDisableable = !raw.IsPresent || (raw.Status & DN_DISABLEABLE) != 0;

            result.Add(new ControllerDevice(
                Id: raw.InstanceId,
                Name: displayName,
                DeviceDescription: raw.DeviceDesc ?? subType,
                ConnectionType: connectionType,
                DriverName: driverName,
                HardwareTag: vidPid,
                IsConnected: raw.IsPresent,
                IsEnabled: isEnabled,
                NeedsRestart: needsRestart,
                ProblemCode: raw.ProblemCode,
                ParentUsbDeviceId: null,
                IsUsbDeviceTarget: raw.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase),
                KernelPdoNames: !string.IsNullOrWhiteSpace(raw.PdoName) ? [raw.PdoName] : [],
                Category: category,
                Style: ControllerStyle.None,
                DeviceClass: raw.DeviceClass,
                Manufacturer: ResolveManufacturer(raw, raw, allDevices),
                DriverVersion: raw.DriverVersion,
                DriverDate: raw.DriverDate,
                DriverProvider: raw.DriverProvider,
                DriverInfPath: raw.DriverInfPath,
                LocationInfo: raw.LocationInfo,
                EnumeratorName: raw.EnumeratorName,
                SubTypeLabel: subType,
                IsLightGun: false,
                IsSystemCritical: isCritical,
                IsDisableable: isDisableable,
                HardwareIds: raw.HardwareIds,
                IsPrimaryDisplay: isPrimaryDisplay,
                IsPrimaryInput: isPrimaryInput,
                DisableWarningReason: warningReason,
                IsMicrophone: isMicrophone));
        }

        // If only a single connected GPU exists and EnumDisplayDevices didn't directly match its ID, mark it as Primary Display.
        var connectedGpus = result.Where(d => d.Category == DeviceCategory.Gpu && d.IsConnected).ToList();
        if (connectedGpus.Count == 1 && !connectedGpus[0].IsPrimaryDisplay)
        {
            int idx = result.IndexOf(connectedGpus[0]);
            result[idx] = connectedGpus[0] with
            {
                IsPrimaryDisplay = true,
                IsSystemCritical = true,
                DisableWarningReason = "This is your only connected display adapter. Disabling it will cause your display to go black or fall back to basic Windows display mode."
            };
        }

        // Order gaming-first: GPUs -> Processors -> Controllers/LightGuns/VR -> Input -> Monitors -> Audio -> Storage -> Network -> Bluetooth -> USB -> Camera -> System
        return DisambiguateAndSortDevices(
            result,
            d => d.Category switch
            {
                DeviceCategory.Gpu => 0,
                DeviceCategory.Processor => 1,
                DeviceCategory.GameController => 2,
                DeviceCategory.LightGun => 3,
                DeviceCategory.VrDevice => 4,
                DeviceCategory.Monitor => 5,
                DeviceCategory.HeadsetAudio => 6,
                DeviceCategory.Mouse => 7,
                DeviceCategory.Keyboard => 8,
                DeviceCategory.TouchPen => 9,
                DeviceCategory.SmartIoT => 10,
                DeviceCategory.Storage => 11,
                DeviceCategory.Network => 12,
                DeviceCategory.Bluetooth => 13,
                DeviceCategory.Camera => 14,
                DeviceCategory.UsbHub => 15,
                DeviceCategory.System => 16,
                _ => 17
            });
    }

    private static IReadOnlyList<ControllerDevice> DisambiguateAndSortDevices(
        List<ControllerDevice> items,
        Func<ControllerDevice, int> categoryPriority)
    {
        var ordered = items
            .OrderByDescending(d => d.IsConnected)
            .ThenBy(categoryPriority)
            .ThenBy(d => d.LightGunPlayerIndex ?? d.ControllerOrder ?? 999)
            .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(d => d.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var nameCounts = ordered
            .GroupBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.CurrentCultureIgnoreCase);

        var nameIndices = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
        return ordered.Select(c =>
        {
            if (nameCounts[c.Name] > 1 && !c.IsLightGun && c.Category != DeviceCategory.GameController)
            {
                int num = nameIndices.GetValueOrDefault(c.Name) + 1;
                nameIndices[c.Name] = num;
                return c with { Name = $"{c.Name} #{num}" };
            }

            return c;
        }).ToArray();
    }

    private static bool ShouldHideFromAllDevices(RawDeviceInfo raw)
    {
        string cls = raw.DeviceClass ?? string.Empty;
        if (cls.Equals("SoftwareComponent", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("SoftwareDevice", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("PrintQueue", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("VolumeSnapshot", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("c_swcomponent", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Hide pure SWD\PRINTENUM and SWD\RADIO noise unless audio endpoint
        if (raw.InstanceId.StartsWith("SWD\\PRINTENUM", StringComparison.OrdinalIgnoreCase) ||
            raw.InstanceId.StartsWith("HTREE\\", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Hide redundant raw HID sub-collections unless they belong to a recognized smart ring,
        // Bluetooth pointer/presenter, macro pad, or IoT HID device.
        if (cls.Equals("HIDClass", StringComparison.OrdinalIgnoreCase))
        {
            string desc = raw.DeviceDesc ?? string.Empty;
            if (desc.Equals("HID-compliant vendor-defined device", StringComparison.OrdinalIgnoreCase) ||
                desc.Equals("HID-compliant system controller", StringComparison.OrdinalIgnoreCase) ||
                desc.Equals("HID-compliant consumer control device", StringComparison.OrdinalIgnoreCase) ||
                desc.Equals("HID-compliant device", StringComparison.OrdinalIgnoreCase))
            {
                string hint = $"{raw.FriendlyName} {raw.BusReportedDesc}";
                if (!IsRecognizedSmartOrPointerText(hint))
                {
                    return true;
                }
            }
        }

        return string.IsNullOrWhiteSpace(raw.FriendlyName) &&
               string.IsNullOrWhiteSpace(raw.BusReportedDesc) &&
               string.IsNullOrWhiteSpace(raw.DeviceDesc);
    }

    private static bool TryClassifyInputDevice(
        RawDeviceInfo raw,
        Dictionary<string, RawDeviceInfo> allDevices,
        out DeviceCategory category,
        out string subTypeLabel)
    {
        category = DeviceCategory.Other;
        subTypeLabel = "Input Device";

        string cls = raw.DeviceClass ?? string.Empty;
        string desc = raw.DeviceDesc ?? string.Empty;
        string friendly = raw.FriendlyName ?? string.Empty;
        string bus = raw.BusReportedDesc ?? string.Empty;
        string ancestorNames = CollectAncestorNames(raw, allDevices);
        string combined = $"{friendly} {bus} {desc} {ancestorNames}";

        // Smart Rings, Wearables & Interactive IoT HID Remotes / Sensors
        if (TryClassifySmartIoTDevice(raw, combined, out string smartSubType, interactiveOnly: true))
        {
            category = DeviceCategory.SmartIoT;
            subTypeLabel = smartSubType;
            return true;
        }

        if (cls.Equals("Keyboard", StringComparison.OrdinalIgnoreCase))
        {
            if (IsPresenterOrPointerText(combined))
            {
                category = DeviceCategory.Mouse;
                subTypeLabel = IsBluetoothDevice(raw) ? "Bluetooth Pointer / Presenter" : "Wireless Presenter";
                return true;
            }

            category = DeviceCategory.Keyboard;
            subTypeLabel = combined.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                ? "Virtual Keyboard"
                : (combined.Contains("Macro", StringComparison.OrdinalIgnoreCase) || combined.Contains("Keypad", StringComparison.OrdinalIgnoreCase)
                    ? "Macro Keypad"
                    : "Keyboard");
            return true;
        }

        if (cls.Equals("Mouse", StringComparison.OrdinalIgnoreCase))
        {
            category = DeviceCategory.Mouse;
            if (combined.Contains("Trackball", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("U-Trak", StringComparison.OrdinalIgnoreCase))
            {
                subTypeLabel = "Arcade Trackball";
            }
            else if (combined.Contains("Spinner", StringComparison.OrdinalIgnoreCase) ||
                     combined.Contains("SpinTrak", StringComparison.OrdinalIgnoreCase) ||
                     combined.Contains("TurboTwist", StringComparison.OrdinalIgnoreCase))
            {
                subTypeLabel = "Arcade Spinner";
            }
            else if (IsPresenterOrPointerText(combined))
            {
                subTypeLabel = combined.Contains("Air Mouse", StringComparison.OrdinalIgnoreCase) ||
                               combined.Contains("AirMouse", StringComparison.OrdinalIgnoreCase) ||
                               combined.Contains("Gyro", StringComparison.OrdinalIgnoreCase)
                    ? "Air Mouse / Gyro Pointer"
                    : (IsBluetoothDevice(raw) ? "Bluetooth Pointer / Presenter" : "Wireless Presenter");
            }
            else if (combined.Contains("Touchpad", StringComparison.OrdinalIgnoreCase) ||
                     combined.Contains("Trackpad", StringComparison.OrdinalIgnoreCase))
            {
                category = DeviceCategory.TouchPen;
                subTypeLabel = "Touchpad";
            }
            else
            {
                subTypeLabel = "Mouse";
            }

            return true;
        }

        // Touchscreens, Precision Touchpads, Drawing Tablets & Stylus Pens (USB, I2C, and Bluetooth)
        foreach (string hwid in raw.HardwareIds.Concat(raw.CompatibleIds))
        {
            if (hwid.Contains("HID_DEVICE_UP:000D_U:", StringComparison.OrdinalIgnoreCase))
            {
                category = DeviceCategory.TouchPen;
                if (hwid.Contains("U:0002", StringComparison.OrdinalIgnoreCase) ||
                    IsStylusText(combined))
                {
                    subTypeLabel = combined.Contains("Wacom", StringComparison.OrdinalIgnoreCase) ||
                                   combined.Contains("Huion", StringComparison.OrdinalIgnoreCase) ||
                                   combined.Contains("XP-Pen", StringComparison.OrdinalIgnoreCase) ||
                                   combined.Contains("Xencelabs", StringComparison.OrdinalIgnoreCase) ||
                                   combined.Contains("Tablet", StringComparison.OrdinalIgnoreCase)
                        ? "Pen / Drawing Tablet"
                        : "Stylus / Pen";
                }
                else if (hwid.Contains("U:0005", StringComparison.OrdinalIgnoreCase) ||
                         combined.Contains("Touchpad", StringComparison.OrdinalIgnoreCase) ||
                         combined.Contains("Trackpad", StringComparison.OrdinalIgnoreCase))
                {
                    subTypeLabel = "Precision Touchpad";
                }
                else
                {
                    subTypeLabel = "Touchscreen / Digitizer";
                }

                return true;
            }

            // Multi-axis Controller (3Dconnexion SpaceMouse, Surface Dial, rotary controllers)
            if (hwid.Contains("HID_DEVICE_UP:0001_U:0008", StringComparison.OrdinalIgnoreCase))
            {
                category = DeviceCategory.TouchPen;
                subTypeLabel = combined.Contains("Dial", StringComparison.OrdinalIgnoreCase)
                    ? "Rotary Dial / Controller"
                    : "3D Controller";
                return true;
            }
        }

        // Bluetooth / USB active styluses whose PnP node doesn't expose UP:000D directly
        if (IsStylusText(combined) &&
            !cls.Equals("Battery", StringComparison.OrdinalIgnoreCase) &&
            !cls.Equals("SoftwareComponent", StringComparison.OrdinalIgnoreCase))
        {
            category = DeviceCategory.TouchPen;
            subTypeLabel = "Stylus / Pen";
            return true;
        }

        // Gaming Macro Pads / Stream Decks / Loupedeck / TourBox / 3Dconnexion / TrackIR / Foot Pedals
        string? vidPid = ExtractVidPid(raw, allDevices);
        if (vidPid is not null &&
            (vidPid.StartsWith("VID_0FD9&", StringComparison.OrdinalIgnoreCase) || // Elgato Stream Deck
             vidPid.StartsWith("VID_256F&", StringComparison.OrdinalIgnoreCase) || // 3Dconnexion SpaceMouse
             vidPid.StartsWith("VID_131D&", StringComparison.OrdinalIgnoreCase) || // NaturalPoint TrackIR
             vidPid.StartsWith("VID_2EC2&", StringComparison.OrdinalIgnoreCase) || // Loupedeck
             vidPid.StartsWith("VID_C251&", StringComparison.OrdinalIgnoreCase)) && // TourBox
            raw.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
        {
            category = DeviceCategory.TouchPen;
            subTypeLabel = vidPid.StartsWith("VID_0FD9&", StringComparison.OrdinalIgnoreCase) ||
                           vidPid.StartsWith("VID_2EC2&", StringComparison.OrdinalIgnoreCase) ||
                           vidPid.StartsWith("VID_C251&", StringComparison.OrdinalIgnoreCase)
                ? "Stream Deck / Macro Pad"
                : (vidPid.StartsWith("VID_131D&", StringComparison.OrdinalIgnoreCase) ? "Head Tracker" : "3D Controller");
            return true;
        }

        if (combined.Contains("Surface Dial", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Stream Deck", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Loupedeck", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("TourBox", StringComparison.OrdinalIgnoreCase))
        {
            category = DeviceCategory.TouchPen;
            subTypeLabel = combined.Contains("Dial", StringComparison.OrdinalIgnoreCase)
                ? "Rotary Dial / Controller"
                : "Stream Deck / Macro Pad";
            return true;
        }

        return false;
    }

    private static DeviceCategory ClassifyGeneralDeviceCategory(RawDeviceInfo raw, Dictionary<string, RawDeviceInfo> allDevices)
    {
        string cls = raw.DeviceClass ?? string.Empty;
        string combined = $"{raw.FriendlyName} {raw.DeviceDesc} {raw.BusReportedDesc}";

        if (TryClassifySmartIoTDevice(raw, combined, out _, interactiveOnly: false))
        {
            return DeviceCategory.SmartIoT;
        }

        if (cls.Equals("Display", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.Gpu;
        if (cls.Equals("Monitor", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.Monitor;
        if (cls.Equals("Processor", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.Processor;
        if (cls.Equals("Keyboard", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.Keyboard;
        if (cls.Equals("Mouse", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.Mouse;
        if (cls.Equals("MEDIA", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("AudioEndpoint", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("Sound", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.HeadsetAudio;
        if (cls.Equals("Net", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.Network;
        if (cls.Equals("Bluetooth", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.Bluetooth;
        if (cls.Equals("DiskDrive", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("SCSIAdapter", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("HDC", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("CDROM", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.Storage;
        if (cls.Equals("USB", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("USBDevice", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("USBFunctionController", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.UsbHub;
        if (cls.Equals("Camera", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("Image", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Webcam", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Capture", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.Camera;
        if (cls.Equals("System", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("Computer", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("Firmware", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("Battery", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("SecurityDevices", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.System;

        if (cls.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) return DeviceCategory.Unknown;
        if (IsGameControllerNode(raw)) return DeviceCategory.GameController;
        return DeviceCategory.Other;
    }

    private static string FormatCategoryLabel(DeviceCategory category, RawDeviceInfo raw, bool isMicrophone = false) => category switch
    {
        DeviceCategory.Unknown => raw.ProblemCode == 28 ? "Missing Driver (Code 28)" : "Unknown Device",
        DeviceCategory.Gpu => "Graphics Card (GPU)",
        DeviceCategory.Monitor => "Display / Monitor",
        DeviceCategory.Processor => "Processor (CPU)",
        DeviceCategory.HeadsetAudio => isMicrophone
            ? "Microphone / Audio Input"
            : (string.Equals(raw.DeviceClass, "AudioEndpoint", StringComparison.OrdinalIgnoreCase)
                ? (raw.InstanceId.Contains("{0.0.0.", StringComparison.OrdinalIgnoreCase) ? "Speakers / Audio Output" : "Audio Endpoint")
                : "Audio & Gaming Sound"),
        DeviceCategory.Network => (raw.DeviceDesc ?? raw.FriendlyName ?? "").Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) ||
                                  (raw.DeviceDesc ?? raw.FriendlyName ?? "").Contains("Wireless", StringComparison.OrdinalIgnoreCase)
            ? "Wi-Fi Adapter"
            : "Network Adapter",
        DeviceCategory.Storage => (raw.DeviceDesc ?? raw.FriendlyName ?? "").Contains("NVMe", StringComparison.OrdinalIgnoreCase)
            ? "NVMe SSD"
            : (string.Equals(raw.DeviceClass, "DiskDrive", StringComparison.OrdinalIgnoreCase) ? "Storage Drive" : "Storage Controller"),
        DeviceCategory.Bluetooth => "Bluetooth Device",
        DeviceCategory.UsbHub => (raw.DeviceDesc ?? "").Contains("Host Controller", StringComparison.OrdinalIgnoreCase)
            ? "USB Host Controller"
            : ((raw.DeviceDesc ?? "").Contains("Hub", StringComparison.OrdinalIgnoreCase) ? "USB Hub" : "USB Device"),
        DeviceCategory.Camera => "Camera / Capture",
        DeviceCategory.System => "System / Chipset",
        DeviceCategory.Keyboard => "Keyboard",
        DeviceCategory.Mouse => "Mouse",
        DeviceCategory.TouchPen => "Touch / Pen",
        DeviceCategory.SmartIoT => ResolveSmartIoTSubType(raw),
        DeviceCategory.LightGun => "Arcade Light Gun",
        DeviceCategory.VrDevice => "VR Headset / Control",
        DeviceCategory.GameController => "Game Controller",
        _ => !string.IsNullOrWhiteSpace(raw.DeviceClass) ? raw.DeviceClass : "Hardware Device"
    };

    private static bool TryDetectLightGun(
        RawDeviceInfo raw,
        RawDeviceInfo target,
        Dictionary<string, RawDeviceInfo> allDevices,
        out string? brand)
    {
        return TryDetectLightGun(raw, target, allDevices, out brand, out _);
    }

    private static bool TryDetectLightGun(
        RawDeviceInfo raw,
        RawDeviceInfo target,
        Dictionary<string, RawDeviceInfo> allDevices,
        out string? brand,
        out int? preferredPlayer)
    {
        brand = null;
        preferredPlayer = null;

        string? vidPid = ExtractVidPid(raw, allDevices) ?? ExtractVidPid(target, allDevices);
        if (!string.IsNullOrWhiteSpace(vidPid) && KnownLightGunVidPids.TryGetValue(vidPid, out var known))
        {
            brand = known.Brand;
            preferredPlayer = known.DefaultPlayer;
            return true;
        }

        // Check name, bus description, and parent chain for known light gun keywords.
        string textToCheck = CollectAncestorNames(raw, allDevices);
        foreach (string kw in LightGunNameKeywords)
        {
            if (textToCheck.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                brand = kw switch
                {
                    "Sinden" => "Sinden Lightgun",
                    "GUN4IR" => "GUN4IR Light Gun",
                    "AimTrak" => "Ultimarc AimTrak",
                    "OpenFIRE" => "OpenFIRE Light Gun",
                    "Blamcon" => "Blamcon Light Gun",
                    "RetroShooter" or "RS3 Reaper" => "RetroShooter Light Gun",
                    "DolphinBar" => "Mayflash DolphinBar",
                    "GunCon" => "GunCon Light Gun",
                    "TopGun" => "EMS TopGun",
                    _ => "Arcade Light Gun"
                };

                // Try parsing explicit P1/P2/P3/P4 or Player 1..4 from the descriptor
                if (textToCheck.Contains("P2", StringComparison.OrdinalIgnoreCase) || textToCheck.Contains("Player 2", StringComparison.OrdinalIgnoreCase) || textToCheck.Contains("Red", StringComparison.OrdinalIgnoreCase))
                {
                    preferredPlayer = 2;
                }
                else if (textToCheck.Contains("P3", StringComparison.OrdinalIgnoreCase) || textToCheck.Contains("Player 3", StringComparison.OrdinalIgnoreCase))
                {
                    preferredPlayer = 3;
                }
                else if (textToCheck.Contains("P4", StringComparison.OrdinalIgnoreCase) || textToCheck.Contains("Player 4", StringComparison.OrdinalIgnoreCase))
                {
                    preferredPlayer = 4;
                }
                else if (textToCheck.Contains("P1", StringComparison.OrdinalIgnoreCase) || textToCheck.Contains("Player 1", StringComparison.OrdinalIgnoreCase) || textToCheck.Contains("Blue", StringComparison.OrdinalIgnoreCase))
                {
                    preferredPlayer = 1;
                }

                return true;
            }
        }

        // HID Usage Page 0x05 (Game Controls) Usage 0x03 (Gun Device)
        foreach (string hwid in raw.HardwareIds.Concat(raw.CompatibleIds))
        {
            if (hwid.Contains("HID_DEVICE_UP:0005_U:0003", StringComparison.OrdinalIgnoreCase))
            {
                brand = "HID Light Gun";
                return true;
            }
        }

        return false;
    }

    private static string CollectAncestorNames(RawDeviceInfo dev, Dictionary<string, RawDeviceInfo> allDevices)
    {
        var sb = new StringBuilder();
        var current = dev;
        for (int depth = 0; depth < 3 && current is not null; depth++)
        {
            if (!string.IsNullOrWhiteSpace(current.FriendlyName)) sb.Append(' ').Append(current.FriendlyName);
            if (!string.IsNullOrWhiteSpace(current.BusReportedDesc)) sb.Append(' ').Append(current.BusReportedDesc);
            if (!string.IsNullOrWhiteSpace(current.DeviceDesc)) sb.Append(' ').Append(current.DeviceDesc);
            if (string.IsNullOrWhiteSpace(current.ParentId) || !allDevices.TryGetValue(current.ParentId, out current))
            {
                break;
            }
        }
        return sb.ToString();
    }

    private static RawDeviceInfo? FindPhysicalUsbDeviceAncestor(RawDeviceInfo dev, Dictionary<string, RawDeviceInfo> allDevices)
    {
        RawDeviceInfo? bestUsb = null;
        var current = dev;
        for (int depth = 0; depth < 4 && current is not null; depth++)
        {
            if (current.InstanceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
            {
                string desc = current.DeviceDesc ?? string.Empty;
                if (!desc.Contains("Hub", StringComparison.OrdinalIgnoreCase) &&
                    !desc.Contains("Host Controller", StringComparison.OrdinalIgnoreCase))
                {
                    bestUsb = current;
                }
            }

            if (string.IsNullOrWhiteSpace(current.ParentId) || !allDevices.TryGetValue(current.ParentId, out current))
            {
                break;
            }
        }
        return bestUsb;
    }

    private static bool HasAncestorInSet(RawDeviceInfo dev, HashSet<string> ancestorIds, Dictionary<string, RawDeviceInfo> allDevices)
    {
        if (ancestorIds.Count == 0) return false;
        string? parentId = dev.ParentId;
        for (int depth = 0; depth < 4 && !string.IsNullOrWhiteSpace(parentId); depth++)
        {
            if (ancestorIds.Contains(parentId))
            {
                return true;
            }

            if (!allDevices.TryGetValue(parentId, out var parent))
            {
                break;
            }

            parentId = parent.ParentId;
        }
        return false;
    }

    private static ControllerStyle DetectControllerStyle(string name, string? vidPid, RawDeviceInfo target, RawDeviceInfo raw)
    {
        string text = $"{name} {target.DeviceDesc} {raw.DeviceDesc} {target.Service} {raw.Service}";

        if ((!string.IsNullOrWhiteSpace(vidPid) && KnownVrVidPids.TryGetValue(vidPid, out var vrKnown) && vrKnown.Role == "Motion Controller") ||
            text.Contains("Oculus Touch", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Index Controller", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Knuckles", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Sense Controller", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Vive Controller", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Vive Wand", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Motion Controller", StringComparison.OrdinalIgnoreCase))
        {
            return ControllerStyle.VrController;
        }

        if (text.Contains("Wheel", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Steering", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Driving Force", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("DFGT", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("G25", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("G27", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("G29", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("G920", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("G923", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("PRO Racing", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Fanatec", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("MOZA", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Simagic", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Simucube", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Asetek", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Cammus", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("PXN", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("T150", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("T248", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("T300", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("T500", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("T818", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("TS-PC", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("T-GT", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("TX Racing", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Heusinkveld", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("DirectForce", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Handbrake", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Shifter", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Pedal", StringComparison.OrdinalIgnoreCase))
        {
            return ControllerStyle.RacingWheel;
        }

        if (text.Contains("Flight", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("HOTAS", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Warthog", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("T.16000", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("X52", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("X56", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("VKB", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("VIRPIL", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Yoke", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Rudder", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Thrustmaster", StringComparison.OrdinalIgnoreCase) && text.Contains("Stick", StringComparison.OrdinalIgnoreCase))
        {
            return ControllerStyle.FlightStick;
        }

        if (text.Contains("Arcade", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Fightstick", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Fight Stick", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Hitbox", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Qanba", StringComparison.OrdinalIgnoreCase))
        {
            return ControllerStyle.ArcadeStick;
        }

        if ((vidPid?.StartsWith("VID_054C&", StringComparison.OrdinalIgnoreCase) ?? false) ||
            text.Contains("DualSense", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("DualShock", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("PlayStation", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("PS4", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("PS5", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("PS3", StringComparison.OrdinalIgnoreCase))
        {
            return ControllerStyle.PlayStation;
        }

        if ((vidPid?.StartsWith("VID_057E&", StringComparison.OrdinalIgnoreCase) ?? false) ||
            text.Contains("Nintendo", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Switch", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Joy-Con", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Pro Controller", StringComparison.OrdinalIgnoreCase))
        {
            return ControllerStyle.NintendoSwitch;
        }

        if ((vidPid?.StartsWith("VID_045E&", StringComparison.OrdinalIgnoreCase) ?? false) ||
            text.Contains("Xbox", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("XINPUT", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(target.Service, "xusb22", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(target.Service, "xboxgip", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(target.Service, "xinputhid", StringComparison.OrdinalIgnoreCase))
        {
            return ControllerStyle.Xbox;
        }

        return ControllerStyle.GenericGamepad;
    }

    private static string FormatControllerStyleLabel(ControllerStyle style) => style switch
    {
        ControllerStyle.Xbox => "Xbox Controller",
        ControllerStyle.PlayStation => "PlayStation Controller",
        ControllerStyle.NintendoSwitch => "Nintendo Switch Controller",
        ControllerStyle.RacingWheel => "Racing Wheel / Pedals",
        ControllerStyle.FlightStick => "Flight Stick / HOTAS",
        ControllerStyle.ArcadeStick => "Arcade Fight Stick",
        ControllerStyle.LightGun => "Arcade Light Gun",
        ControllerStyle.VrController => "VR Motion Controller",
        ControllerStyle.GenericGamepad => "HID Gamepad",
        _ => "Controller"
    };

    private static string ResolveGeneralDeviceName(
        RawDeviceInfo dev,
        Dictionary<string, RawDeviceInfo> allDevices,
        DeviceCategory category,
        string fallbackLabel)
    {
        if (IsUsefulGeneralName(dev.FriendlyName))
        {
            return dev.FriendlyName!.Trim();
        }

        if (IsUsefulGeneralName(dev.BusReportedDesc))
        {
            return dev.BusReportedDesc!.Trim();
        }

        // For Keyboards, Mice, and Touch devices, walk up to USB/BT parent to get the real hardware name
        // (e.g., "Logitech G Pro X Superlight" instead of "HID-compliant mouse")!
        if (category is DeviceCategory.Keyboard or DeviceCategory.Mouse or DeviceCategory.TouchPen or DeviceCategory.LightGun)
        {
            string? parentId = dev.ParentId;
            for (int depth = 0; depth < 3 && !string.IsNullOrWhiteSpace(parentId); depth++)
            {
                if (!allDevices.TryGetValue(parentId, out var parent))
                {
                    break;
                }

                if (IsUsefulGeneralName(parent.FriendlyName))
                {
                    string pname = parent.FriendlyName!.Trim();
                    return AppendCategoryHintIfNeeded(pname, category);
                }

                if (IsUsefulGeneralName(parent.BusReportedDesc))
                {
                    string pname = parent.BusReportedDesc!.Trim();
                    return AppendCategoryHintIfNeeded(pname, category);
                }

                parentId = parent.ParentId;
            }
        }

        string desc = !string.IsNullOrWhiteSpace(dev.DeviceDesc) ? dev.DeviceDesc.Trim() : fallbackLabel;
        if (GenericInputDescriptions.Contains(desc) || GenericDescriptions.Contains(desc))
        {
            string? vidPid = ExtractVidPid(dev, allDevices);
            string? vendor = ResolveVendorFromVidPid(vidPid) ?? CleanManufacturer(dev.Manufacturer);
            if (!string.IsNullOrWhiteSpace(vendor))
            {
                return $"{vendor} {fallbackLabel}";
            }
        }

        return desc;
    }

    private static string AppendCategoryHintIfNeeded(string name, DeviceCategory category)
    {
        if (category == DeviceCategory.Keyboard &&
            !name.Contains("Keyboard", StringComparison.OrdinalIgnoreCase) &&
            !name.Contains("Keypad", StringComparison.OrdinalIgnoreCase))
        {
            return $"{name} (Keyboard)";
        }

        if (category == DeviceCategory.Mouse &&
            !name.Contains("Mouse", StringComparison.OrdinalIgnoreCase) &&
            !name.Contains("Trackball", StringComparison.OrdinalIgnoreCase) &&
            !name.Contains("Spinner", StringComparison.OrdinalIgnoreCase))
        {
            return $"{name} (Mouse)";
        }

        return name;
    }

    private static bool IsUsefulGeneralName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string trimmed = name.Trim();
        if (trimmed.Length < 2) return false;
        if (GenericDescriptions.Contains(trimmed) || GenericInputDescriptions.Contains(trimmed)) return false;
        if (trimmed.Contains("Root Hub", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Generic USB Hub", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return true;
    }

    private static string? ResolveManufacturer(RawDeviceInfo primary, RawDeviceInfo fallback, Dictionary<string, RawDeviceInfo> allDevices)
    {
        string? vidPid = ExtractVidPid(primary, allDevices) ?? ExtractVidPid(fallback, allDevices);
        string? knownVendor = ResolveVendorFromVidPid(vidPid);
        if (!string.IsNullOrWhiteSpace(knownVendor))
        {
            return knownVendor;
        }

        return CleanManufacturer(primary.Manufacturer) ?? CleanManufacturer(fallback.Manufacturer);
    }

    private static string? CleanManufacturer(string? mfg)
    {
        if (string.IsNullOrWhiteSpace(mfg)) return null;
        string trimmed = mfg.Trim();
        if (trimmed.StartsWith("(", StringComparison.Ordinal) && trimmed.EndsWith(")", StringComparison.Ordinal))
        {
            return null;
        }
        return trimmed;
    }

    private static string? ResolveVendorFromVidPid(string? vidPid)
    {
        if (string.IsNullOrWhiteSpace(vidPid) || vidPid.Length < 8) return null;
        int idx = vidPid.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
        if (idx < 0 || idx + 8 > vidPid.Length) return null;
        string vid = vidPid.Substring(idx + 4, 4);
        return KnownInputVendors.TryGetValue(vid, out string? vendor) ? vendor : null;
    }

    private static string? ExtractPciVenDev(RawDeviceInfo raw)
    {
        string src = raw.InstanceId;
        if (!src.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)) return null;
        int venIdx = src.IndexOf("VEN_", StringComparison.OrdinalIgnoreCase);
        int devIdx = src.IndexOf("DEV_", StringComparison.OrdinalIgnoreCase);
        if (venIdx >= 0 && devIdx >= 0 && venIdx + 8 <= src.Length && devIdx + 8 <= src.Length)
        {
            return $"PCI {src.Substring(venIdx, 8)}&{src.Substring(devIdx, 8)}";
        }
        return null;
    }

    private static string DetermineGeneralConnectionType(RawDeviceInfo dev, Dictionary<string, RawDeviceInfo> allDevices)
    {
        string id = dev.InstanceId;
        if (id.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)) return "PCIe";
        if (id.StartsWith("ACPI\\", StringComparison.OrdinalIgnoreCase)) return "ACPI / Onboard";
        if (id.StartsWith("SCSI\\", StringComparison.OrdinalIgnoreCase) || id.StartsWith("NVME\\", StringComparison.OrdinalIgnoreCase)) return "NVMe / Storage";
        if (id.StartsWith("DISPLAY\\", StringComparison.OrdinalIgnoreCase)) return "DisplayPort / HDMI";
        if (id.StartsWith("HDAUDIO\\", StringComparison.OrdinalIgnoreCase)) return "HD Audio";
        if (id.StartsWith("SWD\\MMDEVAPI", StringComparison.OrdinalIgnoreCase)) return "Audio Endpoint";
        if (id.StartsWith("BTH", StringComparison.OrdinalIgnoreCase)) return "Bluetooth";
        if (id.StartsWith("PS2\\", StringComparison.OrdinalIgnoreCase) || (dev.DeviceDesc?.Contains("PS/2", StringComparison.OrdinalIgnoreCase) ?? false)) return "PS/2";
        return DetermineConnectionType(dev, allDevices);
    }

    private static void GetEnabledAndRestartState(RawDeviceInfo node, out bool isEnabled, out bool needsRestart)
    {
        bool isDisabledByProblem = node.IsPresent &&
            (node.Status & DN_HAS_PROBLEM) != 0 &&
            node.ProblemCode == CM_PROB_DISABLED;
        bool isDisabledByConfig = (node.ConfigFlags & CONFIGFLAG_DISABLED) != 0;
        isEnabled = !(isDisabledByProblem || isDisabledByConfig);

        needsRestart = node.IsPresent && (
            (node.Status & DN_NEED_RESTART) != 0 ||
            ((node.Status & DN_HAS_PROBLEM) != 0 &&
             (node.ProblemCode == CM_PROB_NEED_RESTART || node.ProblemCode == CM_PROB_WILL_BE_REMOVED)));
    }

    public static string FormatProblemCode(uint problemCode) => problemCode switch
    {
        0 => "Working properly",
        1 => "Code 1: Device is not configured correctly",
        3 => "Code 3: Driver may be corrupted or system low on memory",
        10 => "Code 10: This device cannot start",
        12 => "Code 12: Cannot find enough free resources",
        14 => "Code 14: Restart required (handle locked)",
        18 => "Code 18: Reinstall drivers for this device",
        19 => "Code 19: Registry configuration incomplete or damaged",
        21 => "Code 21: Windows is removing this device (restart pending)",
        22 => "Code 22: Device is disabled",
        24 => "Code 24: Device not present or drivers not installed",
        28 => "Code 28: Drivers for this device are not installed",
        29 => "Code 29: Disabled by firmware",
        31 => "Code 31: Windows cannot load required drivers",
        32 => "Code 32: Driver start service disabled in registry",
        37 => "Code 37: Cannot initialize device driver",
        39 => "Code 39: Cannot load device driver",
        43 => "Code 43: Windows stopped this device because it reported problems",
        45 => "Code 45: Hardware device is currently disconnected",
        47 => "Code 47: Prepared for safe removal",
        52 => "Code 52: Driver digital signature could not be verified",
        _ => $"Code {problemCode}: Device reported a problem"
    };

    /// <summary>
    /// Queries Windows Raw Input API (GetRawInputDeviceList) to enumerate independent low-level
    /// mice, keyboards, and HID endpoints - critical for verifying multiplayer Light Gun separation!
    /// </summary>
    public static IReadOnlyList<RawInputEndpointInfo> EnumerateRawInputEndpoints()
    {
        var results = new List<RawInputEndpointInfo>();
        try
        {
            uint deviceCount = 0;
            uint cbSize = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            if (GetRawInputDeviceList(null, ref deviceCount, cbSize) != 0 || deviceCount == 0)
            {
                return results;
            }

            var list = new RAWINPUTDEVICELIST[deviceCount];
            uint fetched = GetRawInputDeviceList(list, ref deviceCount, cbSize);
            if (fetched == unchecked((uint)-1))
            {
                return results;
            }

            for (int i = 0; i < fetched; i++)
            {
                var item = list[i];
                string path = GetRawInputDeviceName(item.hDevice);
                string? vidPid = MatchVidPid(path);
                bool isLightGun = false;
                string? lgBrand = null;

                if (!string.IsNullOrWhiteSpace(vidPid) && KnownLightGunVidPids.TryGetValue(vidPid, out var knownLg))
                {
                    isLightGun = true;
                    lgBrand = knownLg.Brand;
                }
                else
                {
                    foreach (string kw in LightGunNameKeywords)
                    {
                        if (path.Contains(kw, StringComparison.OrdinalIgnoreCase))
                        {
                            isLightGun = true;
                            lgBrand = kw;
                            break;
                        }
                    }
                }

                int buttons = 0;
                int sampleRate = 0;
                bool horizWheel = false;
                int usagePage = 0;
                int usage = 0;

                uint infoSize = (uint)Marshal.SizeOf<RID_DEVICE_INFO>();
                var info = new RID_DEVICE_INFO { cbSize = infoSize };
                if (GetRawInputDeviceInfoW(item.hDevice, RIDI_DEVICEINFO, ref info, ref infoSize) != unchecked((uint)-1))
                {
                    if (item.dwType == RIM_TYPEMOUSE)
                    {
                        buttons = (int)info.mouse.dwNumberOfButtons;
                        sampleRate = (int)info.mouse.dwSampleRate;
                        horizWheel = info.mouse.fHasHorizontalWheel != 0;
                    }
                    else if (item.dwType == RIM_TYPEKEYBOARD)
                    {
                        buttons = (int)info.keyboard.dwNumberOfKeysTotal;
                    }
                    else if (item.dwType == RIM_TYPEHID)
                    {
                        usagePage = info.hid.usUsagePage;
                        usage = info.hid.usUsage;
                        if (usagePage == 0x05 && usage == 0x03)
                        {
                            isLightGun = true;
                            lgBrand ??= "HID Light Gun";
                        }
                    }
                }

                string kind = item.dwType switch
                {
                    RIM_TYPEMOUSE => "Mouse",
                    RIM_TYPEKEYBOARD => "Keyboard",
                    RIM_TYPEHID => "HID",
                    _ => "Other"
                };

                results.Add(new RawInputEndpointInfo(
                    DeviceHandle: item.hDevice,
                    DevicePath: path,
                    Kind: kind,
                    HardwareTag: vidPid,
                    ButtonCount: buttons,
                    SampleRate: sampleRate,
                    IsHorizontalWheel: horizWheel,
                    UsagePage: usagePage,
                    Usage: usage,
                    IsLikelyLightGun: isLightGun,
                    LightGunBrand: lgBrand));
            }
        }
        catch
        {
            // Ignore Raw Input enumeration errors on restricted environments.
        }

        return results;
    }

    private static string GetRawInputDeviceName(nint hDevice)
    {
        uint chars = 0;
        GetRawInputDeviceInfoW(hDevice, RIDI_DEVICENAME, IntPtr.Zero, ref chars);
        if (chars == 0) return string.Empty;

        nint buffer = Marshal.AllocHGlobal((int)(chars * 2));
        try
        {
            if (GetRawInputDeviceInfoW(hDevice, RIDI_DEVICENAME, buffer, ref chars) == unchecked((uint)-1))
            {
                return string.Empty;
            }

            return Marshal.PtrToStringUni(buffer)?.TrimEnd('\0') ?? string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICELIST
    {
        public nint hDevice;
        public uint dwType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RID_DEVICE_INFO_MOUSE
    {
        public uint dwId;
        public uint dwNumberOfButtons;
        public uint dwSampleRate;
        public int fHasHorizontalWheel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RID_DEVICE_INFO_KEYBOARD
    {
        public uint dwType;
        public uint dwSubType;
        public uint dwKeyboardMode;
        public uint dwNumberOfFunctionKeys;
        public uint dwNumberOfIndicators;
        public uint dwNumberOfKeysTotal;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RID_DEVICE_INFO_HID
    {
        public uint dwVendorId;
        public uint dwProductId;
        public uint dwVersionNumber;
        public ushort usUsagePage;
        public ushort usUsage;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct RID_DEVICE_INFO
    {
        [FieldOffset(0)] public uint cbSize;
        [FieldOffset(4)] public uint dwType;
        [FieldOffset(8)] public RID_DEVICE_INFO_MOUSE mouse;
        [FieldOffset(8)] public RID_DEVICE_INFO_KEYBOARD keyboard;
        [FieldOffset(8)] public RID_DEVICE_INFO_HID hid;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(
        [Out] RAWINPUTDEVICELIST[]? pRawInputDeviceList,
        ref uint puiNumDevices,
        uint cbSize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(
        nint hDevice,
        uint uiCommand,
        nint pData,
        ref uint pcbSize);

    private static bool IsBluetoothDevice(RawDeviceInfo raw)
    {
        return raw.InstanceId.StartsWith("BTH", StringComparison.OrdinalIgnoreCase) ||
               (raw.EnumeratorName?.StartsWith("BTH", StringComparison.OrdinalIgnoreCase) ?? false) ||
               raw.HardwareIds.Any(h => h.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase) ||
                                        h.Contains("BTHLE", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsPresenterOrPointerText(string text)
    {
        return text.Contains("Presenter", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Spotlight", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Air Mouse", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("AirMouse", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Gyro Mouse", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Laser Pointer", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Bluetooth Pointer", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Page Turner", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Clicker", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Logitech R400", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Logitech R500", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Logitech R800", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsStylusText(string text)
    {
        return text.Contains("Stylus", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Surface Pen", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Slim Pen", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Active Pen", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Digital Pen", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("S Pen", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Apple Pencil", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Wacom", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Huion", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("XP-Pen", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Xencelabs", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Intuos", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Cintiq", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsRecognizedSmartOrPointerText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return IsPresenterOrPointerText(text) ||
               IsStylusText(text) ||
               text.Contains("Ring", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Remote", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Dial", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Stream Deck", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Flic", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("IoT", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryClassifySmartIoTDevice(
        RawDeviceInfo raw,
        string combined,
        out string subTypeLabel,
        bool interactiveOnly)
    {
        subTypeLabel = "IoT / Smart Device";
        string cls = raw.DeviceClass ?? string.Empty;

        // 1. Smart Rings (Oura, Galaxy Ring, Ultrahuman, RingConn, Circular, Colmi, BLE scroll/control rings)
        if (combined.Contains("Smart Ring", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Oura", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Galaxy Ring", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Ultrahuman", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("RingConn", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Circular Ring", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Evie Ring", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Colmi", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Scroll Ring", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Finger Ring", StringComparison.OrdinalIgnoreCase) ||
            (IsBluetoothDevice(raw) && combined.Contains("Ring", StringComparison.OrdinalIgnoreCase) &&
             !combined.Contains("String", StringComparison.OrdinalIgnoreCase) &&
             !combined.Contains("Spring", StringComparison.OrdinalIgnoreCase) &&
             !combined.Contains("Pairing", StringComparison.OrdinalIgnoreCase) &&
             !combined.Contains("Hearing", StringComparison.OrdinalIgnoreCase)))
        {
            subTypeLabel = "Smart Ring";
            return true;
        }

        // 2. Wearables & Smart Bands / Watches / Haptic Vests
        if (combined.Contains("Galaxy Watch", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Pixel Watch", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Garmin", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Fitbit", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Whoop", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Smart Band", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Smartwatch", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("bHaptics", StringComparison.OrdinalIgnoreCase))
        {
            subTypeLabel = "Smart Wearable";
            return true;
        }

        // 3. Bluetooth / BLE Smart Remotes, Media Clickers, Flic Smart Buttons
        if (combined.Contains("Flic", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Bluetooth Remote", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Media Remote", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Shutter Remote", StringComparison.OrdinalIgnoreCase) ||
            (IsBluetoothDevice(raw) && combined.Contains("Remote", StringComparison.OrdinalIgnoreCase) &&
             !combined.Contains("Remote Desktop", StringComparison.OrdinalIgnoreCase)))
        {
            subTypeLabel = "Bluetooth Remote / IoT";
            return true;
        }

        // 4. HID Sensors / Accelerometers / Gyroscopes / IMUs (Usage Page 0x20 or Sensor class)
        if (cls.Equals("Sensor", StringComparison.OrdinalIgnoreCase) ||
            raw.HardwareIds.Any(h => h.Contains("HID_DEVICE_UP:0020", StringComparison.OrdinalIgnoreCase)))
        {
            subTypeLabel = "HID Sensor / IMU";
            return true;
        }

        if (interactiveOnly)
        {
            return false;
        }

        // 5. IoT Smart-Home Bridges, Zigbee/Z-Wave/Thread/Matter Dongles & Microcontroller Boards
        if (combined.Contains("Zigbee", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Z-Wave", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("ZWave", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("ConBee", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("SkyConnect", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Sonoff", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Matter", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Thread Border", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Philips Hue", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Key Light", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Smart Plug", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Smart Switch", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Home Assistant", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("IoT", StringComparison.OrdinalIgnoreCase))
        {
            subTypeLabel = "IoT / Smart Hub";
            return true;
        }

        if (combined.Contains("ESP32", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("ESP8266", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Arduino", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("CP210", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("CH340", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("FT232", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Raspberry Pi Pico", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("CircuitPython", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("MicroPython", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("Nordic", StringComparison.OrdinalIgnoreCase))
        {
            subTypeLabel = "IoT Board / Bridge";
            return true;
        }

        return false;
    }

    private static string ResolveSmartIoTSubType(RawDeviceInfo raw)
    {
        string combined = $"{raw.FriendlyName} {raw.BusReportedDesc} {raw.DeviceDesc}";
        return TryClassifySmartIoTDevice(raw, combined, out string label, interactiveOnly: false)
            ? label
            : "IoT / Smart Device";
    }

    private static bool IsPrimaryNonGamingInputDevice(DeviceCategory category, string subTypeLabel, string displayName)
    {
        // Gaming devices (controllers, light guns, VR, Smart Rings/IoT, pointers/presenters,
        // styluses, arcade trackballs/spinners, macro pads, head trackers) must NEVER trigger primary input warnings.
        if (category is DeviceCategory.GameController or DeviceCategory.LightGun or DeviceCategory.VrDevice or DeviceCategory.SmartIoT)
        {
            return false;
        }

        if (category == DeviceCategory.Keyboard)
        {
            return !subTypeLabel.Contains("Virtual", StringComparison.OrdinalIgnoreCase) &&
                   !subTypeLabel.Contains("Macro", StringComparison.OrdinalIgnoreCase);
        }

        if (category == DeviceCategory.Mouse)
        {
            return !subTypeLabel.Contains("Arcade", StringComparison.OrdinalIgnoreCase) &&
                   !subTypeLabel.Contains("Trackball", StringComparison.OrdinalIgnoreCase) &&
                   !subTypeLabel.Contains("Spinner", StringComparison.OrdinalIgnoreCase) &&
                   !subTypeLabel.Contains("Pointer", StringComparison.OrdinalIgnoreCase) &&
                   !subTypeLabel.Contains("Presenter", StringComparison.OrdinalIgnoreCase) &&
                   !subTypeLabel.Contains("Air Mouse", StringComparison.OrdinalIgnoreCase);
        }

        if (category == DeviceCategory.TouchPen)
        {
            return subTypeLabel.Contains("Touchpad", StringComparison.OrdinalIgnoreCase) ||
                   subTypeLabel.Contains("Trackpad", StringComparison.OrdinalIgnoreCase) ||
                   displayName.Contains("Touchpad", StringComparison.OrdinalIgnoreCase) ||
                   displayName.Contains("Trackpad", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static string BuildPrimaryInputWarningReason(DeviceCategory category, string subTypeLabel) => category switch
    {
        DeviceCategory.Keyboard =>
            "Disabling a primary keyboard may prevent you from typing, using keyboard shortcuts, or re-enabling hardware.",
        DeviceCategory.Mouse =>
            "Disabling a primary mouse may cause you to lose cursor control, making it difficult to re-enable without a keyboard or reboot.",
        DeviceCategory.TouchPen =>
            $"Disabling this {subTypeLabel.ToLowerInvariant()} may cause you to lose pointer control if no external mouse is connected.",
        _ =>
            "Disabling a primary input device may cause loss of system input."
    };

    private static string? BuildGeneralDisableWarningReason(
        DeviceCategory category,
        string subType,
        bool isPrimaryDisplay,
        bool isPrimaryInput,
        bool isUsbRootOrHost)
    {
        if (isPrimaryInput)
        {
            return BuildPrimaryInputWarningReason(category, subType);
        }

        if (category == DeviceCategory.Gpu)
        {
            return isPrimaryDisplay
                ? "This is your primary display adapter. Disabling it will likely cause your screen to go black or fall back to basic Windows display mode."
                : "Disabling a graphics adapter may interrupt display output or crash running GPU applications.";
        }

        if (category == DeviceCategory.Monitor && isPrimaryDisplay)
        {
            return "Disabling an active display monitor may cause you to lose visual output on that screen.";
        }

        if (isUsbRootOrHost)
        {
            return "Disabling a USB host controller or root hub may disconnect your keyboard, mouse, controllers, and other USB devices.";
        }

        if (category == DeviceCategory.Storage)
        {
            return "Disabling a storage drive or storage controller can cause data loss, system crashes, or prevent Windows from booting.";
        }

        if (category is DeviceCategory.Processor or DeviceCategory.System)
        {
            return "Disabling critical system hardware may cause immediate instability, a system crash, or failure to boot.";
        }

        return null;
    }

    private static bool IsMicrophoneAudioDevice(RawDeviceInfo raw)
    {
        // WASAPI endpoint instance IDs: {0.0.1.00000000} = eCapture (Microphone), {0.0.0.00000000} = eRender (Speakers)
        if (raw.InstanceId.Contains("{0.0.1.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (raw.InstanceId.Contains("{0.0.0.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string text = $"{raw.FriendlyName} {raw.BusReportedDesc} {raw.DeviceDesc}";
        if (text.Contains("Microphone", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Mic Array", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Line In", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("QuadCast", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("SoloCast", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Blue Yeti", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Wave:1", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Wave:3", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("AT2020", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("MV7", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("SM7", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("PodMic", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Seiren", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private const uint DISPLAY_DEVICE_PRIMARY_DEVICE = 0x00000004;

    private static (string? DeviceId, string? DeviceString) GetPrimaryDisplayAdapterHints()
    {
        try
        {
            uint devNum = 0;
            while (devNum < 32)
            {
                var dd = new DISPLAY_DEVICEW { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICEW>() };
                if (!EnumDisplayDevicesW(null, devNum, ref dd, 0))
                {
                    break;
                }

                if ((dd.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0)
                {
                    return (
                        string.IsNullOrWhiteSpace(dd.DeviceID) ? null : dd.DeviceID.Trim(),
                        string.IsNullOrWhiteSpace(dd.DeviceString) ? null : dd.DeviceString.Trim());
                }

                devNum++;
            }
        }
        catch
        {
            // Ignore display enumeration failures on headless sessions.
        }

        return (null, null);
    }

    private static bool MatchesPrimaryDisplayAdapter(
        RawDeviceInfo raw,
        string displayName,
        string? primaryDeviceId,
        string? primaryAdapterName)
    {
        if (!string.IsNullOrWhiteSpace(primaryDeviceId))
        {
            // DeviceID from EnumDisplayDevicesW is typically "PCI\VEN_XXXX&DEV_YYYY&SUBSYS_...&REV_..."
            if (raw.InstanceId.StartsWith(primaryDeviceId, StringComparison.OrdinalIgnoreCase) ||
                primaryDeviceId.StartsWith(raw.InstanceId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Also compare VEN_XXXX&DEV_YYYY prefix
            string? rawPci = ExtractPciVenDev(raw)?.Replace("PCI ", "", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(rawPci) &&
                primaryDeviceId.Contains(rawPci, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(primaryAdapterName) &&
            (displayName.Equals(primaryAdapterName, StringComparison.OrdinalIgnoreCase) ||
             (raw.DeviceDesc?.Equals(primaryAdapterName, StringComparison.OrdinalIgnoreCase) ?? false)))
        {
            return true;
        }

        return false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICEW
    {
        public uint cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevicesW(
        string? lpDevice,
        uint iDevNum,
        ref DISPLAY_DEVICEW lpDisplayDevice,
        uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(
        nint hDevice,
        uint uiCommand,
        ref RID_DEVICE_INFO pData,
        ref uint pcbSize);
}
