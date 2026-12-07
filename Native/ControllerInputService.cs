using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Tasks;

namespace ControllerConsole.Native;

public sealed record ControllerLiveState(
    string ApiSource,
    int SlotIndex,
    int PlayerNumber,
    bool IsConnected,
    string? VidPid,
    string? ProductName,
    double LeftStickX,
    double LeftStickY,
    double RightStickX,
    double RightStickY,
    double LeftTrigger,
    double RightTrigger,
    bool ButtonA,
    bool ButtonB,
    bool ButtonX,
    bool ButtonY,
    bool LeftBumper,
    bool RightBumper,
    bool LeftStickClick,
    bool RightStickClick,
    bool Start,
    bool Back,
    bool Guide,
    bool DPadUp,
    bool DPadDown,
    bool DPadLeft,
    bool DPadRight,
    uint RawButtonsMask,
    string? BatteryLevel,
    bool SupportsRumble)
{
    public static ControllerLiveState Empty(int playerNumber = 0) => new(
        ApiSource: "None",
        SlotIndex: -1,
        PlayerNumber: playerNumber,
        IsConnected: false,
        VidPid: null,
        ProductName: null,
        LeftStickX: 0, LeftStickY: 0,
        RightStickX: 0, RightStickY: 0,
        LeftTrigger: 0, RightTrigger: 0,
        ButtonA: false, ButtonB: false, ButtonX: false, ButtonY: false,
        LeftBumper: false, RightBumper: false,
        LeftStickClick: false, RightStickClick: false,
        Start: false, Back: false, Guide: false,
        DPadUp: false, DPadDown: false, DPadLeft: false, DPadRight: false,
        RawButtonsMask: 0,
        BatteryLevel: null,
        SupportsRumble: false);

    public bool HasAnyActivity =>
        ButtonA || ButtonB || ButtonX || ButtonY ||
        LeftBumper || RightBumper || LeftStickClick || RightStickClick ||
        Start || Back || Guide ||
        DPadUp || DPadDown || DPadLeft || DPadRight ||
        RawButtonsMask != 0 ||
        LeftTrigger > 0.08 || RightTrigger > 0.08 ||
        Math.Abs(LeftStickX) > 0.16 || Math.Abs(LeftStickY) > 0.16 ||
        Math.Abs(RightStickX) > 0.16 || Math.Abs(RightStickY) > 0.16;

    public IReadOnlyList<string> GetActiveInputLabels(ControllerStyle style)
    {
        var active = new List<string>();
        string labelA = style switch { ControllerStyle.PlayStation => "Cross", ControllerStyle.NintendoSwitch => "B", _ => "A" };
        string labelB = style switch { ControllerStyle.PlayStation => "Circle", ControllerStyle.NintendoSwitch => "A", _ => "B" };
        string labelX = style switch { ControllerStyle.PlayStation => "Square", ControllerStyle.NintendoSwitch => "Y", _ => "X" };
        string labelY = style switch { ControllerStyle.PlayStation => "Triangle", ControllerStyle.NintendoSwitch => "X", _ => "Y" };
        string labelLb = style == ControllerStyle.PlayStation ? "L1" : (style == ControllerStyle.NintendoSwitch ? "L" : "LB");
        string labelRb = style == ControllerStyle.PlayStation ? "R1" : (style == ControllerStyle.NintendoSwitch ? "R" : "RB");
        string labelLt = style == ControllerStyle.PlayStation ? "L2" : (style == ControllerStyle.NintendoSwitch ? "ZL" : "LT");
        string labelRt = style == ControllerStyle.PlayStation ? "R2" : (style == ControllerStyle.NintendoSwitch ? "ZR" : "RT");
        string labelBack = style == ControllerStyle.PlayStation ? "Create" : (style == ControllerStyle.NintendoSwitch ? "Minus" : "View");
        string labelStart = style == ControllerStyle.PlayStation ? "Options" : (style == ControllerStyle.NintendoSwitch ? "Plus" : "Menu");

        if (ButtonA) active.Add(labelA);
        if (ButtonB) active.Add(labelB);
        if (ButtonX) active.Add(labelX);
        if (ButtonY) active.Add(labelY);
        if (LeftBumper) active.Add(labelLb);
        if (RightBumper) active.Add(labelRb);
        if (LeftStickClick) active.Add(style == ControllerStyle.PlayStation ? "L3" : "LS");
        if (RightStickClick) active.Add(style == ControllerStyle.PlayStation ? "R3" : "RS");
        if (Back) active.Add(labelBack);
        if (Start) active.Add(labelStart);
        if (Guide) active.Add("Home");
        if (DPadUp) active.Add("D-Up");
        if (DPadDown) active.Add("D-Down");
        if (DPadLeft) active.Add("D-Left");
        if (DPadRight) active.Add("D-Right");
        if (LeftTrigger > 0.08) active.Add($"{labelLt} {(int)(LeftTrigger * 100)}%");
        if (RightTrigger > 0.08) active.Add($"{labelRt} {(int)(RightTrigger * 100)}%");

        // Extra raw buttons beyond standard 10 for flight sticks / wheels / arcade sticks
        if (ApiSource == "WinMM" && RawButtonsMask != 0 && active.Count == 0)
        {
            for (int b = 0; b < 32; b++)
            {
                if ((RawButtonsMask & (1u << b)) != 0)
                {
                    active.Add($"Btn {b + 1}");
                }
            }
        }

        return active;
    }
}

