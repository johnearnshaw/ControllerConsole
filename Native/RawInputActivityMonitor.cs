using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ControllerConsole.Native;

public sealed record RawInputLiveActivity(
    string? HardwareTag,
    string Kind,
    DateTime LastEventUtc,
    bool PrimaryDown,
    bool SecondaryDown,
    double AimX,
    double AimY,
    bool HasAbsoluteAim,
    long EventCount,
    bool MiddleDown = false,
    int WheelDelta = 0,
    string? LastHidSummary = null);

/// <summary>
/// Lightweight background Raw Input listener (HWND_MESSAGE) that detects live triggers,
/// mouse/pointer/air-mouse clicks &amp; scroll, light-gun shots/aim coordinates, keyboard &amp; macro-pad
/// keystrokes, stylus/pen/touchpad/touchscreen digitizer contact, 3D multi-axis controllers,
/// and Consumer/HID reports (smart rings, Bluetooth presenters, remotes, and IoT HID buttons)
/// while the Controller Console window is open.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RawInputActivityMonitor : IDisposable
{
    private const uint WM_INPUT = 0x00FF;
    private const uint WM_QUIT = 0x0012;
    private const uint RIM_TYPEMOUSE = 0;
    private const uint RIM_TYPEKEYBOARD = 1;
    private const uint RIM_TYPEHID = 2;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const uint RIDI_DEVICENAME = 0x20000007;
    private const uint RIDI_DEVICEINFO = 0x2000000B;
    private const ushort MOUSE_MOVE_ABSOLUTE = 0x0001;
    private const ushort RI_MOUSE_LEFT_BUTTON_DOWN = 0x0001;
    private const ushort RI_MOUSE_LEFT_BUTTON_UP = 0x0002;
    private const ushort RI_MOUSE_RIGHT_BUTTON_DOWN = 0x0004;
    private const ushort RI_MOUSE_RIGHT_BUTTON_UP = 0x0008;
    private const ushort RI_MOUSE_MIDDLE_BUTTON_DOWN = 0x0010;
    private const ushort RI_MOUSE_MIDDLE_BUTTON_UP = 0x0020;
    private const ushort RI_MOUSE_WHEEL = 0x0400;
    private const ushort RI_MOUSE_HWHEEL = 0x0800;

    private static readonly nint HWND_MESSAGE = new(-3);

    // Matches both USB (VID_XXXX&PID_YYYY) and Bluetooth/BLE (VID&02XXXX_PID&YYYY or VID_XXXX...PID_YYYY)
    private static readonly Regex VidPidRegex = new(
        @"VID(?:_|&0[0-9A-Fa-f])(?<vid>[0-9A-Fa-f]{4}).*?PID[_&](?<pid>[0-9A-Fa-f]{4})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BtAddressRegex = new(
        @"(?:DEV_|&)(?<mac>[0-9A-Fa-f]{12})(?:[#_\\]|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private sealed record HandleIdentity(string[] Keys, ushort UsagePage, ushort Usage);

    private readonly ConcurrentDictionary<nint, HandleIdentity?> _handleIdentities = new();
    private readonly ConcurrentDictionary<string, RawInputLiveActivity> _activityByKey = new(StringComparer.OrdinalIgnoreCase);

    private Thread? _thread;
    private uint _threadId;
    private nint _hwnd;
    private WndProcDelegate? _wndProc;
    private volatile bool _running;
    private bool _disposed;

    public void Start()
    {
        if (_disposed || _running || !OperatingSystem.IsWindows())
        {
            return;
        }

        _running = true;
        _thread = new Thread(MessageLoop)
        {
            IsBackground = true,
            Name = "ControllerConsole.RawInputMonitor"
        };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        if (_threadId != 0)
        {
            PostThreadMessageW(_threadId, WM_QUIT, 0, 0);
        }
    }

    public RawInputLiveActivity? GetActivityForDevice(string? hardwareTag)
    {
        if (string.IsNullOrWhiteSpace(hardwareTag))
        {
            return null;
        }

        return _activityByKey.TryGetValue(hardwareTag, out var act) ? act : null;
    }

    /// <summary>
    /// Resolves live Raw Input / HID / BLE activity for a device by matching its VID/PID hardware tag
    /// or its Bluetooth MAC / device instance identifier (supports multi-collection BLE pointers,
    /// styluses, smart rings, and IoT HID devices).
    /// </summary>
    public RawInputLiveActivity? GetActivityForDevice(ControllerDevice device)
    {
        if (!string.IsNullOrWhiteSpace(device.HardwareTag) &&
            _activityByKey.TryGetValue(device.HardwareTag, out var byTag))
        {
            return byTag;
        }

        // Fallback: match Bluetooth/BLE MAC address embedded in InstanceId (e.g., BTHLEDEVICE\...DEV_AABBCCDDEEFF)
        var macMatch = BtAddressRegex.Match(device.Id);
        if (macMatch.Success)
        {
            string macKey = $"BT_{macMatch.Groups["mac"].Value.ToUpperInvariant()}";
            if (_activityByKey.TryGetValue(macKey, out var byMac))
            {
                return byMac;
            }
        }

        // Fallback: check HardwareIds for normalized VID/PID
        foreach (string hwid in device.HardwareIds)
        {
            var m = VidPidRegex.Match(hwid);
            if (m.Success)
            {
                string key = $"VID_{m.Groups["vid"].Value.ToUpperInvariant()}&PID_{m.Groups["pid"].Value.ToUpperInvariant()}";
                if (_activityByKey.TryGetValue(key, out var byHwId))
                {
                    return byHwId;
                }
            }
        }

        return null;
    }

    public bool IsRecentlyActive(string? hardwareTag, int withinMs = 450)
    {
        var act = GetActivityForDevice(hardwareTag);
        return act is not null && (DateTime.UtcNow - act.LastEventUtc).TotalMilliseconds <= withinMs;
    }

    public bool IsRecentlyActive(ControllerDevice device, int withinMs = 550)
    {
        var act = GetActivityForDevice(device);
        return act is not null && (DateTime.UtcNow - act.LastEventUtc).TotalMilliseconds <= withinMs;
    }

    private void MessageLoop()
    {
        _threadId = GetCurrentThreadId();
        string className = $"CC_RawInput_{Guid.NewGuid():N}";
        _wndProc = WindowProc;

        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandleW(null),
            lpszClassName = className
        };

        if (RegisterClassExW(ref wc) == 0)
        {
            _running = false;
            return;
        }

        _hwnd = CreateWindowExW(0, className, string.Empty, 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
        {
            UnregisterClassW(className, wc.hInstance);
            _running = false;
            return;
        }

        // Register each usage group individually so an unsupported optional usage page on a given
        // Windows build never prevents core Mouse/Keyboard/Stylus/Touch/Consumer registration.
        (ushort Page, ushort Usage)[] usages =
        [
            (0x01, 0x02), // Mouse / Light Guns / Trackballs / Spinners / Air Mice
            (0x01, 0x01), // Pointer (Bluetooth Pointers / Presenters)
            (0x01, 0x06), // Keyboards / Macro Pads / Wireless Presenters
            (0x01, 0x08), // Multi-axis Controller (3Dconnexion SpaceMouse / Dials)
            (0x0D, 0x01), // Digitizer
            (0x0D, 0x02), // Pen / Stylus (Wacom, Surface Pen, Huion, XP-Pen, BT Styluses)
            (0x0D, 0x04), // Touch Screen
            (0x0D, 0x05), // Precision Touchpad
            (0x0C, 0x01), // Consumer Control (Smart Rings, Presenters, BLE Remotes, Media Dials, IoT HID)
        ];

        uint ridSize = (uint)Marshal.SizeOf<RAWINPUTDEVICE>();
        foreach (var (page, usage) in usages)
        {
            var single = new[]
            {
                new RAWINPUTDEVICE
                {
                    usUsagePage = page,
                    usUsage = usage,
                    dwFlags = RIDEV_INPUTSINK,
                    hwndTarget = _hwnd
                }
            };
            RegisterRawInputDevices(single, 1, ridSize);
        }

        try
        {
            while (_running && GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        finally
        {
            if (_hwnd != IntPtr.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }

            UnregisterClassW(className, wc.hInstance);
            _threadId = 0;
            _running = false;
        }
    }

    private nint WindowProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_INPUT)
        {
            ProcessRawInput(lParam);
            return IntPtr.Zero;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ProcessRawInput(nint hRawInput)
    {
        uint size = 0;
        uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        if (GetRawInputData(hRawInput, RID_INPUT, IntPtr.Zero, ref size, headerSize) != 0 || size == 0 || size > 8192)
        {
            return;
        }

        nint buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(hRawInput, RID_INPUT, buffer, ref size, headerSize) != size)
            {
                return;
            }

            var header = Marshal.PtrToStructure<RAWINPUTHEADER>(buffer);
            if (header.hDevice == IntPtr.Zero)
            {
                return;
            }

            var identity = _handleIdentities.GetOrAdd(header.hDevice, ResolveHandleIdentity);
            if (identity is null || identity.Keys.Length == 0)
            {
                return;
            }

            DateTime now = DateTime.UtcNow;

            if (header.dwType == RIM_TYPEMOUSE)
            {
                var mouse = Marshal.PtrToStructure<RAWMOUSE>(IntPtr.Add(buffer, (int)headerSize));
                bool isAbs = (mouse.usFlags & MOUSE_MOVE_ABSOLUTE) != 0;
                double aimX = isAbs ? Math.Clamp(mouse.lLastX / 65535.0, 0.0, 1.0) : 0.5;
                double aimY = isAbs ? Math.Clamp(mouse.lLastY / 65535.0, 0.0, 1.0) : 0.5;
                int wheel = ((mouse.usButtonFlags & (RI_MOUSE_WHEEL | RI_MOUSE_HWHEEL)) != 0)
                    ? unchecked((short)mouse.usButtonData)
                    : 0;

                foreach (string key in identity.Keys)
                {
                    _activityByKey.AddOrUpdate(
                        key,
                        _ => new RawInputLiveActivity(
                            key, "Mouse", now,
                            PrimaryDown: (mouse.usButtonFlags & RI_MOUSE_LEFT_BUTTON_DOWN) != 0,
                            SecondaryDown: (mouse.usButtonFlags & RI_MOUSE_RIGHT_BUTTON_DOWN) != 0,
                            AimX: aimX, AimY: aimY, HasAbsoluteAim: isAbs, EventCount: 1,
                            MiddleDown: (mouse.usButtonFlags & RI_MOUSE_MIDDLE_BUTTON_DOWN) != 0,
                            WheelDelta: wheel),
                        (_, prev) =>
                        {
                            bool pDown = prev.PrimaryDown;
                            bool sDown = prev.SecondaryDown;
                            bool mDown = prev.MiddleDown;
                            if ((mouse.usButtonFlags & RI_MOUSE_LEFT_BUTTON_DOWN) != 0) pDown = true;
                            if ((mouse.usButtonFlags & RI_MOUSE_LEFT_BUTTON_UP) != 0) pDown = false;
                            if ((mouse.usButtonFlags & RI_MOUSE_RIGHT_BUTTON_DOWN) != 0) sDown = true;
                            if ((mouse.usButtonFlags & RI_MOUSE_RIGHT_BUTTON_UP) != 0) sDown = false;
                            if ((mouse.usButtonFlags & RI_MOUSE_MIDDLE_BUTTON_DOWN) != 0) mDown = true;
                            if ((mouse.usButtonFlags & RI_MOUSE_MIDDLE_BUTTON_UP) != 0) mDown = false;

                            double nextX = isAbs ? aimX : Math.Clamp(prev.AimX + mouse.lLastX * 0.0025, 0.08, 0.92);
                            double nextY = isAbs ? aimY : Math.Clamp(prev.AimY + mouse.lLastY * 0.0025, 0.08, 0.92);

                            return prev with
                            {
                                LastEventUtc = now,
                                PrimaryDown = pDown,
                                SecondaryDown = sDown,
                                MiddleDown = mDown,
                                WheelDelta = wheel != 0 ? wheel : prev.WheelDelta,
                                AimX = nextX,
                                AimY = nextY,
                                HasAbsoluteAim = prev.HasAbsoluteAim || isAbs,
                                EventCount = prev.EventCount + 1
                            };
                        });
                }
            }
            else if (header.dwType == RIM_TYPEKEYBOARD)
            {
                foreach (string key in identity.Keys)
                {
                    _activityByKey.AddOrUpdate(
                        key,
                        _ => new RawInputLiveActivity(key, "Keyboard", now, true, false, 0.5, 0.5, false, 1),
                        (_, prev) => prev with { LastEventUtc = now, PrimaryDown = true, EventCount = prev.EventCount + 1 });
                }
            }
            else if (header.dwType == RIM_TYPEHID && size >= headerSize + 8)
            {
                uint hidSize = (uint)Marshal.ReadInt32(buffer, (int)headerSize);
                uint hidCount = (uint)Marshal.ReadInt32(buffer, (int)headerSize + 4);
                int dataOffset = (int)headerSize + 8;
                int availBytes = Math.Min((int)size - dataOffset, (int)Math.Min(hidSize * Math.Max(1u, hidCount), 32u));

                bool hasNonZeroPayload = false;
                bool tipOrPrimary = false;
                bool barrelOrSecondary = false;
                double? parsedX = null;
                double? parsedY = null;
                string? hexSummary = null;

                if (availBytes > 0)
                {
                    var report = new byte[availBytes];
                    Marshal.Copy(IntPtr.Add(buffer, dataOffset), report, 0, availBytes);

                    // Skip Report ID (byte 0) when checking for active button/gesture bits
                    int payloadStart = availBytes > 1 ? 1 : 0;
                    for (int i = payloadStart; i < availBytes; i++)
                    {
                        if (report[i] != 0)
                        {
                            hasNonZeroPayload = true;
                            break;
                        }
                    }

                    // For Digitizer / Pen / Touch (Usage Page 0x0D), byte 1 typically holds Tip Switch (bit 0) & Barrel/InRange bits
                    if (identity.UsagePage == 0x0D && availBytes >= 2)
                    {
                        byte flags = report[1];
                        tipOrPrimary = (flags & 0x01) != 0;
                        barrelOrSecondary = (flags & 0x02) != 0;

                        // Extract coarse 16-bit X/Y coordinates when standard digitizer report layout is present
                        if (availBytes >= 6)
                        {
                            ushort rawX = (ushort)(report[2] | (report[3] << 8));
                            ushort rawY = (ushort)(report[4] | (report[5] << 8));
                            if (rawX > 0 || rawY > 0)
                            {
                                parsedX = Math.Clamp(rawX / 32767.0, 0.05, 0.95);
                                parsedY = Math.Clamp(rawY / 32767.0, 0.05, 0.95);
                            }
                        }
                    }
                    else
                    {
                        // Consumer Control / Smart Ring / Presenter / Multi-axis HID: non-zero payload means active press/motion
                        tipOrPrimary = hasNonZeroPayload;
                    }

                    int showLen = Math.Min(availBytes, 5);
                    var sb = new StringBuilder(showLen * 3);
                    for (int i = 0; i < showLen; i++)
                    {
                        if (i > 0) sb.Append(' ');
                        sb.Append(report[i].ToString("X2"));
                    }
                    hexSummary = sb.ToString();
                }

                string kind = identity.UsagePage switch
                {
                    0x0D when identity.Usage == 0x02 => "Stylus",
                    0x0D when identity.Usage == 0x05 => "Touchpad",
                    0x0D => "Touch",
                    0x0C => "ConsumerHID",
                    0x01 when identity.Usage == 0x08 => "MultiAxis",
                    _ => "HID"
                };

                foreach (string key in identity.Keys)
                {
                    _activityByKey.AddOrUpdate(
                        key,
                        _ => new RawInputLiveActivity(
                            key, kind, now,
                            PrimaryDown: tipOrPrimary,
                            SecondaryDown: barrelOrSecondary,
                            AimX: parsedX ?? 0.5,
                            AimY: parsedY ?? 0.5,
                            HasAbsoluteAim: parsedX.HasValue,
                            EventCount: 1,
                            LastHidSummary: hexSummary),
                        (_, prev) => prev with
                        {
                            Kind = kind,
                            LastEventUtc = now,
                            PrimaryDown = tipOrPrimary,
                            SecondaryDown = barrelOrSecondary,
                            AimX = parsedX ?? prev.AimX,
                            AimY = parsedY ?? prev.AimY,
                            HasAbsoluteAim = prev.HasAbsoluteAim || parsedX.HasValue,
                            EventCount = prev.EventCount + 1,
                            LastHidSummary = hexSummary ?? prev.LastHidSummary
                        });
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static HandleIdentity? ResolveHandleIdentity(nint hDevice)
    {
        uint chars = 0;
        GetRawInputDeviceInfoW(hDevice, RIDI_DEVICENAME, IntPtr.Zero, ref chars);
        if (chars == 0) return null;

        string path;
        nint buf = Marshal.AllocHGlobal((int)(chars * 2));
        try
        {
            if (GetRawInputDeviceInfoW(hDevice, RIDI_DEVICENAME, buf, ref chars) == unchecked((uint)-1))
            {
                return null;
            }

            path = Marshal.PtrToStringUni(buf)?.TrimEnd('\0') ?? string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }

        var keys = new List<string>(2);
        var match = VidPidRegex.Match(path);
        if (match.Success)
        {
            keys.Add($"VID_{match.Groups["vid"].Value.ToUpperInvariant()}&PID_{match.Groups["pid"].Value.ToUpperInvariant()}");
        }

        var macMatch = BtAddressRegex.Match(path);
        if (macMatch.Success)
        {
            keys.Add($"BT_{macMatch.Groups["mac"].Value.ToUpperInvariant()}");
        }

        if (keys.Count == 0)
        {
            return null;
        }

        ushort usagePage = 0;
        ushort usage = 0;
        uint infoSize = (uint)Marshal.SizeOf<RID_DEVICE_INFO>();
        var info = new RID_DEVICE_INFO { cbSize = infoSize };
        if (GetRawInputDeviceInfoW(hDevice, RIDI_DEVICEINFO, ref info, ref infoSize) != unchecked((uint)-1) &&
            info.dwType == RIM_TYPEHID)
        {
            usagePage = info.hid.usUsagePage;
            usage = info.hid.usUsage;
        }

        return new HandleIdentity([.. keys], usagePage, usage);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public nint hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public nint hDevice;
        public nint wParam;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct RAWMOUSE
    {
        [FieldOffset(0)] public ushort usFlags;
        [FieldOffset(4)] public ushort usButtonFlags;
        [FieldOffset(6)] public ushort usButtonData;
        [FieldOffset(8)] public uint ulRawButtons;
        [FieldOffset(12)] public int lLastX;
        [FieldOffset(16)] public int lLastY;
        [FieldOffset(20)] public uint ulExtraInformation;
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
        [FieldOffset(8)] public RID_DEVICE_INFO_HID hid;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW(string lpClassName, nint hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint idThread, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(nint hRawInput, uint uiCommand, nint pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(nint hDevice, uint uiCommand, nint pData, ref uint pcbSize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(nint hDevice, uint uiCommand, ref RID_DEVICE_INFO pData, ref uint pcbSize);
}
