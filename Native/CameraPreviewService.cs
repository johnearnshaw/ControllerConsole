using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Threading;

namespace ControllerConsole.Native;

public sealed record CameraPreviewStatus(
    bool IsActive,
    bool HasFrame,
    string DeviceLabel,
    int Width,
    int Height,
    double Fps,
    string? ErrorMessage);

/// <summary>
/// Native Windows Media Foundation live webcam/video-capture preview service.
/// Activates the matched camera only while selected and guarantees immediate sensor shutdown
/// (IMFMediaSource.Shutdown + COM release + MFShutdown) when deselected, switched, paused,
/// or when the window is hidden or closed so the camera LED turns off right away.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CameraPreviewService : IDisposable
{
    private const uint MF_VERSION = 0x00020070;
    private const uint MFSTARTUP_NOSOCKET = 0x1;
    private const uint MF_SOURCE_READER_FIRST_VIDEO_STREAM = 0xFFFFFFFC;
    private const uint MF_SOURCE_READERF_ENDOFSTREAM = 0x00000002;
    private const uint COINIT_MULTITHREADED = 0x0;

    private static readonly Guid MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
    private static readonly Guid MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID = new("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
    private static readonly Guid MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
    private static readonly Guid MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK = new("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f");
    private static readonly Guid MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    private static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid MF_MT_DEFAULT_STRIDE = new("644b8cc4-4e22-49df-8273-b955e4bf3a3d");
    private static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFVideoFormat_RGB32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid IID_IMFMediaSource = new("279a808d-aec7-40c8-9c6b-a6b492c78a66");

    private readonly object _frameLock = new();
    private byte[]? _latestBgra;
    private int _frameWidth;
    private int _frameHeight;
    private long _frameSeq;
    private double _fps;
    private string _deviceLabel = string.Empty;
    private string? _errorMessage;

    private Thread? _captureThread;
    private volatile bool _stopRequested;
    private volatile bool _isActive;
    private bool _disposed;

    public bool IsActive => _isActive && !_stopRequested && !_disposed;

    public void Start(ControllerDevice device)
    {
        if (_disposed || !OperatingSystem.IsWindows())
        {
            return;
        }

        Stop();

        _stopRequested = false;
        lock (_frameLock)
        {
            _latestBgra = null;
            _frameWidth = 0;
            _frameHeight = 0;
            _frameSeq = 0;
            _fps = 0;
            _deviceLabel = device.Name;
            _errorMessage = null;
        }

        _captureThread = new Thread(() => CaptureLoop(device))
        {
            IsBackground = true,
            Name = "ControllerConsole.CameraPreview"
        };
        _captureThread.Start();
    }

    public void Stop()
    {
        _stopRequested = true;
        _isActive = false;

        var thread = _captureThread;
        _captureThread = null;
        if (thread is not null && thread.IsAlive && thread != Thread.CurrentThread)
        {
            // Wait briefly for clean Media Foundation shutdown so the camera LED turns off before any re-open.
            thread.Join(1800);
        }
    }

    public CameraPreviewStatus GetStatus()
    {
        lock (_frameLock)
        {
            return new CameraPreviewStatus(
                IsActive: _isActive && !_stopRequested,
                HasFrame: _latestBgra is not null && _frameWidth > 0 && _frameHeight > 0,
                DeviceLabel: _deviceLabel,
                Width: _frameWidth,
                Height: _frameHeight,
                Fps: _fps,
                ErrorMessage: _errorMessage);
        }
    }

    public bool TryCopyLatestFrame(ref byte[]? targetBuffer, ref long lastSeenSeq, out int width, out int height)
    {
        lock (_frameLock)
        {
            if (_latestBgra is null || _frameWidth <= 0 || _frameHeight <= 0 || _frameSeq == lastSeenSeq)
            {
                width = 0;
                height = 0;
                return false;
            }

            if (targetBuffer is null || targetBuffer.Length != _latestBgra.Length)
            {
                targetBuffer = new byte[_latestBgra.Length];
            }

            Buffer.BlockCopy(_latestBgra, 0, targetBuffer, 0, _latestBgra.Length);
            lastSeenSeq = _frameSeq;
            width = _frameWidth;
            height = _frameHeight;
            return true;
        }
    }

    private void CaptureLoop(ControllerDevice targetDevice)
    {
        bool comInitialized = false;
        bool mfStarted = false;
        IMFAttributes? enumAttrs = null;
        nint activateArrayPtr = IntPtr.Zero;
        uint activateCount = 0;
        IMFActivate[]? activates = null;
        IMFActivate? selectedActivate = null;
        IMFMediaSource? mediaSource = null;
        IMFAttributes? readerAttrs = null;
        IMFSourceReader? sourceReader = null;
        IMFMediaType? rgbType = null;
        IMFMediaType? currentType = null;

        try
        {
            int hrCo = CoInitializeEx(IntPtr.Zero, COINIT_MULTITHREADED);
            comInitialized = hrCo >= 0;

            int hr = MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET);
            if (hr < 0)
            {
                SetError($"Media Foundation failed to initialize (0x{hr:X8}).");
                return;
            }
            mfStarted = true;

            hr = MFCreateAttributes(out enumAttrs, 1);
            if (hr < 0 || enumAttrs is null)
            {
                SetError($"Could not create camera enumeration attributes (0x{hr:X8}).");
                return;
            }

            Guid srcTypeKey = MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE;
            Guid vidCapGuid = MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID;
            hr = enumAttrs.SetGUID(ref srcTypeKey, ref vidCapGuid);
            if (hr < 0)
            {
                SetError($"Could not configure video capture query (0x{hr:X8}).");
                return;
            }

            hr = MFEnumDeviceSources(enumAttrs, out activateArrayPtr, out activateCount);
            if (hr < 0 || activateCount == 0 || activateArrayPtr == IntPtr.Zero)
            {
                SetError("No active video capture sources found by Windows Media Foundation.");
                return;
            }

            activates = new IMFActivate[activateCount];
            for (int i = 0; i < activateCount; i++)
            {
                nint itemPtr = Marshal.ReadIntPtr(activateArrayPtr, i * IntPtr.Size);
                if (itemPtr != IntPtr.Zero)
                {
                    activates[i] = (IMFActivate)Marshal.GetObjectForIUnknown(itemPtr);
                    Marshal.Release(itemPtr);
                }
            }
            Marshal.FreeCoTaskMem(activateArrayPtr);
            activateArrayPtr = IntPtr.Zero;

            if (!TrySelectCameraActivate(activates, targetDevice, out selectedActivate, out string matchedLabel) || selectedActivate is null)
            {
                SetError("Could not match this hardware node to an active Windows camera stream.");
                return;
            }

            lock (_frameLock)
            {
                _deviceLabel = matchedLabel;
            }

            if (_stopRequested) return;

            Guid mediaSourceIid = IID_IMFMediaSource;
            hr = selectedActivate.ActivateObject(ref mediaSourceIid, out object sourceObj);
            if (hr < 0 || sourceObj is not IMFMediaSource ms)
            {
                SetError($"Camera could not be activated (0x{hr:X8}). It may be in use by another app or blocked by Windows Camera privacy settings.");
                return;
            }
            mediaSource = ms;

            hr = MFCreateAttributes(out readerAttrs, 1);
            if (hr >= 0 && readerAttrs is not null)
            {
                Guid videoProcKey = MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING;
                readerAttrs.SetUINT32(ref videoProcKey, 1);
            }

            hr = MFCreateSourceReaderFromMediaSource(mediaSource, readerAttrs, out sourceReader);
            if (hr < 0 || sourceReader is null)
            {
                SetError($"Could not open camera video stream (0x{hr:X8}).");
                return;
            }

            sourceReader.SetStreamSelection(MF_SOURCE_READER_FIRST_VIDEO_STREAM, true);

            // Pick a lightweight preview resolution (<= 640px wide if available) before converting to RGB32.
            SelectPreferredNativeResolution(sourceReader);

            hr = MFCreateMediaType(out rgbType);
            if (hr < 0 || rgbType is null)
            {
                SetError($"Could not allocate RGB32 video format (0x{hr:X8}).");
                return;
            }

            Guid majorKey = MF_MT_MAJOR_TYPE;
            Guid videoMajor = MFMediaType_Video;
            Guid subKey = MF_MT_SUBTYPE;
            Guid rgb32Sub = MFVideoFormat_RGB32;
            rgbType.SetGUID(ref majorKey, ref videoMajor);
            rgbType.SetGUID(ref subKey, ref rgb32Sub);

            hr = sourceReader.SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, IntPtr.Zero, rgbType);
            if (hr < 0)
            {
                SetError($"Camera does not support RGB32 preview conversion (0x{hr:X8}).");
                return;
            }

            hr = sourceReader.GetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, out currentType);
            if (hr < 0 || currentType is null)
            {
                SetError($"Could not read active camera video format (0x{hr:X8}).");
                return;
            }

            Guid frameSizeKey = MF_MT_FRAME_SIZE;
            if (currentType.GetUINT64(ref frameSizeKey, out ulong packedSize) < 0)
            {
                SetError("Could not query camera frame dimensions.");
                return;
            }

            int width = (int)(packedSize >> 32);
            int height = (int)(packedSize & 0xFFFFFFFF);
            if (width <= 0 || height <= 0 || width > 4096 || height > 4096)
            {
                SetError($"Unsupported camera resolution ({width}x{height}).");
                return;
            }

            Guid strideKey = MF_MT_DEFAULT_STRIDE;
            int stride = width * 4;
            if (currentType.GetUINT32(ref strideKey, out uint rawStride) >= 0 && rawStride != 0)
            {
                stride = unchecked((int)rawStride);
            }

            _isActive = true;
            var scratch = new byte[width * height * 4];
            var fpsClock = Stopwatch.StartNew();
            int fpsFrames = 0;

            while (!_stopRequested)
            {
                IMFSample? sample = null;
                IMFMediaBuffer? buffer = null;
                bool locked = false;

                try
                {
                    hr = sourceReader.ReadSample(
                        MF_SOURCE_READER_FIRST_VIDEO_STREAM,
                        0,
                        out _,
                        out uint streamFlags,
                        out _,
                        out sample);

                    if (hr < 0)
                    {
                        if (!_stopRequested)
                        {
                            SetError($"Camera stream interrupted (0x{hr:X8}).");
                        }
                        break;
                    }

                    if ((streamFlags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                    {
                        break;
                    }

                    if (sample is null)
                    {
                        Thread.Sleep(15);
                        continue;
                    }

                    if (sample.ConvertToContiguousBuffer(out buffer) < 0 || buffer is null)
                    {
                        continue;
                    }

                    if (buffer.Lock(out nint dataPtr, out _, out uint currentLen) < 0 || dataPtr == IntPtr.Zero)
                    {
                        continue;
                    }
                    locked = true;

                    int absStride = Math.Abs(stride);
                    int rowBytes = width * 4;
                    if (absStride >= rowBytes && currentLen >= (uint)(absStride * height))
                    {
                        bool bottomUp = stride < 0;
                        for (int y = 0; y < height; y++)
                        {
                            int srcRow = bottomUp ? (height - 1 - y) : y;
                            nint srcPtr = IntPtr.Add(dataPtr, srcRow * absStride);
                            int dstOffset = y * rowBytes;
                            Marshal.Copy(srcPtr, scratch, dstOffset, rowBytes);

                            // RGB32 leaves alpha byte at 0; set to 255 for opaque Avalonia Bgra8888 rendering.
                            for (int p = dstOffset + 3; p < dstOffset + rowBytes; p += 4)
                            {
                                scratch[p] = 0xFF;
                            }
                        }

                        fpsFrames++;
                        double currentFps = _fps;
                        if (fpsClock.ElapsedMilliseconds >= 1000)
                        {
                            currentFps = fpsFrames * 1000.0 / fpsClock.ElapsedMilliseconds;
                            fpsFrames = 0;
                            fpsClock.Restart();
                        }

                        lock (_frameLock)
                        {
                            if (_latestBgra is null || _latestBgra.Length != scratch.Length)
                            {
                                _latestBgra = new byte[scratch.Length];
                            }

                            Buffer.BlockCopy(scratch, 0, _latestBgra, 0, scratch.Length);
                            _frameWidth = width;
                            _frameHeight = height;
                            _frameSeq++;
                            _fps = currentFps;
                        }
                    }

                    // Gentle ~24fps pacing to keep UI & CPU super responsive
                    Thread.Sleep(28);
                }
                finally
                {
                    if (locked && buffer is not null)
                    {
                        try { buffer.Unlock(); } catch { }
                    }
                    SafeRelease(ref buffer);
                    SafeRelease(ref sample);
                }
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"CameraPreviewService error: {ex}");
            if (!_stopRequested)
            {
                SetError(ex.Message);
            }
        }
        finally
        {
            _isActive = false;

            SafeRelease(ref currentType);
            SafeRelease(ref rgbType);
            SafeRelease(ref sourceReader);
            SafeRelease(ref readerAttrs);

            // CRITICAL: Shut down the Media Foundation source explicitly so the webcam hardware & LED turn off immediately!
            if (mediaSource is not null)
            {
                try { mediaSource.Shutdown(); } catch { }
                SafeRelease(ref mediaSource);
            }

            if (selectedActivate is not null)
            {
                try { selectedActivate.ShutdownObject(); } catch { }
            }

            if (activates is not null)
            {
                for (int i = 0; i < activates.Length; i++)
                {
                    var act = activates[i];
                    SafeRelease(ref act);
                }
            }

            if (activateArrayPtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(activateArrayPtr);
            }

            SafeRelease(ref enumAttrs);

            if (mfStarted)
            {
                try { MFShutdown(); } catch { }
            }

            if (comInitialized)
            {
                try { CoUninitialize(); } catch { }
            }
        }
    }

    private static void SelectPreferredNativeResolution(IMFSourceReader reader)
    {
        IMFMediaType? bestType = null;
        int bestScore = int.MinValue;

        try
        {
            for (uint idx = 0; idx < 48; idx++)
            {
                if (reader.GetNativeMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, idx, out var mt) < 0 || mt is null)
                {
                    break;
                }

                Guid frameSizeKey = MF_MT_FRAME_SIZE;
                if (mt.GetUINT64(ref frameSizeKey, out ulong packed) >= 0)
                {
                    int w = (int)(packed >> 32);
                    int h = (int)(packed & 0xFFFFFFFF);
                    if (w is >= 320 and <= 1280 && h is >= 240 and <= 720)
                    {
                        // Prefer ~640px wide for crisp, lightweight preview
                        int score = 1000 - Math.Abs(w - 640);
                        if (score > bestScore)
                        {
                            SafeRelease(ref bestType);
                            bestType = mt;
                            bestScore = score;
                            continue;
                        }
                    }
                }

                SafeRelease(ref mt);
            }

            if (bestType is not null)
            {
                reader.SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, IntPtr.Zero, bestType);
            }
        }
        catch
        {
            // Fall back to default native format
        }
        finally
        {
            SafeRelease(ref bestType);
        }
    }

    private static bool TrySelectCameraActivate(
        IMFActivate[] activates,
        ControllerDevice target,
        out IMFActivate? matched,
        out string matchedName)
    {
        matched = null;
        matchedName = target.Name;

        string targetName = Regex.Replace(target.Name, @"\s+#\d+$", string.Empty).Trim();
        string? targetVidPid = target.HardwareTag;

        IMFActivate? best = null;
        string bestLabel = target.Name;
        int bestScore = 0;

        foreach (var act in activates)
        {
            if (act is null) continue;

            string friendly = GetAllocatedAttrString(act, MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME) ?? string.Empty;
            string symLink = GetAllocatedAttrString(act, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK) ?? string.Empty;

            int score = 0;
            if (!string.IsNullOrWhiteSpace(targetVidPid) &&
                symLink.Contains(targetVidPid, StringComparison.OrdinalIgnoreCase))
            {
                score += 120;
            }

            if (!string.IsNullOrWhiteSpace(target.Id))
            {
                string idToken = target.Id.Replace('\\', '#');
                if (symLink.Contains(idToken, StringComparison.OrdinalIgnoreCase))
                {
                    score += 200;
                }
            }

            if (!string.IsNullOrWhiteSpace(friendly) && !string.IsNullOrWhiteSpace(targetName))
            {
                if (friendly.Equals(targetName, StringComparison.OrdinalIgnoreCase))
                {
                    score += 100;
                }
                else if (friendly.Contains(targetName, StringComparison.OrdinalIgnoreCase) ||
                         targetName.Contains(friendly, StringComparison.OrdinalIgnoreCase))
                {
                    score += 70;
                }
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = act;
                bestLabel = string.IsNullOrWhiteSpace(friendly) ? target.Name : friendly;
            }
        }

        if (best is not null)
        {
            matched = best;
            matchedName = bestLabel;
            return true;
        }

        if (activates.Length == 1 && activates[0] is not null)
        {
            matched = activates[0];
            matchedName = GetAllocatedAttrString(matched, MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME) ?? target.Name;
            return true;
        }

        return false;
    }

    private static string? GetAllocatedAttrString(IMFActivate attrs, Guid key)
    {
        if (attrs.GetAllocatedString(ref key, out nint strPtr, out _) >= 0 && strPtr != IntPtr.Zero)
        {
            try
            {
                return Marshal.PtrToStringUni(strPtr);
            }
            finally
            {
                Marshal.FreeCoTaskMem(strPtr);
            }
        }
        return null;
    }

    private void SetError(string message)
    {
        lock (_frameLock)
        {
            _errorMessage = message;
        }
    }

    private static void SafeRelease<T>(ref T? comObj) where T : class
    {
        if (comObj is not null)
        {
            try
            {
                if (Marshal.IsComObject(comObj))
                {
                    Marshal.FinalReleaseComObject(comObj);
                }
            }
            catch
            {
                // Ignore release errors during cleanup
            }
            comObj = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    // =========================================================================
    // VERIFIED MEDIA FOUNDATION COM INTERFACES (EXACT VTABLE SLOT ORDER)
    // =========================================================================

    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFAttributes
    {
        [PreserveSig] int GetItem(ref Guid guidKey, nint pValue);                                        // slot 3
        [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);                                  // slot 4
        [PreserveSig] int CompareItem(ref Guid guidKey, nint Value, out bool pbResult);                  // slot 5
        [PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);              // slot 6
        [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);                                // slot 7
        [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);                               // slot 8
        [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);                               // slot 9
        [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);                                // slot 10
        [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);                        // slot 11
        [PreserveSig] int GetString(ref Guid guidKey, nint pwszValue, uint cchBufSize, out uint pcchLength); // slot 12
        [PreserveSig] int GetAllocatedString(ref Guid guidKey, out nint ppwszValue, out uint pcchLength);    // slot 13
        [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);                           // slot 14
        [PreserveSig] int GetBlob(ref Guid guidKey, nint pBuf, uint cbBufSize, out uint pcbBlobSize);    // slot 15
        [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out nint ppBuf, out uint pcbSize);          // slot 16
        [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out nint ppv);                     // slot 17
        [PreserveSig] int SetItem(ref Guid guidKey, nint Value);                                         // slot 18
        [PreserveSig] int DeleteItem(ref Guid guidKey);                                                  // slot 19
        [PreserveSig] int DeleteAllItems();                                                              // slot 20
        [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);                                     // slot 21
        [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);                                    // slot 22
        [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);                                    // slot 23
        [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);                                 // slot 24
        [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue); // slot 25
        [PreserveSig] int SetBlob(ref Guid guidKey, nint pBuf, uint cbBufSize);                          // slot 26
        [PreserveSig] int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown); // slot 27
        [PreserveSig] int LockStore();                                                                   // slot 28
        [PreserveSig] int UnlockStore();                                                                 // slot 29
        [PreserveSig] int GetCount(out uint pcItems);                                                    // slot 30
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, nint pValue);                  // slot 31
        [PreserveSig] int CopyAllItems(IMFAttributes pDest);                                             // slot 32
    }

    [ComImport, Guid("7fee9e9a-4a89-47a6-899c-b6a53a70fb67"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFActivate
    {
        // IMFAttributes slots 3..32 declared directly (no C# inheritance so CLR maps exact vtable slots)
        [PreserveSig] int GetItem(ref Guid guidKey, nint pValue);
        [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
        [PreserveSig] int CompareItem(ref Guid guidKey, nint Value, out bool pbResult);
        [PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
        [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString(ref Guid guidKey, nint pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString(ref Guid guidKey, out nint ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob(ref Guid guidKey, nint pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out nint ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out nint ppv);
        [PreserveSig] int SetItem(ref Guid guidKey, nint Value);
        [PreserveSig] int DeleteItem(ref Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
        [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
        [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
        [PreserveSig] int SetBlob(ref Guid guidKey, nint pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, nint pValue);
        [PreserveSig] int CopyAllItems(IMFAttributes pDest);

        // IMFActivate slots 33..35
        [PreserveSig] int ActivateObject(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv); // slot 33
        [PreserveSig] int ShutdownObject();                                                                   // slot 34
        [PreserveSig] int DetachObject();                                                                     // slot 35
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaType
    {
        [PreserveSig] int GetItem(ref Guid guidKey, nint pValue);
        [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
        [PreserveSig] int CompareItem(ref Guid guidKey, nint Value, out bool pbResult);
        [PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
        [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString(ref Guid guidKey, nint pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString(ref Guid guidKey, out nint ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob(ref Guid guidKey, nint pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out nint ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out nint ppv);
        [PreserveSig] int SetItem(ref Guid guidKey, nint Value);
        [PreserveSig] int DeleteItem(ref Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
        [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
        [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
        [PreserveSig] int SetBlob(ref Guid guidKey, nint pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, nint pValue);
        [PreserveSig] int CopyAllItems(IMFAttributes pDest);

        // IMFMediaType slots 33..37
        [PreserveSig] int GetMajorType(out Guid pguidMajorType);
        [PreserveSig] int IsCompressedFormat(out bool pfCompressed);
        [PreserveSig] int IsEqual(IMFMediaType pIMediaType, out uint pdwFlags);
        [PreserveSig] int GetRepresentation(Guid guidRepresentation, out nint ppvRepresentation);
        [PreserveSig] int FreeRepresentation(Guid guidRepresentation, nint pvRepresentation);
    }

    [ComImport, Guid("279a808d-aec7-40c8-9c6b-a6b492c78a66"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaSource
    {
        // IMFMediaEventGenerator slots 3..6
        [PreserveSig] int GetEvent(uint dwFlags, out nint ppEvent);                                      // slot 3
        [PreserveSig] int BeginGetEvent(nint pCallback, nint punkState);                                 // slot 4
        [PreserveSig] int EndGetEvent(nint pResult, out nint ppEvent);                                   // slot 5
        [PreserveSig] int QueueEvent(uint met, ref Guid guidExtendedType, int hrStatus, nint pvValue);   // slot 6
        // IMFMediaSource slots 7..12
        [PreserveSig] int GetCharacteristics(out uint pdwCharacteristics);                               // slot 7
        [PreserveSig] int CreatePresentationDescriptor(out nint ppPresentationDescriptor);               // slot 8
        [PreserveSig] int Start(nint pPresentationDescriptor, nint pguidTimeFormat, nint pvarStartPos);  // slot 9
        [PreserveSig] int Stop();                                                                        // slot 10
        [PreserveSig] int Pause();                                                                       // slot 11
        [PreserveSig] int Shutdown();                                                                    // slot 12
    }

    [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSourceReader
    {
        [PreserveSig] int GetStreamSelection(uint dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] out bool pfSelected); // slot 3
        [PreserveSig] int SetStreamSelection(uint dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] bool fSelected);      // slot 4
        [PreserveSig] int GetNativeMediaType(uint dwStreamIndex, uint dwMediaTypeIndex, out IMFMediaType ppMediaType); // slot 5
        [PreserveSig] int GetCurrentMediaType(uint dwStreamIndex, out IMFMediaType ppMediaType);                       // slot 6
        [PreserveSig] int SetCurrentMediaType(uint dwStreamIndex, nint pdwReserved, IMFMediaType pMediaType);          // slot 7
        [PreserveSig] int SetCurrentPosition(ref Guid guidTimeFormat, nint varPosition);                               // slot 8
        [PreserveSig] int ReadSample(                                                                                  // slot 9
            uint dwStreamIndex,
            uint dwControlFlags,
            out uint pdwActualStreamIndex,
            out uint pdwStreamFlags,
            out long pllTimestamp,
            out IMFSample? ppSample);
        [PreserveSig] int Flush(uint dwStreamIndex);                                                                   // slot 10
        [PreserveSig] int GetServiceForStream(uint dwStreamIndex, ref Guid guidService, ref Guid riid, out nint ppv);  // slot 11
        [PreserveSig] int GetPresentationAttribute(uint dwStreamIndex, ref Guid guidAttribute, nint pvarAttribute);    // slot 12
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSample
    {
        [PreserveSig] int GetItem(ref Guid guidKey, nint pValue);
        [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
        [PreserveSig] int CompareItem(ref Guid guidKey, nint Value, out bool pbResult);
        [PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
        [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString(ref Guid guidKey, nint pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString(ref Guid guidKey, out nint ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob(ref Guid guidKey, nint pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out nint ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out nint ppv);
        [PreserveSig] int SetItem(ref Guid guidKey, nint Value);
        [PreserveSig] int DeleteItem(ref Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
        [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
        [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
        [PreserveSig] int SetBlob(ref Guid guidKey, nint pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, nint pValue);
        [PreserveSig] int CopyAllItems(IMFAttributes pDest);

        // IMFSample slots 33..46
        [PreserveSig] int GetSampleFlags(out uint pdwSampleFlags);                                       // slot 33
        [PreserveSig] int SetSampleFlags(uint dwSampleFlags);                                            // slot 34
        [PreserveSig] int GetSampleTime(out long phnsSampleTime);                                        // slot 35
        [PreserveSig] int SetSampleTime(long hnsSampleTime);                                             // slot 36
        [PreserveSig] int GetSampleDuration(out long phnsSampleDuration);                                // slot 37
        [PreserveSig] int SetSampleDuration(long hnsSampleDuration);                                     // slot 38
        [PreserveSig] int GetBufferCount(out uint pdwBufferCount);                                       // slot 39
        [PreserveSig] int GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer);                   // slot 40
        [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer);                        // slot 41
        [PreserveSig] int AddBuffer(IMFMediaBuffer pBuffer);                                             // slot 42
        [PreserveSig] int RemoveBufferByIndex(uint dwIndex);                                             // slot 43
        [PreserveSig] int RemoveAllBuffers();                                                            // slot 44
        [PreserveSig] int GetTotalLength(out uint pcbTotalLength);                                       // slot 45
        [PreserveSig] int CopyToBuffer(IMFMediaBuffer pBuffer);                                          // slot 46
    }

    [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out nint ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);    // slot 3
        [PreserveSig] int Unlock();                                                                      // slot 4
        [PreserveSig] int GetCurrentLength(out uint pcbCurrentLength);                                   // slot 5
        [PreserveSig] int SetCurrentLength(uint cbCurrentLength);                                        // slot 6
        [PreserveSig] int GetMaxLength(out uint pcbMaxLength);                                           // slot 7
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("mfplat.dll")]
    private static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfplat.dll")]
    private static extern int MFShutdown();

    [DllImport("mfplat.dll")]
    private static extern int MFCreateAttributes(out IMFAttributes ppMFAttributes, uint cInitialSize);

    [DllImport("mfplat.dll")]
    private static extern int MFCreateMediaType(out IMFMediaType ppMFType);

    [DllImport("mf.dll")]
    private static extern int MFEnumDeviceSources(IMFAttributes pAttributes, out nint pppSourceActivate, out uint pcSourceActivate);

    [DllImport("mfreadwrite.dll")]
    private static extern int MFCreateSourceReaderFromMediaSource(
        IMFMediaSource pMediaSource,
        IMFAttributes? pAttributes,
        out IMFSourceReader ppSourceReader);
}