/// <summary>
/// Polls live game controller input via XInput (slots 0..3 with battery & rumble)
/// and WinMM multimedia joystick API (DirectInput / HID / PlayStation / Switch / Wheels / Flight Sticks).
/// </summary>
[SupportedOSPlatform("windows")]
public static class ControllerInputService
{
    private const uint ERROR_SUCCESS = 0;
    private const uint JOYERR_NOERROR = 0;
    private const uint JOY_RETURNALL = 0x000000FF;
    private const uint JOY_POVCENTERED = 65535;

    private const ushort XINPUT_GAMEPAD_DPAD_UP = 0x0001;
    private const ushort XINPUT_GAMEPAD_DPAD_DOWN = 0x0002;
    private const ushort XINPUT_GAMEPAD_DPAD_LEFT = 0x0004;
    private const ushort XINPUT_GAMEPAD_DPAD_RIGHT = 0x0008;
    private const ushort XINPUT_GAMEPAD_START = 0x0010;
    private const ushort XINPUT_GAMEPAD_BACK = 0x0020;
    private const ushort XINPUT_GAMEPAD_LEFT_THUMB = 0x0040;
    private const ushort XINPUT_GAMEPAD_RIGHT_THUMB = 0x0080;
    private const ushort XINPUT_GAMEPAD_LEFT_SHOULDER = 0x0100;
    private const ushort XINPUT_GAMEPAD_RIGHT_SHOULDER = 0x0200;
    private const ushort XINPUT_GAMEPAD_A = 0x1000;
    private const ushort XINPUT_GAMEPAD_B = 0x2000;
    private const ushort XINPUT_GAMEPAD_X = 0x4000;
    private const ushort XINPUT_GAMEPAD_Y = 0x8000;

    private const byte BATTERY_DEVTYPE_GAMEPAD = 0x00;
    private const byte BATTERY_TYPE_WIRED = 0x01;
    private const byte BATTERY_LEVEL_EMPTY = 0x00;
    private const byte BATTERY_LEVEL_LOW = 0x01;
    private const byte BATTERY_LEVEL_MEDIUM = 0x02;
    private const byte BATTERY_LEVEL_FULL = 0x03;

    private static readonly Dictionary<uint, JOYCAPSW> JoyCapsCache = [];
    private static int _xinputBackend = -1; // 0 = xinput1_4, 1 = xinput9_1_0, 2 = unavailable

    public static IReadOnlyList<ControllerLiveState> PollAllLiveControllers()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var results = new List<ControllerLiveState>();
        int xinputCount = 0;

