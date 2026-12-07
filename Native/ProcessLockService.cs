using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;

namespace ControllerConsole.Native;

/// <summary>
/// Scans the Windows kernel handle table to identify which running processes hold open handles
/// to a game controller's PDO / HID / USB device nodes, safely closes them (including gracefully
/// restarting Windows Explorer without losing its normal-user token), and relaunches them
/// unelevated just like a Windows installer.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ProcessLockService
{
    private const int SystemExtendedHandleInformation = 64;
    private const int ObjectNameInformation = 1;
    private const uint STATUS_INFO_LENGTH_MISMATCH = 0xC0000004;

    private const uint PROCESS_DUP_HANDLE = 0x0040;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private const uint FILE_TYPE_UNKNOWN = 0x0000;
    private const uint FILE_TYPE_DISK = 0x0001;
    private const uint FILE_TYPE_CHAR = 0x0002;
    private const uint FILE_TYPE_PIPE = 0x0003;

    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint TOKEN_DUPLICATE = 0x0002;
    private const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;

    private const uint LOGON_WITH_PROFILE = 0x00000001;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

    // Official hidden message used by Windows taskbar Ctrl+Shift+Right-Click -> "Exit Explorer".
    // Causes explorer.exe to exit cleanly WITHOUT winlogon.exe immediately auto-restarting it.
    private const uint WM_EXIT_EXPLORER = 0x05B4;

    // Truly critical OS kernel/session processes that must NEVER be terminated.
    // Note: explorer.exe is intentionally NOT here; it can be cleanly exited and relaunched (~1s taskbar reload).
    private static readonly HashSet<string> CriticalSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "svchost", "dwm", "fontdrvhost",
        "Memory Compression", "Secure System", "Idle", "audiodg", "spoolsv"
    };

    /// <summary>
    /// Holds a duplicated medium-integrity primary token captured from explorer.exe
    /// BEFORE explorer.exe is closed, so both explorer.exe and user apps can be relaunched
    /// as the normal desktop user even while explorer.exe is temporarily stopped.
    /// </summary>
    internal sealed class SavedDesktopUserToken : IDisposable
    {
        public nint TokenHandle { get; private set; }

        public SavedDesktopUserToken(nint tokenHandle)
        {
            TokenHandle = tokenHandle;
        }

        public void Dispose()
        {
            if (TokenHandle != IntPtr.Zero)
            {
                CloseHandle(TokenHandle);
                TokenHandle = IntPtr.Zero;
            }
        }
    }

    public static SavedDesktopUserToken CaptureDesktopUserToken()
    {
        nint shellHwnd = GetShellWindow();
        if (shellHwnd == IntPtr.Zero)
        {
            return new SavedDesktopUserToken(IntPtr.Zero);
        }

        GetWindowThreadProcessId(shellHwnd, out uint shellPid);
        if (shellPid == 0)
        {
            return new SavedDesktopUserToken(IntPtr.Zero);
        }

        nint hShellProc = OpenProcess(PROCESS_QUERY_INFORMATION, false, shellPid);
        if (hShellProc == IntPtr.Zero)
        {
            return new SavedDesktopUserToken(IntPtr.Zero);
        }

        nint hShellToken = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(hShellProc, TOKEN_DUPLICATE, out hShellToken))
            {
                return new SavedDesktopUserToken(IntPtr.Zero);
            }

            if (!DuplicateTokenEx(
                hShellToken,
                TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_QUERY,
                IntPtr.Zero,
                2, // SecurityImpersonation
                1, // TokenPrimary
                out nint hPrimaryToken))
            {
                return new SavedDesktopUserToken(IntPtr.Zero);
            }

            return new SavedDesktopUserToken(hPrimaryToken);
        }
        finally
        {
            if (hShellToken != IntPtr.Zero) CloseHandle(hShellToken);
            CloseHandle(hShellProc);
        }
    }

    public static IReadOnlyList<LockingAppInfo> FindLockingApps(
        ControllerDevice controller,
        string? vetoType = null,
        string? vetoName = null)
    {
        EnableDebugPrivilege();

        var pdoTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string pdo in controller.KernelPdoNames)
        {
            if (!string.IsNullOrWhiteSpace(pdo))
            {
                pdoTargets.Add(pdo.TrimEnd('\\'));
            }
        }

        foreach (string pdo in WindowsDeviceApi.GetSubtreePdoNames(controller.Id))
        {
            if (!string.IsNullOrWhiteSpace(pdo))
            {
                pdoTargets.Add(pdo.TrimEnd('\\'));
            }
        }

        if (!string.IsNullOrWhiteSpace(controller.ParentUsbDeviceId))
        {
            foreach (string pdo in WindowsDeviceApi.GetSubtreePdoNames(controller.ParentUsbDeviceId))
            {
                if (!string.IsNullOrWhiteSpace(pdo))
                {
                    pdoTargets.Add(pdo.TrimEnd('\\'));
                }
            }
        }

        var matchesByPid = new Dictionary<int, (int HandleCount, HashSet<string> Reasons)>();

        if (pdoTargets.Count > 0)
        {
            ScanKernelHandles(pdoTargets, matchesByPid);
        }

        if (!string.IsNullOrWhiteSpace(vetoName))
        {
            MatchVetoToProcesses(vetoType ?? "PnP Veto", vetoName, matchesByPid);
        }

        if (matchesByPid.Count == 0)
        {
            return [];
        }

        var commandLines = QueryProcessCommandLines(matchesByPid.Keys);
        var results = new List<LockingAppInfo>(matchesByPid.Count);

        foreach (var (pid, info) in matchesByPid)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                string procName = proc.ProcessName;
                string? exePath = TryGetExecutablePath(pid);
                string displayName = ResolveProcessDisplayName(proc, exePath);
                bool isExplorer = procName.Equals("explorer", StringComparison.OrdinalIgnoreCase);
                bool isCritical = !isExplorer &&
                    (CriticalSystemProcesses.Contains(procName) || IsWindowsSystemBinary(exePath));

                commandLines.TryGetValue(pid, out string? cmdLine);
                string reason = string.Join("; ", info.Reasons);

                results.Add(new LockingAppInfo(
                    ProcessId: pid,
                    ProcessName: procName,
                    DisplayName: displayName,
                    ExecutablePath: exePath,
                    CommandLine: cmdLine,
                    HandleCount: info.HandleCount,
                    IsCriticalSystemProcess: isCritical,
                    Reason: reason,
                    IsWindowsExplorer: isExplorer));
            }
            catch
            {
                // Process already exited.
            }
        }

        return results
            .OrderBy(a => a.IsCriticalSystemProcess)
            .ThenBy(a => a.IsWindowsExplorer)
            .ThenBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public static async Task<IReadOnlyList<RelaunchAppEntry>> CloseAppsAsync(IEnumerable<LockingAppInfo> apps)
    {
        var closedForRelaunch = new List<RelaunchAppEntry>();
        var appList = apps.ToList();

        // Handle Windows Explorer specially with its official graceful shutdown message so winlogon.exe
        // does not auto-restart it before we finish disabling the controller.
        var explorerApps = appList.Where(a => a.IsWindowsExplorer).ToList();
        if (explorerApps.Count > 0)
        {
            string explorerPath = explorerApps.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.ExecutablePath))?.ExecutablePath
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

            closedForRelaunch.Add(new RelaunchAppEntry(
                DisplayName: "Windows Explorer",
                ExecutablePath: explorerPath,
                CommandLine: null,
                IsWindowsExplorer: true));

            await StopExplorerGracefullyAsync();
        }

        foreach (var app in appList.Where(a => !a.IsWindowsExplorer && !a.IsCriticalSystemProcess))
        {
            try
            {
                using var proc = Process.GetProcessById(app.ProcessId);
                if (proc.HasExited)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(app.ExecutablePath) && File.Exists(app.ExecutablePath))
                {
                    closedForRelaunch.Add(new RelaunchAppEntry(
                        DisplayName: app.DisplayName,
                        ExecutablePath: app.ExecutablePath,
                        CommandLine: app.CommandLine,
                        IsWindowsExplorer: false));
                }

                bool sentClose = false;
                try
                {
                    sentClose = proc.CloseMainWindow();
                }
                catch
                {
                }

                if (sentClose)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
                    try
                    {
                        await proc.WaitForExitAsync(cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }

                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: false);
                    using var killCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    try
                    {
                        await proc.WaitForExitAsync(killCts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }
            catch (ArgumentException)
            {
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Could not close process {app.ProcessName} ({app.ProcessId}): {ex.Message}");
            }
        }

        // Let the kernel I/O manager finish closing all FILE_OBJECT handles.
        await Task.Delay(350);
        return closedForRelaunch;
    }

    private static async Task StopExplorerGracefullyAsync()
    {
        nint trayHwnd = FindWindowW("Shell_TrayWnd", null);
        if (trayHwnd != IntPtr.Zero)
        {
            PostMessageW(trayHwnd, WM_EXIT_EXPLORER, IntPtr.Zero, IntPtr.Zero);
        }

        // Wait up to 2.5 seconds for explorer.exe to exit gracefully.
        var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(2500);
        while (DateTime.UtcNow < deadline)
        {
            if (Process.GetProcessesByName("explorer").Length == 0)
            {
                return;
            }

            await Task.Delay(100);
        }

        // Fallback: terminate any remaining explorer.exe instances.
        foreach (var proc in Process.GetProcessesByName("explorer"))
        {
            using (proc)
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: false);
                        proc.WaitForExit(1500);
                    }
                }
                catch
                {
                }
            }
        }
    }

    public static int RelaunchApps(IEnumerable<RelaunchAppEntry> entries, SavedDesktopUserToken? savedToken = null)
    {
        int launched = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Relaunch Windows Explorer first so the taskbar/shell comes back immediately.
        var ordered = entries
            .OrderByDescending(e => e.IsWindowsExplorer)
            .ToList();

        using var fallbackToken = (savedToken is null || savedToken.TokenHandle == IntPtr.Zero)
            ? CaptureDesktopUserToken()
            : null;
        nint userToken = savedToken is not null && savedToken.TokenHandle != IntPtr.Zero
            ? savedToken.TokenHandle
            : (fallbackToken?.TokenHandle ?? IntPtr.Zero);

        foreach (var entry in ordered)
        {
            if (string.IsNullOrWhiteSpace(entry.ExecutablePath) || !File.Exists(entry.ExecutablePath))
            {
                continue;
            }

            if (entry.IsWindowsExplorer)
            {
                // Avoid spawning a redundant File Explorer window if winlogon already restarted the shell.
                if (Process.GetProcessesByName("explorer").Length > 0)
                {
                    launched++;
                    continue;
                }

                string winDir = Path.GetDirectoryName(entry.ExecutablePath)
                    ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows);

                if (userToken != IntPtr.Zero &&
                    TryStartProcessWithToken(userToken, entry.ExecutablePath, string.Empty, winDir))
                {
                    launched++;
                    continue;
                }

                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = entry.ExecutablePath,
                        WorkingDirectory = winDir,
                        UseShellExecute = true
                    });
                    launched++;
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"Could not relaunch Windows Explorer: {ex.Message}");
                }

                continue;
            }

            string key = $"{entry.ExecutablePath}|{entry.CommandLine}";
            if (!seen.Add(key))
            {
                continue;
            }

            string args = ExtractArgumentsFromCommandLine(entry.CommandLine, entry.ExecutablePath);
            string workDir = Path.GetDirectoryName(entry.ExecutablePath) ?? Environment.CurrentDirectory;

            if (userToken != IntPtr.Zero && TryStartProcessWithToken(userToken, entry.ExecutablePath, args, workDir))
            {
                launched++;
                continue;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = entry.ExecutablePath,
                    Arguments = args,
                    WorkingDirectory = workDir,
                    UseShellExecute = true
                });
                launched++;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Could not relaunch '{entry.DisplayName}': {ex.Message}");
            }
        }

        return launched;
    }

    public static bool RequestSystemRestart()
    {
        try
        {
            string shutdownExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe");
            Process.Start(new ProcessStartInfo
            {
                FileName = shutdownExe,
                Arguments = "/r /t 0 /c \"Restarting Windows to complete controller driver change (Controller Console).\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            return true;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Could not initiate system restart: {ex.Message}");
            return false;
        }
    }

    private static void ScanKernelHandles(
        HashSet<string> pdoTargets,
        Dictionary<int, (int HandleCount, HashSet<string> Reasons)> matchesByPid)
    {
        nint probeHandle = CreateFileW("NUL", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (probeHandle == new nint(-1) || probeHandle == IntPtr.Zero)
        {
            return;
        }

        nint buffer = IntPtr.Zero;
        try
        {
            uint bufferSize = 1024 * 1024;
            uint ntStatus;
            int attempts = 0;

            while (true)
            {
                buffer = Marshal.AllocHGlobal((int)bufferSize);
                ntStatus = NtQuerySystemInformation(SystemExtendedHandleInformation, buffer, bufferSize, out uint returnLength);
                if (ntStatus == 0)
                {
                    break;
                }

                Marshal.FreeHGlobal(buffer);
                buffer = IntPtr.Zero;

                if (ntStatus != STATUS_INFO_LENGTH_MISMATCH || ++attempts > 8)
                {
                    return;
                }

                bufferSize = Math.Max(bufferSize * 2, returnLength + 256 * 1024);
            }

            int currentPid = Environment.ProcessId;
            nint currentProc = GetCurrentProcess();

            long handleCount = (long)Marshal.ReadIntPtr(buffer);
            int entrySize = Marshal.SizeOf<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>();
            nint firstEntry = buffer + (2 * nint.Size);

            ushort? fileObjectTypeIndex = null;
            for (long i = 0; i < handleCount; i++)
            {
                var entry = Marshal.PtrToStructure<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>(firstEntry + (nint)(i * entrySize));
                if ((int)entry.UniqueProcessId == currentPid && (nint)entry.HandleValue == probeHandle)
                {
                    fileObjectTypeIndex = entry.ObjectTypeIndex;
                    break;
                }
            }

            if (fileObjectTypeIndex is null)
            {
                return;
            }

            var handlesByPid = new Dictionary<int, List<nuint>>();
            for (long i = 0; i < handleCount; i++)
            {
                var entry = Marshal.PtrToStructure<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>(firstEntry + (nint)(i * entrySize));
                if (entry.ObjectTypeIndex != fileObjectTypeIndex.Value)
                {
                    continue;
                }

                int pid = (int)entry.UniqueProcessId;
                if (pid <= 4 || pid == currentPid)
                {
                    continue;
                }

                if (!handlesByPid.TryGetValue(pid, out var list))
                {
                    list = [];
                    handlesByPid[pid] = list;
                }

                list.Add(entry.HandleValue);
            }

            foreach (var (pid, handles) in handlesByPid)
            {
                nint hProc = OpenProcess(PROCESS_DUP_HANDLE | PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
                if (hProc == IntPtr.Zero)
                {
                    continue;
                }

                try
                {
                    foreach (nuint remoteHandle in handles)
                    {
                        if (!DuplicateHandle(hProc, (nint)remoteHandle, currentProc, out nint dupHandle, 0, false, 0))
                        {
                            continue;
                        }

                        try
                        {
                            uint fileType = GetFileType(dupHandle);
                            if (fileType == FILE_TYPE_PIPE || fileType == FILE_TYPE_DISK)
                            {
                                continue;
                            }

                            if (fileType != FILE_TYPE_CHAR && fileType != FILE_TYPE_UNKNOWN)
                            {
                                continue;
                            }

                            string? objectName = QueryObjectNameSafe(dupHandle);
                            if (string.IsNullOrWhiteSpace(objectName))
                            {
                                continue;
                            }

                            foreach (string targetPdo in pdoTargets)
                            {
                                if (objectName.Equals(targetPdo, StringComparison.OrdinalIgnoreCase) ||
                                    objectName.StartsWith(targetPdo + "\\", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (!matchesByPid.TryGetValue(pid, out var entry))
                                    {
                                        entry = (0, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                                    }

                                    entry.HandleCount++;
                                    entry.Reasons.Add($"Open handle to {targetPdo}");
                                    matchesByPid[pid] = entry;
                                    break;
                                }
                            }
                        }
                        finally
                        {
                            CloseHandle(dupHandle);
                        }
                    }
                }
                finally
                {
                    CloseHandle(hProc);
                }
            }
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(buffer);
            }

            CloseHandle(probeHandle);
        }
    }

    private static string? QueryObjectNameSafe(nint handle)
    {
        string? result = null;
        var task = Task.Run(() =>
        {
            const uint size = 2048;
            nint buf = Marshal.AllocHGlobal((int)size);
            try
            {
                uint status = NtQueryObject(handle, ObjectNameInformation, buf, size, out _);
                if (status != 0)
                {
                    return null;
                }

                var unicode = Marshal.PtrToStructure<UNICODE_STRING>(buf);
                if (unicode.Length == 0 || unicode.Buffer == IntPtr.Zero)
                {
                    return null;
                }

                return Marshal.PtrToStringUni(unicode.Buffer, unicode.Length / 2);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        });

        if (task.Wait(40))
        {
            result = task.Result;
        }

        return result;
    }

    private static void MatchVetoToProcesses(
        string vetoType,
        string vetoName,
        Dictionary<int, (int HandleCount, HashSet<string> Reasons)> matchesByPid)
    {
        string normalizedVeto = vetoName.Trim();
        string vetoFileName = Path.GetFileNameWithoutExtension(normalizedVeto);

        foreach (var proc in Process.GetProcesses())
        {
            using (proc)
            {
                try
                {
                    if (proc.Id <= 4 || proc.Id == Environment.ProcessId)
                    {
                        continue;
                    }

                    string? exePath = TryGetExecutablePath(proc.Id);
                    bool matched =
                        (!string.IsNullOrWhiteSpace(exePath) &&
                         (exePath.Equals(normalizedVeto, StringComparison.OrdinalIgnoreCase) ||
                          normalizedVeto.Contains(exePath, StringComparison.OrdinalIgnoreCase))) ||
                        (!string.IsNullOrWhiteSpace(vetoFileName) &&
                         proc.ProcessName.Equals(vetoFileName, StringComparison.OrdinalIgnoreCase));

                    if (!matched)
                    {
                        continue;
                    }

                    if (!matchesByPid.TryGetValue(proc.Id, out var entry))
                    {
                        entry = (0, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                    }

                    entry.Reasons.Add($"PnP veto ({vetoType})");
                    matchesByPid[proc.Id] = entry;
                }
                catch
                {
                }
            }
        }
    }

    private static Dictionary<int, string?> QueryProcessCommandLines(IEnumerable<int> pids)
    {
        var map = new Dictionary<int, string?>();
        var pidList = pids.Distinct().ToArray();
        if (pidList.Length == 0)
        {
            return map;
        }

        try
        {
            string whereClause = string.Join(" OR ", pidList.Select(p => $"ProcessId = {p}"));
            using var searcher = new ManagementObjectSearcher($"SELECT ProcessId, CommandLine FROM Win32_Process WHERE {whereClause}");
            using var results = searcher.Get();
            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    int pid = Convert.ToInt32(obj["ProcessId"]);
                    map[pid] = Convert.ToString(obj["CommandLine"]);
                }
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Could not query command lines: {ex.Message}");
        }

        return map;
    }

    private static string? TryGetExecutablePath(int pid)
    {
        nint hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (hProc == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            uint capacity = 1024;
            var buffer = new char[capacity];
            if (QueryFullProcessImageNameW(hProc, 0, buffer, ref capacity))
            {
                return new string(buffer, 0, (int)capacity);
            }

            return null;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    private static string ResolveProcessDisplayName(Process proc, string? exePath)
    {
        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(info.FileDescription))
                {
                    return info.FileDescription.Trim();
                }

                if (!string.IsNullOrWhiteSpace(info.ProductName))
                {
                    return info.ProductName.Trim();
                }
            }
            catch
            {
            }
        }

        if (!string.IsNullOrWhiteSpace(proc.MainWindowTitle))
        {
            return proc.MainWindowTitle.Trim();
        }

        return proc.ProcessName;
    }

    private static bool IsWindowsSystemBinary(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(winDir) &&
            exePath.StartsWith(Path.Combine(winDir, "System32") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            string file = Path.GetFileNameWithoutExtension(exePath);
            return CriticalSystemProcesses.Contains(file);
        }

        return false;
    }

    private static string ExtractArgumentsFromCommandLine(string? commandLine, string exePath)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return string.Empty;
        }

        string trimmed = commandLine.Trim();
        if (trimmed.StartsWith('"'))
        {
            int closing = trimmed.IndexOf('"', 1);
            if (closing > 0 && closing + 1 < trimmed.Length)
            {
                return trimmed[(closing + 1)..].Trim();
            }

            return string.Empty;
        }

        if (trimmed.StartsWith(exePath, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed[exePath.Length..].Trim();
        }

        int firstSpace = trimmed.IndexOf(' ');
        return firstSpace > 0 ? trimmed[(firstSpace + 1)..].Trim() : string.Empty;
    }

    private static bool TryStartProcessWithToken(nint primaryToken, string exePath, string arguments, string workingDirectory)
    {
        string fullCmd = string.IsNullOrWhiteSpace(arguments)
            ? $"\"{exePath}\""
            : $"\"{exePath}\" {arguments}";

        var startupInfo = new STARTUPINFO { cb = (uint)Marshal.SizeOf<STARTUPINFO>() };
        if (!CreateProcessWithTokenW(
            primaryToken,
            LOGON_WITH_PROFILE,
            exePath,
            fullCmd,
            CREATE_UNICODE_ENVIRONMENT,
            IntPtr.Zero,
            workingDirectory,
            ref startupInfo,
            out var procInfo))
        {
            return false;
        }

        CloseHandle(procInfo.hThread);
        CloseHandle(procInfo.hProcess);
        return true;
    }

    private static void EnableDebugPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out nint token))
        {
            return;
        }

        try
        {
            if (!LookupPrivilegeValueW(null, "SeDebugPrivilege", out LUID luid))
            {
                return;
            }

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SE_PRIVILEGE_ENABLED
            };

            AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            CloseHandle(token);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX
    {
        public nint Object;
        public nuint UniqueProcessId;
        public nuint HandleValue;
        public uint GrantedAccess;
        public ushort CreatorBackTraceIndex;
        public ushort ObjectTypeIndex;
        public uint HandleAttributes;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UNICODE_STRING
    {
        public ushort Length;
        public ushort MaximumLength;
        public nint Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public uint cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public uint dwX;
        public uint dwY;
        public uint dwXSize;
        public uint dwYSize;
        public uint dwXCountChars;
        public uint dwYCountChars;
        public uint dwFillAttribute;
        public uint dwFlags;
        public ushort wShowWindow;
        public ushort cbReserved2;
        public nint lpReserved2;
        public nint hStdInput;
        public nint hStdOutput;
        public nint hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public nint hProcess;
        public nint hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    [DllImport("ntdll.dll")]
    private static extern uint NtQuerySystemInformation(
        int systemInformationClass,
        nint systemInformation,
        uint systemInformationLength,
        out uint returnLength);

    [DllImport("ntdll.dll")]
    private static extern uint NtQueryObject(
        nint handle,
        int objectInformationClass,
        nint objectInformation,
        uint objectInformationLength,
        out uint returnLength);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateHandle(
        nint hSourceProcessHandle,
        nint hSourceHandle,
        nint hTargetProcessHandle,
        out nint lpTargetHandle,
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwOptions);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(nint hFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(
        nint hProcess,
        uint dwFlags,
        [Out] char[] lpExeName,
        ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        nint tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TOKEN_PRIVILEGES newState,
        uint bufferLength,
        nint previousState,
        nint returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(
        nint hExistingToken,
        uint dwDesiredAccess,
        nint lpTokenAttributes,
        uint impersonationLevel,
        uint tokenType,
        out nint phNewToken);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessWithTokenW(
        nint hToken,
        uint dwLogonFlags,
        string? lpApplicationName,
        string lpCommandLine,
        uint dwCreationFlags,
        nint lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);
}
