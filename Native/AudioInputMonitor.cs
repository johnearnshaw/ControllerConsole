using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Threading;

namespace ControllerConsole.Native;

public sealed record AudioInputSnapshot(
    bool IsActive,
    string DeviceLabel,
    double PeakLevel,
    double RmsLevel,
    double Decibels,
    double[] Bars,
    string? ErrorMessage = null);

/// <summary>
/// Live WinMM audio capture monitor for a selected microphone device.
/// Opens the matched waveIn capture device while selected and guarantees immediate,
/// leak-free teardown (waveInStop -> waveInReset -> waveInUnprepareHeader -> waveInClose)
/// when deselected, switched, paused, or when the window hides/closes.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AudioInputMonitor : IDisposable
{
    private const uint WAVE_MAPPER = unchecked((uint)-1);
    private const uint MMSYSERR_NOERROR = 0;
    private const ushort WAVE_FORMAT_PCM = 1;
    private const uint CALLBACK_EVENT = 0x00050000;
    private const uint WHDR_DONE = 0x00000001;
    private const uint DRV_RESERVED = 0x0800;
    private const uint DRV_QUERYFUNCTIONINSTANCEID = DRV_RESERVED + 17;
    private const uint DRV_QUERYFUNCTIONINSTANCEIDSIZE = DRV_RESERVED + 18;

    private const int SampleRate = 16000;
    private const int Channels = 1;
    private const int BitsPerSample = 16;
    private const int BufferCount = 4;
    private const int BufferBytes = 1280; // 40ms @ 16kHz 16-bit mono (640 samples)
    private const int BarCount = 16;

    private static readonly Regex EndpointGuidRegex = new(
        @"\{0\.0\.1\.[0-9A-Fa-f]{8}\}\.\{[0-9A-Fa-f\-]+\}",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly object _stateLock = new();
    private readonly double[] _smoothedBars = new double[BarCount];
    private double _peakLevel;
    private double _rmsLevel;
    private double _decibels = -60.0;
    private string _deviceLabel = string.Empty;
    private string? _errorMessage;

    private Thread? _captureThread;
    private AutoResetEvent? _bufferEvent;
    private ManualResetEventSlim? _stopEvent;
    private volatile bool _stopRequested;
    private volatile bool _isActive;
    private bool _disposed;

    public bool IsActive => _isActive && !_stopRequested && !_disposed;

    public bool Start(ControllerDevice device)
    {
        if (_disposed || !OperatingSystem.IsWindows())
        {
            return false;
        }

        Stop();

        if (!TryMatchWaveInDevice(device, out uint waveDeviceId, out string matchedName))
        {
            lock (_stateLock)
            {
                _deviceLabel = device.Name;
                _errorMessage = "No active Windows microphone input endpoint matched this device.";
            }
            return false;
        }

        _stopRequested = false;
        _errorMessage = null;
        _deviceLabel = matchedName;
        _bufferEvent = new AutoResetEvent(false);
        _stopEvent = new ManualResetEventSlim(false);

        _captureThread = new Thread(() => CaptureLoop(waveDeviceId, matchedName))
        {
            IsBackground = true,
            Name = "ControllerConsole.AudioInputMonitor"
        };
        _captureThread.Start();
        return true;
    }

    public void Stop()
    {
        _stopRequested = true;
        _isActive = false;

        try
        {
            _stopEvent?.Set();
            _bufferEvent?.Set();
        }
        catch
        {
            // Ignore already-disposed events during shutdown.
        }

        var thread = _captureThread;
        _captureThread = null;
        if (thread is not null && thread.IsAlive && thread != Thread.CurrentThread)
        {
            thread.Join(1200);
        }

        _bufferEvent?.Dispose();
        _bufferEvent = null;
        _stopEvent?.Dispose();
        _stopEvent = null;

        lock (_stateLock)
        {
            _peakLevel = 0;
            _rmsLevel = 0;
            _decibels = -60.0;
            Array.Clear(_smoothedBars);
        }
    }

    public AudioInputSnapshot GetSnapshot()
    {
        lock (_stateLock)
        {
            var copy = new double[BarCount];
            Array.Copy(_smoothedBars, copy, BarCount);
            return new AudioInputSnapshot(
                IsActive: _isActive && !_stopRequested,
                DeviceLabel: _deviceLabel,
                PeakLevel: _peakLevel,
                RmsLevel: _rmsLevel,
                Decibels: _decibels,
                Bars: copy,
                ErrorMessage: _errorMessage);
        }
    }

    private void CaptureLoop(uint waveDeviceId, string matchedName)
    {
        nint hWaveIn = IntPtr.Zero;
        var headerPtrs = new nint[BufferCount];
        var dataPtrs = new nint[BufferCount];
        var prepared = new bool[BufferCount];
        int hdrSize = Marshal.SizeOf<WAVEHDR>();

        try
        {
            var fmt = new WAVEFORMATEX
            {
                wFormatTag = WAVE_FORMAT_PCM,
                nChannels = Channels,
                nSamplesPerSec = SampleRate,
                wBitsPerSample = BitsPerSample,
                nBlockAlign = (ushort)(Channels * (BitsPerSample / 8)),
                nAvgBytesPerSec = SampleRate * Channels * (BitsPerSample / 8),
                cbSize = 0
            };

            nint eventHandle = _bufferEvent!.SafeWaitHandle.DangerousGetHandle();
            uint openRes = waveInOpen(out hWaveIn, waveDeviceId, ref fmt, eventHandle, IntPtr.Zero, CALLBACK_EVENT);
            if (openRes != MMSYSERR_NOERROR || hWaveIn == IntPtr.Zero)
            {
                lock (_stateLock)
                {
                    _errorMessage = $"Could not open microphone '{matchedName}' (WinMM error {openRes}). Check Windows microphone privacy permissions.";
                }
                return;
            }

            for (int i = 0; i < BufferCount; i++)
            {
                dataPtrs[i] = Marshal.AllocHGlobal(BufferBytes);
                headerPtrs[i] = Marshal.AllocHGlobal(hdrSize);

                var hdr = new WAVEHDR
                {
                    lpData = dataPtrs[i],
                    dwBufferLength = BufferBytes,
                    dwFlags = 0
                };
                Marshal.StructureToPtr(hdr, headerPtrs[i], false);

                if (waveInPrepareHeader(hWaveIn, headerPtrs[i], (uint)hdrSize) != MMSYSERR_NOERROR)
                {
                    lock (_stateLock) { _errorMessage = "Could not prepare audio capture buffer."; }
                    return;
                }
                prepared[i] = true;

                if (waveInAddBuffer(hWaveIn, headerPtrs[i], (uint)hdrSize) != MMSYSERR_NOERROR)
                {
                    lock (_stateLock) { _errorMessage = "Could not queue audio capture buffer."; }
                    return;
                }
            }

            if (waveInStart(hWaveIn) != MMSYSERR_NOERROR)
            {
                lock (_stateLock) { _errorMessage = "Could not start audio capture stream."; }
                return;
            }

            _isActive = true;
            var sampleBuf = new short[BufferBytes / 2];
            var waitHandles = new WaitHandle[] { _bufferEvent!, _stopEvent!.WaitHandle };

            while (!_stopRequested)
            {
                int signaled = WaitHandle.WaitAny(waitHandles, 80);
                if (signaled == 1 || _stopRequested)
                {
                    break;
                }

                for (int i = 0; i < BufferCount && !_stopRequested; i++)
                {
                    var hdr = Marshal.PtrToStructure<WAVEHDR>(headerPtrs[i]);
                    if ((hdr.dwFlags & WHDR_DONE) == 0)
                    {
                        continue;
                    }

                    int samples = (int)Math.Min(hdr.dwBytesRecorded / 2, sampleBuf.Length);
                    if (samples > 0)
                    {
                        Marshal.Copy(hdr.lpData, sampleBuf, 0, samples);
                        ProcessSamples(sampleBuf, samples);
                    }

                    // Reset flags and re-queue buffer while still active.
                    if (!_stopRequested)
                    {
                        hdr.dwBytesRecorded = 0;
                        hdr.dwFlags &= ~WHDR_DONE;
                        Marshal.StructureToPtr(hdr, headerPtrs[i], false);
                        waveInAddBuffer(hWaveIn, headerPtrs[i], (uint)hdrSize);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"AudioInputMonitor error: {ex.Message}");
            lock (_stateLock)
            {
                _errorMessage = ex.Message;
            }
        }
        finally
        {
            _isActive = false;

            // Guaranteed full teardown so Windows immediately releases the microphone & turns off the mic icon.
            if (hWaveIn != IntPtr.Zero)
            {
                try { waveInStop(hWaveIn); } catch { }
                try { waveInReset(hWaveIn); } catch { }

                for (int i = 0; i < BufferCount; i++)
                {
                    if (prepared[i] && headerPtrs[i] != IntPtr.Zero)
                    {
                        try { waveInUnprepareHeader(hWaveIn, headerPtrs[i], (uint)hdrSize); } catch { }
                    }
                }

                try { waveInClose(hWaveIn); } catch { }
            }

            for (int i = 0; i < BufferCount; i++)
            {
                if (headerPtrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(headerPtrs[i]);
                if (dataPtrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(dataPtrs[i]);
            }
        }
    }

    private void ProcessSamples(short[] samples, int count)
    {
        double peak = 0;
        double sumSq = 0;
        var bandPeaks = new double[BarCount];
        int perBar = Math.Max(1, count / BarCount);

        for (int i = 0; i < count; i++)
        {
            double v = Math.Abs(samples[i] / 32768.0);
            if (v > peak) peak = v;
            sumSq += v * v;

            int barIdx = Math.Min(BarCount - 1, i / perBar);
            if (v > bandPeaks[barIdx]) bandPeaks[barIdx] = v;
        }

        double rms = Math.Sqrt(sumSq / count);
        double db = rms > 0.00001 ? Math.Clamp(20.0 * Math.Log10(rms), -60.0, 0.0) : -60.0;

        // Boost gentle voice levels slightly with a perceptual curve for visually lively bars
        double visualPeak = Math.Clamp(Math.Pow(peak, 0.65), 0.0, 1.0);
        double visualRms = Math.Clamp(Math.Pow(rms * 2.2, 0.7), 0.0, 1.0);

        lock (_stateLock)
        {
            _peakLevel = Math.Max(visualPeak, _peakLevel * 0.78);
            _rmsLevel = visualRms * 0.55 + _rmsLevel * 0.45;
            _decibels = db;

            for (int b = 0; b < BarCount; b++)
            {
                double shaped = Math.Clamp(Math.Pow(bandPeaks[b] * 1.45, 0.65), 0.0, 1.0);
                _smoothedBars[b] = shaped > _smoothedBars[b]
                    ? shaped * 0.75 + _smoothedBars[b] * 0.25
                    : _smoothedBars[b] * 0.76 + shaped * 0.24;
            }
        }
    }

    private static bool TryMatchWaveInDevice(ControllerDevice device, out uint matchedId, out string matchedName)
    {
        matchedId = WAVE_MAPPER;
        matchedName = device.Name;

        uint count = waveInGetNumDevs();
        if (count == 0)
        {
            return false;
        }

        // Extract exact WASAPI capture endpoint GUID from SWD\MMDEVAPI\{0.0.1.00000000}.{guid} if present
        string? targetEndpointId = null;
        var guidMatch = EndpointGuidRegex.Match(device.Id);
        if (guidMatch.Success)
        {
            targetEndpointId = guidMatch.Value;
        }

        string normTarget = NormalizeName(device.Name);
        uint bestNameMatchId = uint.MaxValue;
        string bestNameMatchLabel = string.Empty;
        int bestScore = 0;

        for (uint i = 0; i < count; i++)
        {
            var caps = new WAVEINCAPSW();
            if (waveInGetDevCapsW((nuint)i, ref caps, (uint)Marshal.SizeOf<WAVEINCAPSW>()) != MMSYSERR_NOERROR)
            {
                continue;
            }

            string pname = (caps.szPname ?? string.Empty).Trim();

            // 1. Exact endpoint ID match via DRV_QUERYFUNCTIONINSTANCEID (handles >31-char names accurately)
            if (!string.IsNullOrWhiteSpace(targetEndpointId))
            {
                string? fnId = TryQueryWaveInEndpointId(i);
                if (!string.IsNullOrWhiteSpace(fnId) &&
                    fnId.Contains(targetEndpointId, StringComparison.OrdinalIgnoreCase))
                {
                    matchedId = i;
                    matchedName = string.IsNullOrWhiteSpace(pname) ? device.Name : pname;
                    return true;
                }
            }

            // 2. Fuzzy name match (WAVEINCAPSW.szPname is truncated to 31 chars by Windows)
            string normPname = NormalizeName(pname);
            if (normPname.Length >= 3 && normTarget.Length >= 3)
            {
                int score = 0;
                if (normTarget.Equals(normPname, StringComparison.OrdinalIgnoreCase))
                {
                    score = 100;
                }
                else if (normTarget.StartsWith(normPname, StringComparison.OrdinalIgnoreCase) ||
                         normPname.StartsWith(normTarget, StringComparison.OrdinalIgnoreCase))
                {
                    score = 85;
                }
                else if (normTarget.Contains(normPname, StringComparison.OrdinalIgnoreCase) ||
                         normPname.Contains(normTarget, StringComparison.OrdinalIgnoreCase))
                {
                    score = 65;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestNameMatchId = i;
                    bestNameMatchLabel = pname;
                }
            }
        }

        if (bestNameMatchId != uint.MaxValue)
        {
            matchedId = bestNameMatchId;
            matchedName = bestNameMatchLabel;
            return true;
        }

        // Fallback only if there is literally a single capture device on the system and the user selected a microphone
        if (count == 1 && device.IsMicrophone)
        {
            var caps = new WAVEINCAPSW();
            if (waveInGetDevCapsW(0, ref caps, (uint)Marshal.SizeOf<WAVEINCAPSW>()) == MMSYSERR_NOERROR)
            {
                matchedId = 0;
                matchedName = string.IsNullOrWhiteSpace(caps.szPname) ? device.Name : caps.szPname.Trim();
                return true;
            }
        }

        return false;
    }

    private static string? TryQueryWaveInEndpointId(uint deviceId)
    {
        try
        {
            nint sizePtr = Marshal.AllocHGlobal(IntPtr.Size);
            try
            {
                Marshal.WriteIntPtr(sizePtr, IntPtr.Zero);
                uint res = waveInMessage((nint)deviceId, DRV_QUERYFUNCTIONINSTANCEIDSIZE, sizePtr, IntPtr.Zero);
                if (res != MMSYSERR_NOERROR)
                {
                    return null;
                }

                int byteLen = Marshal.ReadInt32(sizePtr);
                if (byteLen <= 2 || byteLen > 4096)
                {
                    return null;
                }

                nint strBuf = Marshal.AllocHGlobal(byteLen);
                try
                {
                    if (waveInMessage((nint)deviceId, DRV_QUERYFUNCTIONINSTANCEID, strBuf, (nint)byteLen) == MMSYSERR_NOERROR)
                    {
                        return Marshal.PtrToStringUni(strBuf)?.TrimEnd('\0');
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(strBuf);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(sizePtr);
            }
        }
        catch
        {
            // Optional driver query
        }

        return null;
    }

    private static string NormalizeName(string name)
    {
        return Regex.Replace(name, @"\s+#\d+$", string.Empty).Trim();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public nint lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public nint dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public nint lpNext;
        public nint reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WAVEINCAPSW
    {
        public ushort wMid;
        public ushort wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public uint dwFormats;
        public ushort wChannels;
        public ushort wReserved1;
    }

    [DllImport("winmm.dll")]
    private static extern uint waveInGetNumDevs();

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern uint waveInGetDevCapsW(nuint uDeviceID, ref WAVEINCAPSW pwic, uint cbwic);

    [DllImport("winmm.dll")]
    private static extern uint waveInOpen(
        out nint phwi, uint uDeviceID, ref WAVEFORMATEX pwfx, nint dwCallback, nint dwInstance, uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern uint waveInPrepareHeader(nint hwi, nint pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveInUnprepareHeader(nint hwi, nint pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveInAddBuffer(nint hwi, nint pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern uint waveInStart(nint hwi);

    [DllImport("winmm.dll")]
    private static extern uint waveInStop(nint hwi);

    [DllImport("winmm.dll")]
    private static extern uint waveInReset(nint hwi);

    [DllImport("winmm.dll")]
    private static extern uint waveInClose(nint hwi);

    [DllImport("winmm.dll")]
    private static extern uint waveInMessage(nint hwi, uint uMsg, nint dw1, nint dw2);
}