        // 1. Poll XInput slots 0..3
        for (uint slot = 0; slot < 4; slot++)
        {
            if (!TryGetXInputState(slot, out var state))
            {
                continue;
            }

            xinputCount++;
            ushort buttons = state.Gamepad.wButtons;
            string? battery = TryGetXInputBattery(slot);

            results.Add(new ControllerLiveState(
                ApiSource: "XInput",
                SlotIndex: (int)slot,
                PlayerNumber: (int)slot + 1,
                IsConnected: true,
                VidPid: null,
                ProductName: $"XInput Controller #{slot + 1}",
                LeftStickX: NormalizeShort(state.Gamepad.sThumbLX, deadzone: 2400),
                LeftStickY: NormalizeShort(state.Gamepad.sThumbLY, deadzone: 2400),
                RightStickX: NormalizeShort(state.Gamepad.sThumbRX, deadzone: 2400),
                RightStickY: NormalizeShort(state.Gamepad.sThumbRY, deadzone: 2400),
                LeftTrigger: state.Gamepad.bLeftTrigger / 255.0,
                RightTrigger: state.Gamepad.bRightTrigger / 255.0,
                ButtonA: (buttons & XINPUT_GAMEPAD_A) != 0,
                ButtonB: (buttons & XINPUT_GAMEPAD_B) != 0,
                ButtonX: (buttons & XINPUT_GAMEPAD_X) != 0,
                ButtonY: (buttons & XINPUT_GAMEPAD_Y) != 0,
                LeftBumper: (buttons & XINPUT_GAMEPAD_LEFT_SHOULDER) != 0,
                RightBumper: (buttons & XINPUT_GAMEPAD_RIGHT_SHOULDER) != 0,
                LeftStickClick: (buttons & XINPUT_GAMEPAD_LEFT_THUMB) != 0,
                RightStickClick: (buttons & XINPUT_GAMEPAD_RIGHT_THUMB) != 0,
                Start: (buttons & XINPUT_GAMEPAD_START) != 0,
                Back: (buttons & XINPUT_GAMEPAD_BACK) != 0,
                Guide: false,
                DPadUp: (buttons & XINPUT_GAMEPAD_DPAD_UP) != 0,
                DPadDown: (buttons & XINPUT_GAMEPAD_DPAD_DOWN) != 0,
                DPadLeft: (buttons & XINPUT_GAMEPAD_DPAD_LEFT) != 0,
                DPadRight: (buttons & XINPUT_GAMEPAD_DPAD_RIGHT) != 0,
                RawButtonsMask: buttons,
                BatteryLevel: battery,
                SupportsRumble: true));
        }

        // 2. Poll WinMM Joysticks (for PlayStation, Switch, HID gamepads, Wheels, Flight Sticks, Arcade Sticks)
        uint numDevs = Math.Min(joyGetNumDevs(), 16u);
        int skippedXInputMirrors = 0;

