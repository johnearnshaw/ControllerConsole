using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace ControllerConsole.Native;

/// <summary>
/// Lightweight hidden top-level Win32 window that listens for Windows session shutdown,
/// restart, and sign-out notifications (WM_QUERYENDSESSION / WM_ENDSESSION) even when
/// Controller Console is hidden in the system tray, allowing armed gamepads to be
/// disabled cleanly before Windows finishes restarting.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SessionShutdownWatcher : IDisposable
{
    private const uint WM_QUERYENDSESSION = 0x0011;
    private const uint WM_ENDSESSION = 0x0016;
    private const uint WM_QUIT = 0x0012;

    private Thread? _thread;
    private uint _threadId;
    private nint _hwnd;
    private WndProcDelegate? _wndProc;
    private volatile bool _running;
    private bool _disposed;

    public event Action? SessionEnding;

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
            Name = "ControllerConsole.SessionShutdownWatcher"
        };
        _thread.Start();
    }

    private void MessageLoop()
    {
        _threadId = GetCurrentThreadId();
        string className = $"CC_SessionWatcher_{Guid.NewGuid():N}";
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

        // Top-level hidden window (NOT HWND_MESSAGE) so Windows broadcasts WM_QUERYENDSESSION / WM_ENDSESSION to us.
        _hwnd = CreateWindowExW(
            0, className, "ControllerConsoleSessionWatcher", 0,
            0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            UnregisterClassW(className, wc.hInstance);
            _running = false;
            return;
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
        if (msg == WM_QUERYENDSESSION)
        {
            try
            {
                ShutdownBlockReasonCreate(hWnd, "Disabling marked game controller(s)...");
                SessionEnding?.Invoke();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"SessionEnding handler error: {ex.Message}");
            }
            finally
            {
                try { ShutdownBlockReasonDestroy(hWnd); } catch { }
            }

            return new nint(1); // Allow Windows shutdown/restart to proceed immediately.
        }

        if (msg == WM_ENDSESSION && wParam != IntPtr.Zero)
        {
            try
            {
                SessionEnding?.Invoke();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"WM_ENDSESSION handler error: {ex.Message}");
            }
            return IntPtr.Zero;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        if (_threadId != 0)
        {
            PostThreadMessageW(_threadId, WM_QUIT, 0, 0);
        }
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

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShutdownBlockReasonCreate(nint hWnd, string pwszReason);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShutdownBlockReasonDestroy(nint hWnd);
}
