using Avalonia;
using ControllerConsole.Native;
using System;
using System.Linq;
using System.Threading;

namespace ControllerConsole;

internal static class Program
{
    internal const string ShowWindowEventName = @"Local\ControllerConsole_ShowWindow_v1";
    private const string SingleInstanceMutexName = @"Local\ControllerConsole_SingleInstance_v1";

    internal static bool StartWithWindowVisible { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        // Elevated one-shot CLI helper mode: --set-device <enable|disable> <deviceInstanceId>
        if (args.Length >= 3 && string.Equals(args[0], "--set-device", StringComparison.OrdinalIgnoreCase))
        {
            if (!OperatingSystem.IsWindows())
            {
                return 1;
            }

            bool enable = string.Equals(args[1], "enable", StringComparison.OrdinalIgnoreCase);
            string deviceId = args[2];
            var result = WindowsDeviceApi.SetDeviceEnabled(deviceId, enable);
            if (!result.Success)
            {
                return 1;
            }

            return result.RequiresRestart ? 2 : 0;
        }

        StartWithWindowVisible = args.Any(a => string.Equals(a, "--show", StringComparison.OrdinalIgnoreCase));

        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            // Signal the running tray instance to bring its dialog to the foreground.
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    if (EventWaitHandle.TryOpenExisting(ShowWindowEventName, out var showEvent))
                    {
                        using (showEvent)
                        {
                            showEvent.Set();
                        }
                    }
                }
                catch
                {
                    // Ignore cross-privilege signaling errors if the running instance is elevated.
                }
            }

            return 0;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