        for (uint joyId = 0; joyId < numDevs; joyId++)
        {
            var info = new JOYINFOEX
            {
                dwSize = (uint)Marshal.SizeOf<JOYINFOEX>(),
                dwFlags = JOY_RETURNALL
            };

            if (joyGetPosEx(joyId, ref info) != JOYERR_NOERROR)
            {
                JoyCapsCache.Remove(joyId);
                continue;
            }

            if (!JoyCapsCache.TryGetValue(joyId, out var caps))
            {
                caps = new JOYCAPSW();
                if (joyGetDevCapsW(joyId, ref caps, (uint)Marshal.SizeOf<JOYCAPSW>()) == JOYERR_NOERROR)
                {
                    JoyCapsCache[joyId] = caps;
                }
            }

            string vidPid = $"VID_{caps.wMid:X4}&PID_{caps.wPid:X4}";
            bool isLikelyXInputMirror = caps.wMid == 0x045E && xinputCount > skippedXInputMirrors;
            if (isLikelyXInputMirror)
            {
                // Enrich the matching XInput slot with the exact VID/PID from JOYCAPS instead of duplicating it!
                var targetXInput = results.FirstOrDefault(r => r.ApiSource == "XInput" && r.VidPid is null);
                if (targetXInput is not null)
                {
                    int idx = results.IndexOf(targetXInput);
                    results[idx] = targetXInput with { VidPid = vidPid };
                }
                skippedXInputMirrors++;
                continue;
            }

            double lx = NormalizeAxis(info.dwXpos, caps.wXmin, caps.wXmax, invert: false);
            double ly = NormalizeAxis(info.dwYpos, caps.wYmin, caps.wYmax, invert: true);
            double rx = NormalizeAxis(info.dwZpos, caps.wZmin, caps.wZmax, invert: false);
            double ry = NormalizeAxis(info.dwRpos, caps.wRmin, caps.wRmax, invert: true);

            // Detect common DualShock/DualSense vs generic HID axis mappings
            bool isSony = caps.wMid == 0x054C;
            double lt = 0;
            double rt = 0;
            if (isSony)
            {
                // DualShock 4 / DualSense over WinMM: Z = RX, R = RY, U = L2, V = R2
                lt = NormalizeTrigger(info.dwUpos, caps.wUmin, caps.wUmax);
                rt = NormalizeTrigger(info.dwVpos, caps.wVmin, caps.wVmax);
            }
            else if ((caps.wCaps & 0x0004) != 0) // JOYCAPS_HASU
            {
                lt = NormalizeTrigger(info.dwUpos, caps.wUmin, caps.wUmax);
                rt = NormalizeTrigger(info.dwVpos, caps.wVmin, caps.wVmax);
            }

            uint b = info.dwButtons;
            bool btnA, btnB, btnX, btnY, lb, rb, ls, rs, back, start, guide;
            if (isSony)
            {
                // Sony HID button order: 0=Square, 1=Cross, 2=Circle, 3=Triangle, 4=L1, 5=R1, 6=L2, 7=R2, 8=Create, 9=Options, 10=L3, 11=R3, 12=PS
                btnX = (b & (1u << 0)) != 0;
                btnA = (b & (1u << 1)) != 0;
                btnB = (b & (1u << 2)) != 0;
                btnY = (b & (1u << 3)) != 0;
                lb = (b & (1u << 4)) != 0;
                rb = (b & (1u << 5)) != 0;
                if ((b & (1u << 6)) != 0 && lt < 0.2) lt = 1.0;
                if ((b & (1u << 7)) != 0 && rt < 0.2) rt = 1.0;
                back = (b & (1u << 8)) != 0;
                start = (b & (1u << 9)) != 0;
                ls = (b & (1u << 10)) != 0;
                rs = (b & (1u << 11)) != 0;
                guide = (b & (1u << 12)) != 0;
            }
            else
            {
                btnA = (b & (1u << 0)) != 0;
                btnB = (b & (1u << 1)) != 0;
                btnX = (b & (1u << 2)) != 0;
                btnY = (b & (1u << 3)) != 0;
                lb = (b & (1u << 4)) != 0;
                rb = (b & (1u << 5)) != 0;
                back = (b & (1u << 6)) != 0;
                start = (b & (1u << 7)) != 0;
                ls = (b & (1u << 8)) != 0;
                rs = (b & (1u << 9)) != 0;
                guide = (b & (1u << 10)) != 0;
            }

            DecodePov(info.dwPOV, out bool dUp, out bool dDown, out bool dLeft, out bool dRight);

            results.Add(new ControllerLiveState(
                ApiSource: "WinMM",
                SlotIndex: (int)joyId,
                PlayerNumber: results.Count + 1,
                IsConnected: true,
                VidPid: vidPid,
                ProductName: string.IsNullOrWhiteSpace(caps.szPname) ? $"HID Controller #{joyId + 1}" : caps.szPname.Trim(),
                LeftStickX: lx,
                LeftStickY: ly,
                RightStickX: rx,
                RightStickY: ry,
                LeftTrigger: lt,
                RightTrigger: rt,
                ButtonA: btnA,
                ButtonB: btnB,
                ButtonX: btnX,
                ButtonY: btnY,
                LeftBumper: lb,
                RightBumper: rb,
                LeftStickClick: ls,
                RightStickClick: rs,
                Start: start,
                Back: back,
                Guide: guide,
                DPadUp: dUp,
                DPadDown: dDown,
                DPadLeft: dLeft,
                DPadRight: dRight,
                RawButtonsMask: b,
                BatteryLevel: null,
                SupportsRumble: false));
        }

