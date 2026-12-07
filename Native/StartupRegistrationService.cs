using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Text;
using System.Threading.Tasks;

namespace ControllerConsole.Native;

/// <summary>
/// Manages automatic startup with Windows using Task Scheduler (LogonTrigger + HighestAvailable).
/// Because ControllerConsole requires Administrator privileges to toggle device drivers, standard
/// HKCU\...\Run entries are silently skipped by Windows at logon; a Logon Scheduled Task with
/// RunLevel=HighestAvailable launches elevated at logon with zero UAC prompts and works on battery.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class StartupRegistrationService
{
    private const string TaskName = "ControllerConsole";
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly nint HKEY_CURRENT_USER = unchecked((nint)0x80000001);
    private const uint KEY_SET_VALUE = 0x0002;

    public static bool IsEnabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            string schtasks = GetSchtasksPath();
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = schtasks,
                Arguments = $"/Query /TN \"{TaskName}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });

            if (proc is null)
            {
                return false;
            }

            proc.WaitForExit(4000);
            return proc.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Could not query startup task: {ex.Message}");
            return false;
        }
    }

    public static Task<bool> IsEnabledAsync() => Task.Run(IsEnabled);

    public static async Task<(bool Success, string Message)> SetEnabledAsync(bool enable)
    {
        if (!OperatingSystem.IsWindows())
        {
            return (false, "Startup registration is only supported on Windows.");
        }

        return await Task.Run(() => enable ? RegisterStartupTask() : UnregisterStartupTask());
    }

    private static (bool Success, string Message) RegisterStartupTask()
    {
        string? exePath = ResolveExecutablePath();
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return (false, "Could not locate ControllerConsole.exe to register for Windows startup.");
        }

        string workDir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
        string userId = string.IsNullOrWhiteSpace(Environment.UserDomainName)
            ? Environment.UserName
            : $"{Environment.UserDomainName}\\{Environment.UserName}";

        string escapedUser = SecurityElement.Escape(userId) ?? userId;
        string escapedExe = SecurityElement.Escape(exePath) ?? exePath;
        string escapedWorkDir = SecurityElement.Escape(workDir) ?? workDir;

        string taskXml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Starts Controller Console in the system tray at logon with driver management privileges.</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{escapedUser}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{escapedUser}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>false</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{escapedExe}</Command>
                  <WorkingDirectory>{escapedWorkDir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;

        string tempXmlPath = Path.Combine(Path.GetTempPath(), $"ControllerConsole_Startup_{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(tempXmlPath, taskXml, Encoding.Unicode);

            // Clean up any stale HKCU\...\Run value so Windows doesn't attempt a redundant unelevated launch.
            RemoveLegacyRegistryRunEntry();

            var (exitCode, errorOutput) = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{tempXmlPath}\" /F");
            if (exitCode == 0)
            {
                return (true, "Controller Console will now start automatically with Windows (no UAC prompt).");
            }

            string detail = string.IsNullOrWhiteSpace(errorOutput)
                ? $"Task Scheduler returned exit code {exitCode}."
                : errorOutput.Trim();
            return (false, $"Could not enable Start with Windows: {detail}");
        }
        catch (Exception ex)
        {
            return (false, $"Could not enable Start with Windows: {ex.Message}");
        }
        finally
        {
            try
            {
                if (File.Exists(tempXmlPath))
                {
                    File.Delete(tempXmlPath);
                }
            }
            catch
            {
            }
        }
    }

    private static (bool Success, string Message) UnregisterStartupTask()
    {
        try
        {
            RemoveLegacyRegistryRunEntry();

            if (!IsEnabled())
            {
                return (true, "Controller Console was removed from Windows startup.");
            }

            var (exitCode, errorOutput) = RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
            if (exitCode == 0)
            {
                return (true, "Controller Console will no longer start with Windows.");
            }

            string detail = string.IsNullOrWhiteSpace(errorOutput)
                ? $"Task Scheduler returned exit code {exitCode}."
                : errorOutput.Trim();
            return (false, $"Could not disable Start with Windows: {detail}");
        }
        catch (Exception ex)
        {
            return (false, $"Could not disable Start with Windows: {ex.Message}");
        }
    }

    private static (int ExitCode, string ErrorOutput) RunSchtasks(string arguments)
    {
        string schtasks = GetSchtasksPath();
        bool isAdmin = WindowsDeviceApi.IsAdministrator();

        if (isAdmin)
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = schtasks,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });

            if (proc is null)
            {
                return (-1, "Failed to start schtasks.exe.");
            }

            string stderr = proc.StandardError.ReadToEnd();
            string stdout = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(10000);
            return (proc.ExitCode, string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
        }

        // Fallback if launched without elevation (e.g., unelevated debugger).
        using var elevated = Process.Start(new ProcessStartInfo
        {
            FileName = schtasks,
            Arguments = arguments,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        });

        if (elevated is null)
        {
            return (-1, "Failed to start elevated schtasks.exe.");
        }

        elevated.WaitForExit(15000);
        return (elevated.ExitCode, string.Empty);
    }

    private static string? ResolveExecutablePath()
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath) &&
            !Path.GetFileName(processPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(processPath))
        {
            return processPath;
        }

        string appHostCandidate = Path.Combine(AppContext.BaseDirectory, "ControllerConsole.exe");
        return File.Exists(appHostCandidate) ? appHostCandidate : processPath;
    }

    private static string GetSchtasksPath()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe");
    }

    private static void RemoveLegacyRegistryRunEntry()
    {
        if (RegOpenKeyExW(HKEY_CURRENT_USER, RunSubKey, 0, KEY_SET_VALUE, out nint hKey) == 0)
        {
            try
            {
                RegDeleteValueW(hKey, TaskName);
            }
            finally
            {
                RegCloseKey(hKey);
            }
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyExW(nint hKey, string lpSubKey, uint ulOptions, uint samDesired, out nint phkResult);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegDeleteValueW(nint hKey, string lpValueName);

    [DllImport("advapi32.dll")]
    private static extern int RegCloseKey(nint hKey);
}