        return results;
    }

    /// <summary>
    /// Matches live polled slots (XInput + WinMM) to connected &amp; enabled PnP ControllerDevice entries.
    /// </summary>
    public static Dictionary<string, ControllerLiveState> CorrelateLiveStates(
        IReadOnlyList<ControllerDevice> controllers,
        IReadOnlyList<ControllerLiveState> liveSlots)
    {
        var map = new Dictionary<string, ControllerLiveState>(StringComparer.OrdinalIgnoreCase);
        var activeControllers = controllers.Where(c => c.IsConnected && c.IsEnabled).ToList();
        var unusedSlots = new List<ControllerLiveState>(liveSlots);

        // Pass 1: Match by exact VID/PID
        foreach (var ctrl in activeControllers)
        {
            if (string.IsNullOrWhiteSpace(ctrl.HardwareTag)) continue;
            var match = unusedSlots.FirstOrDefault(s =>
                !string.IsNullOrWhiteSpace(s.VidPid) &&
                string.Equals(s.VidPid, ctrl.HardwareTag, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                map[ctrl.Id] = match;
                unusedSlots.Remove(match);
            }
        }

        // Pass 2: Match XInput slots to Xbox-style / XInput controllers
        foreach (var ctrl in activeControllers)
        {
            if (map.ContainsKey(ctrl.Id)) continue;
            bool isXboxLike = ctrl.Style == ControllerStyle.Xbox ||
                              ctrl.DriverName.Contains("xusb", StringComparison.OrdinalIgnoreCase) ||
                              ctrl.DriverName.Contains("xbox", StringComparison.OrdinalIgnoreCase) ||
                              ctrl.DriverName.Contains("xinput", StringComparison.OrdinalIgnoreCase);
            if (!isXboxLike) continue;

            var xSlot = unusedSlots.FirstOrDefault(s => s.ApiSource == "XInput");
            if (xSlot is not null)
            {
                map[ctrl.Id] = xSlot;
                unusedSlots.Remove(xSlot);
            }
        }

        // Pass 3: Match remaining slots sequentially to remaining active controllers
        foreach (var ctrl in activeControllers)
        {
            if (map.ContainsKey(ctrl.Id)) continue;
            if (unusedSlots.Count == 0) break;
            map[ctrl.Id] = unusedSlots[0];
            unusedSlots.RemoveAt(0);
        }

        return map;
    }

    public static async Task TriggerRumblePulseAsync(int xinputSlot, ushort lowFreq = 36000, ushort highFreq = 48000, int durationMs = 320)
    {
        if (!OperatingSystem.IsWindows() || xinputSlot is < 0 or > 3)
        {
            return;
        }

        var vib = new XINPUT_VIBRATION { wLeftMotorSpeed = lowFreq, wRightMotorSpeed = highFreq };
        TrySetXInputVibration((uint)xinputSlot, ref vib);
        await Task.Delay(durationMs);
        vib = new XINPUT_VIBRATION { wLeftMotorSpeed = 0, wRightMotorSpeed = 0 };
        TrySetXInputVibration((uint)xinputSlot, ref vib);
    }

    private static double NormalizeShort(short value, int deadzone)
    {
        if (Math.Abs((int)value) < deadzone) return 0.0;
        return Math.Clamp(value / 32767.0, -1.0, 1.0);
    }

    private static double NormalizeAxis(uint value, uint min, uint max, bool invert)
    {
        if (max <= min)
        {
            min = 0;
            max = 65535;
        }

        double norm = ((value - (double)min) / (max - (double)min)) * 2.0 - 1.0;
        if (invert) norm = -norm;
        if (Math.Abs(norm) < 0.07) return 0.0;
        return Math.Clamp(norm, -1.0, 1.0);
    }

    private static double NormalizeTrigger(uint value, uint min, uint max)
    {
        if (max <= min)
        {
            min = 0;
            max = 65535;
        }

        double norm = (value - (double)min) / (max - (double)min);
        return Math.Clamp(norm, 0.0, 1.0);
    }

    private static void DecodePov(uint pov, out bool up, out bool down, out bool left, out bool right)
    {
        up = down = left = right = false;
        if (pov >= JOY_POVCENTERED || pov > 36000) return;

        double deg = pov / 100.0;
        up = deg >= 315 || deg <= 45;
        right = deg >= 45 && deg <= 135;
        down = deg >= 135 && deg <= 225;
        left = deg >= 225 && deg <= 315;
    }

    private static bool TryGetXInputState(uint slot, out XINPUT_STATE state)
    {
        state = default;
        if (_xinputBackend == 2) return false;

        if (_xinputBackend is -1 or 0)
        {
            try
            {
                uint res = XInputGetState_14(slot, out state);
                _xinputBackend = 0;
                return res == ERROR_SUCCESS;
            }
            catch (DllNotFoundException)
            {
                _xinputBackend = 1;
            }
            catch (EntryPointNotFoundException)
            {
                _xinputBackend = 1;
            }
        }

        if (_xinputBackend == 1)
        {
            try
            {
                return XInputGetState_910(slot, out state) == ERROR_SUCCESS;
            }
            catch
            {
                _xinputBackend = 2;
            }
        }

        return false;
    }

    private static string? TryGetXInputBattery(uint slot)
    {
        if (_xinputBackend != 0) return null;
        try
        {
            if (XInputGetBatteryInformation_14(slot, BATTERY_DEVTYPE_GAMEPAD, out var bat) == ERROR_SUCCESS)
            {
                if (bat.BatteryType == BATTERY_TYPE_WIRED) return "Wired";
                return bat.BatteryLevel switch
                {
                    BATTERY_LEVEL_FULL => "Full",
                    BATTERY_LEVEL_MEDIUM => "Medium",
                    BATTERY_LEVEL_LOW => "Low",
                    BATTERY_LEVEL_EMPTY => "Empty",
                    _ => null
                };
            }
        }
        catch
        {
            // Optional battery API
        }

        return null;
    }

    private static void TrySetXInputVibration(uint slot, ref XINPUT_VIBRATION vibration)
    {
        try
        {
            if (_xinputBackend is -1 or 0)
            {
                XInputSetState_14(slot, ref vibration);
            }
            else if (_xinputBackend == 1)
            {
                XInputSetState_910(slot, ref vibration);
            }
        }
        catch
        {
            // Ignore vibration failures
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_VIBRATION
    {
        public ushort wLeftMotorSpeed;
        public ushort wRightMotorSpeed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_BATTERY_INFORMATION
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOYINFOEX
    {
        public uint dwSize;
        public uint dwFlags;
        public uint dwXpos;
        public uint dwYpos;
        public uint dwZpos;
        public uint dwRpos;
        public uint dwUpos;
        public uint dwVpos;
        public uint dwButtons;
        public uint dwButtonNumber;
        public uint dwPOV;
        public uint dwReserved1;
        public uint dwReserved2;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct JOYCAPSW
    {
        public ushort wMid;
        public ushort wPid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public uint wXmin;
        public uint wXmax;
        public uint wYmin;
        public uint wYmax;
        public uint wZmin;
        public uint wZmax;
        public uint wNumButtons;
        public uint wPeriodMin;
        public uint wPeriodMax;
        public uint wRmin;
        public uint wRmax;
        public uint wUmin;
        public uint wUmax;
        public uint wVmin;
        public uint wVmax;
        public uint wCaps;
        public uint wMaxAxes;
        public uint wNumAxes;
        public uint wMaxButtons;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szRegKey;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szOEMVxD;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState_14(uint dwUserIndex, out XINPUT_STATE pState);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputSetState")]
    private static extern uint XInputSetState_14(uint dwUserIndex, ref XINPUT_VIBRATION pVibration);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetBatteryInformation")]
    private static extern uint XInputGetBatteryInformation_14(uint dwUserIndex, byte devType, out XINPUT_BATTERY_INFORMATION pBatteryInformation);

    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState_910(uint dwUserIndex, out XINPUT_STATE pState);

    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputSetState")]
    private static extern uint XInputSetState_910(uint dwUserIndex, ref XINPUT_VIBRATION pVibration);

    [DllImport("winmm.dll")]
    private static extern uint joyGetNumDevs();

    [DllImport("winmm.dll")]
    private static extern uint joyGetPosEx(uint uJoyID, ref JOYINFOEX pji);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern uint joyGetDevCapsW(uint uJoyID, ref JOYCAPSW pjc, uint cbjc);
}
