using LibreHardwareMonitor.Hardware;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace ControllerConsole.Native;

public sealed record ThermalReading(
    string Label,
    double Celsius,
    string Category,
    string Source,
    bool IsHeadline = true);

public sealed record FanReading(
    string Label,
    int? Rpm,
    int? Percent,
    string Source,
    bool IsHeadline = true);

public sealed record HardwareTelemetrySnapshot(
    IReadOnlyList<ThermalReading> Temperatures,
    IReadOnlyList<FanReading> Fans,
    DateTime CapturedUtc)
{
    public bool HasAnyReadings => Temperatures.Count > 0 || Fans.Count > 0;

    public static HardwareTelemetrySnapshot Empty => new([], [], DateTime.UtcNow);
}

/// <summary>
/// Universal Windows hardware temperature and fan-speed telemetry engine supporting:
/// - Intel CPUs, chipsets/PCH, SuperIO & Intel Arc/UHD/Iris GPUs
/// - NVIDIA GeForce/RTX/Quadro GPUs (NVAPI via LibreHardwareMonitorLib + native NVML)
/// - AMD Ryzen CPUs/APUs (Zen 1–5 SMU) & Radeon GPUs (LibreHardwareMonitorLib + native ADL2 OD8/ODN/OD5)
/// - Motherboard SuperIO, Laptop Embedded Controllers (EC), AIO & USB Fan Controllers
/// - NVMe / SATA SSD temperatures, HWiNFO64 shared memory, LHM/OHM WMI, and Windows Thermal WMI.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class HardwareTelemetryService : IDisposable
{
    private readonly LibreHardwareProvider _lhmProvider = new();
    private readonly AmdAdlProvider _amdProvider = new();
    private readonly NvidiaNvmlProvider _nvidiaProvider = new();
    private bool _lhmWmiUnavailable;
    private bool _ohmWmiUnavailable;
    private bool _acpiWmiDenied;
    private bool _storageWmiDenied;
    private bool _disposed;

    public HardwareTelemetrySnapshot Sample()
    {
        if (_disposed || !OperatingSystem.IsWindows())
        {
            return HardwareTelemetrySnapshot.Empty;
        }

        var temps = new List<ThermalReading>();
        var fans = new List<FanReading>();

        // 1. In-process LibreHardwareMonitorLib (Intel CPUs/Chipsets/Arc, NVIDIA NVAPI, AMD Ryzen/Radeon,
        //    Motherboard SuperIO/EC fans, USB fan controllers, and NVMe/SATA SSDs).
        _lhmProvider.Sample(temps, fans);

        // 2. Native AMD ADL2 (atiadlxx.dll - works WITHOUT admin rights for discrete Radeon & Ryzen 780M/890M APUs!)
        if (!temps.Any(t => t.Category == "GPU") || !temps.Any(t => t.Category == "CPU") || !fans.Any())
        {
            _amdProvider.Sample(temps, fans);
        }

        // 3. Native NVIDIA NVML (nvml.dll - works WITHOUT admin rights for NVIDIA GPU temps & fans!)
        if (!temps.Any(t => t.Category == "GPU") || !fans.Any(f => f.Label.Contains("GPU", StringComparison.OrdinalIgnoreCase)))
        {
            _nvidiaProvider.Sample(temps, fans);
        }

        // 4. External HWiNFO64 Shared Memory / LHM / OHM WMI (fills full CPU + case/laptop fans even when non-admin!)
        if (!temps.Any(t => t.Category == "CPU") || !fans.Any())
        {
            TryQueryHWiNfoSharedMemory(temps, fans);
        }

        if (!temps.Any(t => t.Category == "CPU") || !fans.Any())
        {
            _ = TryQueryExternalMonitorWmi(@"root\LibreHardwareMonitor", "LHM WMI", ref _lhmWmiUnavailable, temps, fans)
             || TryQueryExternalMonitorWmi(@"root\OpenHardwareMonitor", "OHM WMI", ref _ohmWmiUnavailable, temps, fans);
        }

        // 5. Built-in Windows Thermal Zone, ACPI & Win32_Fan WMI fallbacks
        if (!temps.Any(t => t.Category is "CPU" or "System"))
        {
            TryQueryWindowsPerfThermalZones(temps);
        }

        if (!temps.Any(t => t.Category is "CPU" or "System"))
        {
            TryQueryAcpiThermalZones(temps);
        }

        if (!fans.Any())
        {
            TryQueryWin32Fans(fans);
        }

        if (!temps.Any(t => t.Category == "SSD"))
        {
            TryQueryStorageTemperatures(temps);
        }

        // Deduplicate & order cleanly: CPU -> GPU -> Chipset/System -> SSD
        var dedupTemps = temps
            .Where(t => !double.IsNaN(t.Celsius) && !double.IsInfinity(t.Celsius) && t.Celsius is >= 5.0 and <= 125.0)
            .GroupBy(t => t.Label, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.IsHeadline).First())
            .OrderBy(t => t.Category switch
            {
                "CPU" => 0,
                "GPU" => 1,
                "System" => 2,
                "SSD" => 3,
                _ => 4
            })
            .ThenByDescending(t => t.IsHeadline)
            .ThenBy(t => t.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var dedupFans = fans
            .Where(f => (f.Rpm is >= 0 and <= 20000) || (f.Percent is >= 0 and <= 100))
            .GroupBy(f => f.Label, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var best = g.First();
                int? rpm = g.Select(x => x.Rpm).FirstOrDefault(r => r.HasValue);
                int? pct = g.Select(x => x.Percent).FirstOrDefault(p => p.HasValue);
                return best with { Rpm = rpm, Percent = pct };
            })
            .OrderByDescending(f => (f.Rpm ?? 0) > 0 || (f.Percent ?? 0) > 0)
            .ThenBy(f => f.Label.Contains("CPU", StringComparison.OrdinalIgnoreCase) ? 0
                : (f.Label.Contains("GPU", StringComparison.OrdinalIgnoreCase) ? 1 : 2))
            .ThenBy(f => f.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new HardwareTelemetrySnapshot(dedupTemps, dedupFans, DateTime.UtcNow);
    }

    // =========================================================================
    // 1. IN-PROCESS LIBREHARDWAREMONITOR PROVIDER (INTEL / NVIDIA / AMD / SUPERIO / EC)
    // =========================================================================
    private sealed class LibreHardwareProvider : IDisposable
    {
        private Computer? _computer;
        private bool _initAttempted;
        private bool _initialized;

        private bool EnsureInitialized()
        {
            if (_initAttempted) return _initialized;
            _initAttempted = true;

            try
            {
                var computer = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsMotherboardEnabled = true,
                    IsControllerEnabled = true,
                    IsStorageEnabled = true,
                    IsMemoryEnabled = false,
                    IsNetworkEnabled = false,
                    IsBatteryEnabled = false,
                    IsPsuEnabled = false
                };
                computer.Open();
                _computer = computer;
                _initialized = true;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"LibreHardwareMonitorLib init error: {ex.Message}");
                _initialized = false;
            }

            return _initialized;
        }

        public void Sample(List<ThermalReading> temps, List<FanReading> fans)
        {
            if (!EnsureInitialized() || _computer is null) return;

            try
            {
                int gpuIndex = 0;
                int ssdIndex = 0;

                foreach (IHardware hw in _computer.Hardware)
                {
                    SafeUpdateHardware(hw);

                    switch (hw.HardwareType)
                    {
                        case HardwareType.Cpu:
                            CollectCpuSensors(hw, temps);
                            break;

                        case HardwareType.GpuNvidia:
                        case HardwareType.GpuAmd:
                        case HardwareType.GpuIntel:
                            gpuIndex++;
                            CollectGpuSensors(hw, gpuIndex, temps, fans);
                            break;

                        case HardwareType.Motherboard:
                        case HardwareType.SuperIO:
                        case HardwareType.EmbeddedController:
                        case HardwareType.Cooler:
                            CollectBoardAndFanSensors(hw, temps, fans);
                            break;

                        case HardwareType.Storage:
                            ssdIndex++;
                            CollectStorageSensors(hw, ssdIndex, temps);
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"LibreHardwareMonitorLib sample error: {ex.Message}");
            }
        }

        private static void SafeUpdateHardware(IHardware hw)
        {
            try { hw.Update(); } catch { }
            foreach (IHardware sub in hw.SubHardware)
            {
                SafeUpdateHardware(sub);
            }
        }

        private static IEnumerable<ISensor> EnumerateAllSensors(IHardware hw)
        {
            foreach (ISensor s in hw.Sensors) yield return s;
            foreach (IHardware sub in hw.SubHardware)
            {
                foreach (ISensor s in EnumerateAllSensors(sub)) yield return s;
            }
        }

        private static void CollectCpuSensors(IHardware cpu, List<ThermalReading> temps)
        {
            var validTemps = EnumerateAllSensors(cpu)
                .Where(s => s.SensorType == SensorType.Temperature && s.Value is float v && v is >= 5f and <= 125f)
                .ToList();

            if (validTemps.Count == 0) return;

            // Pick best primary CPU temperature (works for Intel Core/Ultra DTS & AMD Ryzen Zen 1-5 SMU)
            ISensor? primary = validTemps.FirstOrDefault(s =>
                    s.Name.Contains("Tctl/Tdie", StringComparison.OrdinalIgnoreCase) ||
                    s.Name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase) ||
                    s.Name.Equals("Package", StringComparison.OrdinalIgnoreCase))
                ?? validTemps.FirstOrDefault(s =>
                    s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                    s.Name.Contains("Core Average", StringComparison.OrdinalIgnoreCase) ||
                    s.Name.Contains("Core Max", StringComparison.OrdinalIgnoreCase) ||
                    s.Name.Contains("Tdie", StringComparison.OrdinalIgnoreCase) ||
                    s.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase))
                ?? validTemps.First();

            temps.Add(new ThermalReading("CPU", Math.Round(primary.Value!.Value, 1), "CPU", cpu.Name, IsHeadline: true));

            // Add SoC / Core Max as secondary tooltip detail if distinct
            var soc = validTemps.FirstOrDefault(s => s.Name.Contains("SoC", StringComparison.OrdinalIgnoreCase) && s != primary);
            if (soc is not null)
            {
                temps.Add(new ThermalReading("SoC", Math.Round(soc.Value!.Value, 1), "System", cpu.Name, IsHeadline: false));
            }
        }

        private static void CollectGpuSensors(IHardware gpu, int gpuIndex, List<ThermalReading> temps, List<FanReading> fans)
        {
            var sensors = EnumerateAllSensors(gpu).ToList();
            string gpuTag = gpuIndex == 1 ? "GPU" : $"GPU {gpuIndex}";
            string fanTag = gpuIndex == 1 ? "GPU Fan" : $"GPU {gpuIndex} Fan";

            var validTemps = sensors
                .Where(s => s.SensorType == SensorType.Temperature && s.Value is float v && v is >= 5f and <= 125f)
                .ToList();

            ISensor? coreTemp = validTemps.FirstOrDefault(s =>
                    s.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase) ||
                    s.Name.Contains("GPU Edge", StringComparison.OrdinalIgnoreCase) ||
                    s.Name.Equals("GPU", StringComparison.OrdinalIgnoreCase))
                ?? validTemps.FirstOrDefault(s => !s.Name.Contains("Hot", StringComparison.OrdinalIgnoreCase) &&
                                                  !s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase))
                ?? validTemps.FirstOrDefault();

            if (coreTemp is not null)
            {
                temps.Add(new ThermalReading(gpuTag, Math.Round(coreTemp.Value!.Value, 1), "GPU", gpu.Name, IsHeadline: true));
            }

            var hotSpot = validTemps.FirstOrDefault(s => s.Name.Contains("Hot", StringComparison.OrdinalIgnoreCase));
            if (hotSpot is not null)
            {
                temps.Add(new ThermalReading($"{gpuTag} Hot", Math.Round(hotSpot.Value!.Value, 1), "GPU", gpu.Name, IsHeadline: false));
            }

            var memTemp = validTemps.FirstOrDefault(s => s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase));
            if (memTemp is not null)
            {
                temps.Add(new ThermalReading($"{gpuTag} Mem", Math.Round(memTemp.Value!.Value, 1), "GPU", gpu.Name, IsHeadline: false));
            }

            var fanSensors = sensors.Where(s => s.SensorType == SensorType.Fan && s.Value is float v && v is >= 0f and <= 15000f).ToList();
            var fanControls = sensors.Where(s => s.SensorType == SensorType.Control && s.Value is float v && v is >= 0f and <= 100f).ToList();

            if (fanSensors.Count > 0)
            {
                for (int i = 0; i < fanSensors.Count; i++)
                {
                    int rpm = (int)Math.Round(fanSensors[i].Value!.Value);
                    int? pct = i < fanControls.Count ? (int)Math.Round(fanControls[i].Value!.Value) : null;
                    string label = fanSensors.Count == 1 ? fanTag : $"{fanTag} {i + 1}";
                    fans.Add(new FanReading(label, rpm, pct, gpu.Name, IsHeadline: true));
                }
            }
            else if (fanControls.Count > 0)
            {
                int pct = (int)Math.Round(fanControls[0].Value!.Value);
                fans.Add(new FanReading(fanTag, null, pct, gpu.Name, IsHeadline: true));
            }
        }

        private static void CollectBoardAndFanSensors(IHardware hw, List<ThermalReading> temps, List<FanReading> fans)
        {
            var sensors = EnumerateAllSensors(hw).ToList();

            // Fans from SuperIO (ITE/Nuvoton/Fintek/Winbond), Laptop EC (ASUS/Lenovo/Dell/HP/MSI/Gigabyte), and USB fan controllers
            var fanSensors = sensors
                .Where(s => s.SensorType == SensorType.Fan && s.Value is float v && v is >= 0f and <= 20000f)
                .ToList();

            bool anySpinning = fanSensors.Any(f => f.Value!.Value >= 50f);
            foreach (var f in fanSensors)
            {
                int rpm = (int)Math.Round(f.Value!.Value);
                // Filter out unconnected 0 RPM motherboard headers when real spinning fans are detected
                if (rpm == 0 && anySpinning &&
                    !f.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase) &&
                    !f.Name.Contains("GPU", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string label = NormalizeFanName(f.Name);
                fans.Add(new FanReading(label, rpm, null, f.Hardware?.Name ?? hw.Name, IsHeadline: rpm > 0 || !anySpinning));
            }

            // Chipset / PCH / System / VRM temperatures (Intel PCH, AMD Chipset, Motherboard)
            var boardTemps = sensors
                .Where(s => s.SensorType == SensorType.Temperature && s.Value is float v && v is >= 12f and <= 110f)
                .ToList();

            var pch = boardTemps.FirstOrDefault(s =>
                s.Name.Contains("PCH", StringComparison.OrdinalIgnoreCase) ||
                s.Name.Contains("Chipset", StringComparison.OrdinalIgnoreCase));
            if (pch is not null)
            {
                temps.Add(new ThermalReading("Chipset", Math.Round(pch.Value!.Value, 1), "System", pch.Hardware?.Name ?? hw.Name, IsHeadline: true));
            }
            else
            {
                var sys = boardTemps.FirstOrDefault(s =>
                    s.Name.Contains("System", StringComparison.OrdinalIgnoreCase) ||
                    s.Name.Contains("Motherboard", StringComparison.OrdinalIgnoreCase) ||
                    s.Name.Contains("Mainboard", StringComparison.OrdinalIgnoreCase) ||
                    s.Name.Equals("Temperature #1", StringComparison.OrdinalIgnoreCase));
                if (sys is not null)
                {
                    temps.Add(new ThermalReading("SYS", Math.Round(sys.Value!.Value, 1), "System", sys.Hardware?.Name ?? hw.Name, IsHeadline: true));
                }
            }

            var vrm = boardTemps.FirstOrDefault(s => s.Name.Contains("VRM", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("MOS", StringComparison.OrdinalIgnoreCase));
            if (vrm is not null)
            {
                temps.Add(new ThermalReading("VRM", Math.Round(vrm.Value!.Value, 1), "System", vrm.Hardware?.Name ?? hw.Name, IsHeadline: false));
            }
        }

        private static void CollectStorageSensors(IHardware storage, int ssdIndex, List<ThermalReading> temps)
        {
            var temp = EnumerateAllSensors(storage)
                .FirstOrDefault(s => s.SensorType == SensorType.Temperature && s.Value is float v && v is >= 10f and <= 100f);

            if (temp is not null)
            {
                string label = ssdIndex == 1 ? "SSD" : $"SSD {ssdIndex}";
                temps.Add(new ThermalReading(label, Math.Round(temp.Value!.Value, 1), "SSD", storage.Name, IsHeadline: ssdIndex == 1));
            }
        }

        private static string NormalizeFanName(string rawName)
        {
            string name = rawName.Trim();
            if (name.Contains("CPU", StringComparison.OrdinalIgnoreCase)) return "CPU Fan";
            if (name.Contains("GPU", StringComparison.OrdinalIgnoreCase)) return "GPU Fan";
            if (name.Contains("Pump", StringComparison.OrdinalIgnoreCase) || name.Contains("AIO", StringComparison.OrdinalIgnoreCase)) return "Pump";
            if (name.Contains("Chassis", StringComparison.OrdinalIgnoreCase) || name.Contains("System", StringComparison.OrdinalIgnoreCase))
            {
                return name.Replace("Chassis ", "Case ", StringComparison.OrdinalIgnoreCase)
                           .Replace("System ", "Sys ", StringComparison.OrdinalIgnoreCase);
            }
            return name.Length > 14 ? name[..14].Trim() : name;
        }

        public void Dispose()
        {
            if (_computer is not null)
            {
                try { _computer.Close(); } catch { }
                _computer = null;
            }
            _initialized = false;
        }
    }

    // =========================================================================
    // 2. HWINFO64 SHARED MEMORY READER (Global\HWiNFO_SENS_SM2 - NO ADMIN NEEDED)
    // =========================================================================
    private static void TryQueryHWiNfoSharedMemory(List<ThermalReading> temps, List<FanReading> fans)
    {
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting(@"Global\HWiNFO_SENS_SM2", MemoryMappedFileRights.Read);
            using var view = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

            uint signature = view.ReadUInt32(0);
            if (signature != 0x53695748 && signature != 0x48576953) // "HWiS"
            {
                return;
            }

            uint offsetReading = view.ReadUInt32(28);
            uint sizeReading = view.ReadUInt32(32);
            uint numReading = view.ReadUInt32(36);

            if (sizeReading < 312 || numReading == 0 || numReading > 2048) return;

            var nameBuf = new byte[128];
            for (uint i = 0; i < numReading; i++)
            {
                long pos = offsetReading + (long)i * sizeReading;
                int sensorType = view.ReadInt32(pos); // 1 = Temp, 3 = Fan
                if (sensorType is not (1 or 3)) continue;

                double value = view.ReadDouble(pos + 280);
                if (double.IsNaN(value) || double.IsInfinity(value)) continue;

                // Read szLabelUser (offset 140, 128 bytes ANSI) fallback to szLabelOrig (offset 12, 128 bytes ANSI)
                view.ReadArray(pos + 140, nameBuf, 0, 128);
                string label = DecodeCString(nameBuf);
                if (string.IsNullOrWhiteSpace(label))
                {
                    view.ReadArray(pos + 12, nameBuf, 0, 128);
                    label = DecodeCString(nameBuf);
                }
                if (string.IsNullOrWhiteSpace(label)) continue;

                if (sensorType == 1 && value is >= 10.0 and <= 125.0)
                {
                    if (label.Contains("Tctl/Tdie", StringComparison.OrdinalIgnoreCase) ||
                        label.Contains("CPU Package", StringComparison.OrdinalIgnoreCase) ||
                        label.Equals("CPU", StringComparison.OrdinalIgnoreCase))
                    {
                        temps.Add(new ThermalReading("CPU", Math.Round(value, 1), "CPU", "HWiNFO"));
                    }
                    else if (label.Equals("GPU Temperature", StringComparison.OrdinalIgnoreCase) ||
                             label.Contains("GPU Core", StringComparison.OrdinalIgnoreCase))
                    {
                        temps.Add(new ThermalReading("GPU", Math.Round(value, 1), "GPU", "HWiNFO"));
                    }
                }
                else if (sensorType == 3 && value is > 0.0 and <= 20000.0)
                {
                    string shortFan = label.Length > 14 ? label[..14].Trim() : label;
                    fans.Add(new FanReading(shortFan, (int)Math.Round(value), null, "HWiNFO"));
                }
            }
        }
        catch
        {
            // HWiNFO64 shared memory not active - silently skip
        }
    }

    private static string DecodeCString(byte[] bytes)
    {
        int len = Array.IndexOf(bytes, (byte)0);
        if (len < 0) len = bytes.Length;
        return Encoding.ASCII.GetString(bytes, 0, len).Trim();
    }

    // =========================================================================
    // 3. EXTERNAL LHM / OHM WMI & WINDOWS BUILT-IN WMI PROVIDERS
    // =========================================================================
    private static bool TryQueryExternalMonitorWmi(
        string ns,
        string sourceTag,
        ref bool unavailableFlag,
        List<ThermalReading> temps,
        List<FanReading> fans)
    {
        if (unavailableFlag) return false;

        try
        {
            using var searcher = new ManagementObjectSearcher(
                ns,
                "SELECT Name, SensorType, Value, Parent FROM Sensor WHERE SensorType = 'Temperature' OR SensorType = 'Fan'");
            using var results = searcher.Get();

            int found = 0;
            foreach (ManagementBaseObject obj in results)
            {
                string name = obj["Name"]?.ToString()?.Trim() ?? string.Empty;
                string type = obj["SensorType"]?.ToString()?.Trim() ?? string.Empty;
                string parent = obj["Parent"]?.ToString()?.Trim() ?? string.Empty;
                if (obj["Value"] is null || !double.TryParse(obj["Value"].ToString(), out double val))
                {
                    continue;
                }

                if (type.Equals("Temperature", StringComparison.OrdinalIgnoreCase))
                {
                    if (val is < 5.0 or > 125.0) continue;

                    string category = ClassifySensorCategory(name, parent);
                    bool isHeadline = category == "CPU" && (name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                                                            name.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
                                                            name.Contains("Core Average", StringComparison.OrdinalIgnoreCase) ||
                                                            name.Contains("CPU", StringComparison.OrdinalIgnoreCase))
                                   || category == "GPU" && (name.Contains("Core", StringComparison.OrdinalIgnoreCase) ||
                                                            name.Contains("Edge", StringComparison.OrdinalIgnoreCase) ||
                                                            name.Contains("GPU", StringComparison.OrdinalIgnoreCase))
                                   || category == "SSD"
                                   || category == "System";

                    if (isHeadline)
                    {
                        string shortLabel = ShortenTempLabel(name, category);
                        temps.Add(new ThermalReading(shortLabel, Math.Round(val, 1), category, sourceTag));
                        found++;
                    }
                }
                else if (type.Equals("Fan", StringComparison.OrdinalIgnoreCase))
                {
                    int rpm = (int)Math.Round(val);
                    if (rpm is > 0 and <= 20000)
                    {
                        string shortFan = ShortenFanLabel(name, parent);
                        fans.Add(new FanReading(shortFan, rpm, null, sourceTag));
                        found++;
                    }
                }
            }

            return found > 0;
        }
        catch
        {
            unavailableFlag = true;
            return false;
        }
    }

    private static void TryQueryWindowsPerfThermalZones(List<ThermalReading> temps)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\CIMV2",
                "SELECT Name, Temperature, HighPrecisionTemperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            using var results = searcher.Get();

            int zoneIdx = 0;
            foreach (ManagementBaseObject obj in results)
            {
                double? celsius = null;
                if (obj["HighPrecisionTemperature"] is not null &&
                    double.TryParse(obj["HighPrecisionTemperature"].ToString(), out double hp) && hp > 2000)
                {
                    celsius = (hp / 10.0) - 273.15;
                }
                else if (obj["Temperature"] is not null &&
                         double.TryParse(obj["Temperature"].ToString(), out double k) && k > 200)
                {
                    celsius = k - 273.15;
                }

                if (celsius is null || celsius.Value is < 10.0 or > 120.0) continue;

                string rawName = obj["Name"]?.ToString() ?? string.Empty;
                string label = rawName.Contains("CPU", StringComparison.OrdinalIgnoreCase) || rawName.Contains("TZ0", StringComparison.OrdinalIgnoreCase)
                    ? "CPU"
                    : (zoneIdx == 0 ? "SYS" : $"Zone {zoneIdx + 1}");
                string cat = label == "CPU" ? "CPU" : "System";

                temps.Add(new ThermalReading(label, Math.Round(celsius.Value, 1), cat, "Windows Thermal", IsHeadline: zoneIdx == 0));
                zoneIdx++;
            }
        }
        catch
        {
            // Optional WMI provider
        }
    }

    private void TryQueryAcpiThermalZones(List<ThermalReading> temps)
    {
        if (_acpiWmiDenied) return;

        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\WMI",
                "SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            using var results = searcher.Get();

            int idx = 0;
            foreach (ManagementBaseObject obj in results)
            {
                if (obj["CurrentTemperature"] is null ||
                    !double.TryParse(obj["CurrentTemperature"].ToString(), out double raw))
                {
                    continue;
                }

                double celsius = (raw / 10.0) - 273.15;
                if (celsius is < 10.0 or > 120.0) continue;

                string label = idx == 0 ? "CPU/ACPI" : $"ACPI #{idx + 1}";
                temps.Add(new ThermalReading(label, Math.Round(celsius, 1), idx == 0 ? "CPU" : "System", "ACPI WMI", IsHeadline: idx == 0));
                idx++;
            }
        }
        catch
        {
            _acpiWmiDenied = true;
        }
    }

    private static void TryQueryWin32Fans(List<FanReading> fans)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\CIMV2", "SELECT Name, DesiredSpeed FROM Win32_Fan");
            using var results = searcher.Get();

            int idx = 1;
            foreach (ManagementBaseObject obj in results)
            {
                string name = obj["Name"]?.ToString()?.Trim() ?? $"System Fan {idx}";
                if (obj["DesiredSpeed"] is not null && ulong.TryParse(obj["DesiredSpeed"].ToString(), out ulong spd) && spd is > 0 and < 20000)
                {
                    fans.Add(new FanReading(name, (int)spd, null, "Win32_Fan"));
                    idx++;
                }
            }
        }
        catch
        {
            // Optional BIOS WMI fan provider
        }
    }

    private void TryQueryStorageTemperatures(List<ThermalReading> temps)
    {
        if (_storageWmiDenied) return;

        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\Microsoft\Windows\Storage",
                "SELECT DeviceId, Temperature FROM MSFT_StorageReliabilityCounter");
            using var results = searcher.Get();

            int idx = 1;
            foreach (ManagementBaseObject obj in results)
            {
                if (obj["Temperature"] is null || !double.TryParse(obj["Temperature"].ToString(), out double c))
                {
                    continue;
                }

                if (c is < 10.0 or > 105.0) continue;
                temps.Add(new ThermalReading(idx == 1 ? "SSD" : $"SSD {idx}", Math.Round(c, 1), "SSD", "Storage WMI", IsHeadline: idx == 1));
                idx++;
            }
        }
        catch
        {
            _storageWmiDenied = true;
        }
    }

    private static string ClassifySensorCategory(string name, string parent)
    {
        string combined = $"{parent} {name}";
        if (combined.Contains("gpu", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("radeon", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("geforce", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("nvidia", StringComparison.OrdinalIgnoreCase))
            return "GPU";
        if (combined.Contains("cpu", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("intelcpu", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("amdcpu", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("tctl", StringComparison.OrdinalIgnoreCase))
            return "CPU";
        if (combined.Contains("nvme", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("hdd", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("ssd", StringComparison.OrdinalIgnoreCase))
            return "SSD";
        return "System";
    }

    private static string ShortenTempLabel(string name, string category)
    {
        if (category == "CPU" && (name.Contains("Package", StringComparison.OrdinalIgnoreCase) || name.Contains("Tctl", StringComparison.OrdinalIgnoreCase)))
            return "CPU";
        if (category == "GPU" && (name.Contains("Core", StringComparison.OrdinalIgnoreCase) || name.Contains("Edge", StringComparison.OrdinalIgnoreCase)))
            return "GPU";
        if (category == "GPU" && name.Contains("Hot", StringComparison.OrdinalIgnoreCase))
            return "GPU Hot";
        return name.Length > 16 ? name[..16].Trim() : name;
    }

    private static string ShortenFanLabel(string name, string parent)
    {
        if (parent.Contains("gpu", StringComparison.OrdinalIgnoreCase) && !name.Contains("GPU", StringComparison.OrdinalIgnoreCase))
            return "GPU Fan";
        if (name.Contains("CPU", StringComparison.OrdinalIgnoreCase))
            return "CPU Fan";
        return name.Length > 14 ? name[..14].Trim() : name;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lhmProvider.Dispose();
        _amdProvider.Dispose();
        _nvidiaProvider.Dispose();
    }

    // =========================================================================
    // 4. NATIVE NVIDIA NVML PROVIDER (nvml.dll - ZERO ADMIN RIGHTS NEEDED)
    // =========================================================================
    private sealed class NvidiaNvmlProvider : IDisposable
    {
        private const int NVML_SUCCESS = 0;
        private const int NVML_TEMPERATURE_GPU = 0;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlInitDelegate();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlShutdownDelegate();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlDeviceGetCountDelegate(out uint count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlDeviceGetHandleByIndexDelegate(uint index, out nint device);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlDeviceGetTemperatureDelegate(nint device, int sensorType, out uint temp);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlDeviceGetFanSpeedDelegate(nint device, out uint speedPercent);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlDeviceGetFanSpeedRpmDelegate(nint device, ref NvmlFanSpeedInfo info);

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlFanSpeedInfo
        {
            public uint Version;
            public uint Fan;
            public uint Speed;
        }

        private nint _libHandle;
        private bool _initAttempted;
        private bool _initialized;
        private NvmlShutdownDelegate? _shutdown;
        private NvmlDeviceGetCountDelegate? _getCount;
        private NvmlDeviceGetHandleByIndexDelegate? _getHandle;
        private NvmlDeviceGetTemperatureDelegate? _getTemp;
        private NvmlDeviceGetFanSpeedDelegate? _getFanPct;
        private NvmlDeviceGetFanSpeedRpmDelegate? _getFanRpm;

        private bool EnsureInitialized()
        {
            if (_initAttempted) return _initialized;
            _initAttempted = true;

            try
            {
                string nvsmiPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "NVIDIA Corporation", "NVSMI", "nvml.dll");

                if (!NativeLibrary.TryLoad("nvml.dll", out _libHandle) &&
                    (!File.Exists(nvsmiPath) || !NativeLibrary.TryLoad(nvsmiPath, out _libHandle)))
                {
                    return false;
                }

                var init = GetExport<NvmlInitDelegate>("nvmlInit_v2") ?? GetExport<NvmlInitDelegate>("nvmlInit");
                _shutdown = GetExport<NvmlShutdownDelegate>("nvmlShutdown");
                _getCount = GetExport<NvmlDeviceGetCountDelegate>("nvmlDeviceGetCount_v2") ?? GetExport<NvmlDeviceGetCountDelegate>("nvmlDeviceGetCount");
                _getHandle = GetExport<NvmlDeviceGetHandleByIndexDelegate>("nvmlDeviceGetHandleByIndex_v2") ?? GetExport<NvmlDeviceGetHandleByIndexDelegate>("nvmlDeviceGetHandleByIndex");
                _getTemp = GetExport<NvmlDeviceGetTemperatureDelegate>("nvmlDeviceGetTemperature");
                _getFanPct = GetExport<NvmlDeviceGetFanSpeedDelegate>("nvmlDeviceGetFanSpeed");
                _getFanRpm = GetExport<NvmlDeviceGetFanSpeedRpmDelegate>("nvmlDeviceGetFanSpeedRPM");

                if (init is not null && _getCount is not null && _getHandle is not null && init() == NVML_SUCCESS)
                {
                    _initialized = true;
                }
            }
            catch
            {
                _initialized = false;
            }

            return _initialized;
        }

        public void Sample(List<ThermalReading> temps, List<FanReading> fans)
        {
            if (!EnsureInitialized() || _getCount is null || _getHandle is null) return;

            try
            {
                if (_getCount(out uint count) != NVML_SUCCESS || count == 0) return;

                for (uint i = 0; i < Math.Min(count, 4u); i++)
                {
                    if (_getHandle(i, out nint dev) != NVML_SUCCESS || dev == IntPtr.Zero) continue;

                    string gpuLabel = count == 1 ? "GPU" : $"GPU {i + 1}";
                    string fanLabel = count == 1 ? "GPU Fan" : $"GPU {i + 1} Fan";

                    if (_getTemp is not null && _getTemp(dev, NVML_TEMPERATURE_GPU, out uint tempC) == NVML_SUCCESS && tempC is > 0 and < 130)
                    {
                        temps.Add(new ThermalReading(gpuLabel, tempC, "GPU", "NVIDIA NVML"));
                    }

                    int? pct = null;
                    int? rpm = null;
                    if (_getFanPct is not null && _getFanPct(dev, out uint p) == NVML_SUCCESS && p <= 100)
                    {
                        pct = (int)p;
                    }

                    if (_getFanRpm is not null)
                    {
                        var info = new NvmlFanSpeedInfo { Version = (1u << 24) | 12u, Fan = 0 };
                        if (_getFanRpm(dev, ref info) == NVML_SUCCESS && info.Speed <= 15000)
                        {
                            rpm = (int)info.Speed;
                        }
                    }

                    if (rpm.HasValue || pct.HasValue)
                    {
                        fans.Add(new FanReading(fanLabel, rpm, pct, "NVIDIA NVML"));
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"NVML telemetry sample error: {ex.Message}");
            }
        }

        private T? GetExport<T>(string name) where T : Delegate
        {
            if (_libHandle == IntPtr.Zero || !NativeLibrary.TryGetExport(_libHandle, name, out nint ptr))
                return null;
            return Marshal.GetDelegateForFunctionPointer<T>(ptr);
        }

        public void Dispose()
        {
            if (_initialized)
            {
                try { _shutdown?.Invoke(); } catch { }
                _initialized = false;
            }
            if (_libHandle != IntPtr.Zero)
            {
                try { NativeLibrary.Free(_libHandle); } catch { }
                _libHandle = IntPtr.Zero;
            }
        }
    }

    // =========================================================================
    // 5. NATIVE AMD ADL2 PROVIDER (atiadlxx.dll - DISCRETE GPUs & RYZEN APUs!)
    // =========================================================================
    private sealed class AmdAdlProvider : IDisposable
    {
        private const int ADL_OK = 0;
        private const int ADL_VENDOR_ID_DECIMAL = 1002; // AMD ADL reports VendorID as decimal 1002 (0x3EA)!
        private const int ADL_VENDOR_ID_HEX = 0x1002;
        private const int ADL_PMLOG_MAX_SENSORS = 256;
        private const int ADL_PMLOG_TEMPERATURE_EDGE = 8;
        private const int ADL_PMLOG_TEMPERATURE_HOTSPOT = 13;
        private const int ADL_PMLOG_FAN_RPM = 14;
        private const int ADL_PMLOG_FAN_PERCENTAGE = 15;
        private const int ADL_PMLOG_TEMPERATURE_GFX = 28; // Ryzen APU Radeon iGPU (780M/890M/etc.)
        private const int ADL_PMLOG_TEMPERATURE_SOC = 29; // Ryzen APU SoC
        private const int ADL_PMLOG_TEMPERATURE_CPU = 32; // Ryzen APU CPU
        private const int ADL_DL_FANCTRL_SPEED_TYPE_PERCENT = 1;
        private const int ADL_DL_FANCTRL_SPEED_TYPE_RPM = 2;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate nint AdlMallocDelegate(int size);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Adl2MainControlCreateDelegate(AdlMallocDelegate callback, int enumConnectedOnly, out nint context);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Adl2MainControlDestroyDelegate(nint context);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Adl2AdapterNumberOfAdaptersGetDelegate(nint context, out int numAdapters);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Adl2AdapterAdapterInfoGetDelegate(nint context, nint infoBuf, int inputSize);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Adl2NewQueryPmLogDataGetDelegate(nint context, int adapterIndex, ref ADLPMLogDataOutput output);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Adl2OverdriveNTempGetDelegate(nint context, int adapterIndex, int tempType, out int tempMilliC);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Adl2OverdriveNFanGetDelegate(nint context, int adapterIndex, out ADLODNFanControl fanControl);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Adl2Overdrive5TempGetDelegate(nint context, int adapterIndex, int thermalControllerIndex, ref ADLTemperature temp);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Adl2Overdrive5FanGetDelegate(nint context, int adapterIndex, int thermalControllerIndex, ref ADLFanSpeedValue fanSpeed);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct AdapterInfo
        {
            public int Size;
            public int AdapterIndex;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string UDID;
            public int BusNumber;
            public int DeviceNumber;
            public int FunctionNumber;
            public int VendorID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AdapterName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string DisplayName;
            public int Present;
            public int Exist;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string DriverPath;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string DriverPathExt;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string PNPString;
            public int OSDisplayIndex;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ADLSingleSensorData
        {
            public int Supported;
            public int Value;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ADLPMLogDataOutput
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = ADL_PMLOG_MAX_SENSORS)]
            public ADLSingleSensorData[] Sensors;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ADLODNFanControl
        {
            public int Mode;
            public int FanControlMode;
            public int CurrentFanSpeedMode;
            public int CurrentFanSpeed;
            public int TargetFanSpeed;
            public int TargetTemperature;
            public int MinPerformanceClock;
            public int MinFanLimit;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ADLTemperature
        {
            public int Size;
            public int Temperature;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ADLFanSpeedValue
        {
            public int Size;
            public int SpeedType;
            public int FanSpeed;
            public int Flags;
        }

        private nint _libHandle;
        private nint _context;
        private bool _initAttempted;
        private bool _initialized;
        private AdlMallocDelegate? _mallocCallback;
        private readonly List<nint> _allocatedPtrs = [];
        private readonly List<(int Index, string Name)> _uniqueAdapters = [];

        private Adl2MainControlDestroyDelegate? _destroy;
        private Adl2NewQueryPmLogDataGetDelegate? _pmLogGet;
        private Adl2OverdriveNTempGetDelegate? _odnTempGet;
        private Adl2OverdriveNFanGetDelegate? _odnFanGet;
        private Adl2Overdrive5TempGetDelegate? _od5TempGet;
        private Adl2Overdrive5FanGetDelegate? _od5FanGet;

        private nint AdlMalloc(int size)
        {
            nint ptr = Marshal.AllocHGlobal(Math.Max(1, size));
            lock (_allocatedPtrs)
            {
                _allocatedPtrs.Add(ptr);
            }
            return ptr;
        }

        private bool EnsureInitialized()
        {
            if (_initAttempted) return _initialized;
            _initAttempted = true;

            try
            {
                if (!NativeLibrary.TryLoad("atiadlxx.dll", out _libHandle) &&
                    !NativeLibrary.TryLoad("atiadlxy.dll", out _libHandle))
                {
                    return false;
                }

                var create = GetExport<Adl2MainControlCreateDelegate>("ADL2_Main_Control_Create");
                _destroy = GetExport<Adl2MainControlDestroyDelegate>("ADL2_Main_Control_Destroy");
                var getCount = GetExport<Adl2AdapterNumberOfAdaptersGetDelegate>("ADL2_Adapter_NumberOfAdapters_Get");
                var getInfo = GetExport<Adl2AdapterAdapterInfoGetDelegate>("ADL2_Adapter_AdapterInfo_Get");
                _pmLogGet = GetExport<Adl2NewQueryPmLogDataGetDelegate>("ADL2_New_QueryPMLogData_Get");
                _odnTempGet = GetExport<Adl2OverdriveNTempGetDelegate>("ADL2_OverdriveN_Temperature_Get");
                _odnFanGet = GetExport<Adl2OverdriveNFanGetDelegate>("ADL2_OverdriveN_FanControl_Get");
                _od5TempGet = GetExport<Adl2Overdrive5TempGetDelegate>("ADL2_Overdrive5_Temperature_Get");
                _od5FanGet = GetExport<Adl2Overdrive5FanGetDelegate>("ADL2_Overdrive5_FanSpeed_Get");

                if (create is null || getCount is null || getInfo is null) return false;

                _mallocCallback = AdlMalloc;
                if (create(_mallocCallback, 1, out _context) != ADL_OK || _context == IntPtr.Zero)
                {
                    return false;
                }

                if (getCount(_context, out int count) == ADL_OK && count > 0)
                {
                    int structSize = Marshal.SizeOf<AdapterInfo>();
                    int totalBytes = structSize * count;
                    nint buf = Marshal.AllocHGlobal(totalBytes);
                    try
                    {
                        if (getInfo(_context, buf, totalBytes) == ADL_OK)
                        {
                            var seenBusDev = new HashSet<(int Bus, int Dev)>();
                            for (int i = 0; i < count; i++)
                            {
                                var info = Marshal.PtrToStructure<AdapterInfo>(IntPtr.Add(buf, i * structSize));
                                bool isAmd = info.VendorID is ADL_VENDOR_ID_DECIMAL or ADL_VENDOR_ID_HEX;
                                if (isAmd && seenBusDev.Add((info.BusNumber, info.DeviceNumber)))
                                {
                                    string name = string.IsNullOrWhiteSpace(info.AdapterName) ? "AMD Radeon" : info.AdapterName.Trim();
                                    _uniqueAdapters.Add((info.AdapterIndex, name));
                                }
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buf);
                    }
                }

                _initialized = _uniqueAdapters.Count > 0;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"AMD ADL2 init failed: {ex.Message}");
                _initialized = false;
            }

            return _initialized;
        }

        public void Sample(List<ThermalReading> temps, List<FanReading> fans)
        {
            if (!EnsureInitialized() || _context == IntPtr.Zero) return;

            try
            {
                int gpuNum = 0;
                foreach (var (adapterIdx, adapterName) in _uniqueAdapters)
                {
                    gpuNum++;
                    string gpuLabel = _uniqueAdapters.Count == 1 ? "GPU" : $"GPU {gpuNum}";
                    string fanLabel = _uniqueAdapters.Count == 1 ? "GPU Fan" : $"GPU {gpuNum} Fan";

                    bool gotTemp = false;
                    bool gotFan = false;

                    // 1. Overdrive 8 / PMLog (discrete RX 5000/6000/7000/9000 + Ryzen 6000/7000/8000/AI 300 APUs!)
                    if (_pmLogGet is not null)
                    {
                        var pmLog = new ADLPMLogDataOutput
                        {
                            Size = Marshal.SizeOf<ADLPMLogDataOutput>(),
                            Sensors = new ADLSingleSensorData[ADL_PMLOG_MAX_SENSORS]
                        };
                        if (_pmLogGet(_context, adapterIdx, ref pmLog) == ADL_OK && pmLog.Sensors is not null)
                        {
                            // Discrete GPU Edge or APU GFX temperature
                            var edge = pmLog.Sensors[ADL_PMLOG_TEMPERATURE_EDGE];
                            var gfx = pmLog.Sensors[ADL_PMLOG_TEMPERATURE_GFX];
                            if (edge.Supported != 0 && edge.Value is >= 5 and <= 125)
                            {
                                temps.Add(new ThermalReading(gpuLabel, edge.Value, "GPU", $"AMD ADL ({adapterName})"));
                                gotTemp = true;
                            }
                            else if (gfx.Supported != 0 && gfx.Value is >= 5 and <= 125)
                            {
                                temps.Add(new ThermalReading(gpuLabel, gfx.Value, "GPU", $"AMD ADL ({adapterName})"));
                                gotTemp = true;
                            }

                            var hotspot = pmLog.Sensors[ADL_PMLOG_TEMPERATURE_HOTSPOT];
                            if (hotspot.Supported != 0 && hotspot.Value is >= 5 and <= 130)
                            {
                                temps.Add(new ThermalReading($"{gpuLabel} Hot", hotspot.Value, "GPU", $"AMD ADL ({adapterName})", IsHeadline: !gotTemp));
                                gotTemp = true;
                            }

                            // Ryzen APU CPU & SoC temperatures exposed directly through ADL2 without needing Admin!
                            var cpu = pmLog.Sensors[ADL_PMLOG_TEMPERATURE_CPU];
                            if (cpu.Supported != 0 && cpu.Value is >= 5 and <= 125)
                            {
                                temps.Add(new ThermalReading("CPU", cpu.Value, "CPU", "AMD ADL (APU)"));
                            }

                            var soc = pmLog.Sensors[ADL_PMLOG_TEMPERATURE_SOC];
                            if (soc.Supported != 0 && soc.Value is >= 5 and <= 125)
                            {
                                temps.Add(new ThermalReading("SoC", soc.Value, "System", "AMD ADL (APU)"));
                            }

                            var fanRpm = pmLog.Sensors[ADL_PMLOG_FAN_RPM];
                            var fanPct = pmLog.Sensors[ADL_PMLOG_FAN_PERCENTAGE];
                            int? rpm = fanRpm.Supported != 0 && fanRpm.Value is >= 0 and <= 15000 ? fanRpm.Value : null;
                            int? pct = fanPct.Supported != 0 && fanPct.Value is >= 0 and <= 100 ? fanPct.Value : null;
                            if (rpm.HasValue || pct.HasValue)
                            {
                                fans.Add(new FanReading(fanLabel, rpm, pct, $"AMD ADL ({adapterName})"));
                                gotFan = true;
                            }
                        }
                    }

                    // 2. Overdrive N fallback
                    if (!gotTemp && _odnTempGet is not null &&
                        _odnTempGet(_context, adapterIdx, 1, out int milliC) == ADL_OK &&
                        milliC is >= 5000 and <= 125000)
                    {
                        temps.Add(new ThermalReading(gpuLabel, Math.Round(milliC / 1000.0, 1), "GPU", $"AMD ODN ({adapterName})"));
                        gotTemp = true;
                    }

                    if (!gotFan && _odnFanGet is not null && _odnFanGet(_context, adapterIdx, out var odnFan) == ADL_OK)
                    {
                        if (odnFan.CurrentFanSpeedMode == ADL_DL_FANCTRL_SPEED_TYPE_RPM && odnFan.CurrentFanSpeed is >= 0 and <= 15000)
                        {
                            fans.Add(new FanReading(fanLabel, odnFan.CurrentFanSpeed, null, $"AMD ODN ({adapterName})"));
                            gotFan = true;
                        }
                        else if (odnFan.CurrentFanSpeedMode == ADL_DL_FANCTRL_SPEED_TYPE_PERCENT && odnFan.CurrentFanSpeed is >= 0 and <= 100)
                        {
                            fans.Add(new FanReading(fanLabel, null, odnFan.CurrentFanSpeed, $"AMD ODN ({adapterName})"));
                            gotFan = true;
                        }
                    }

                    // 3. Overdrive 5 legacy fallback
                    if (!gotTemp && _od5TempGet is not null)
                    {
                        var od5Temp = new ADLTemperature { Size = Marshal.SizeOf<ADLTemperature>() };
                        if (_od5TempGet(_context, adapterIdx, 0, ref od5Temp) == ADL_OK && od5Temp.Temperature is >= 5000 and <= 125000)
                        {
                            temps.Add(new ThermalReading(gpuLabel, Math.Round(od5Temp.Temperature / 1000.0, 1), "GPU", $"AMD OD5 ({adapterName})"));
                        }
                    }

                    if (!gotFan && _od5FanGet is not null)
                    {
                        var od5Rpm = new ADLFanSpeedValue { Size = Marshal.SizeOf<ADLFanSpeedValue>(), SpeedType = ADL_DL_FANCTRL_SPEED_TYPE_RPM };
                        var od5Pct = new ADLFanSpeedValue { Size = Marshal.SizeOf<ADLFanSpeedValue>(), SpeedType = ADL_DL_FANCTRL_SPEED_TYPE_PERCENT };
                        int? rpm = _od5FanGet(_context, adapterIdx, 0, ref od5Rpm) == ADL_OK && od5Rpm.FanSpeed is >= 0 and <= 15000 ? od5Rpm.FanSpeed : null;
                        int? pct = _od5FanGet(_context, adapterIdx, 0, ref od5Pct) == ADL_OK && od5Pct.FanSpeed is >= 0 and <= 100 ? od5Pct.FanSpeed : null;
                        if (rpm.HasValue || pct.HasValue)
                        {
                            fans.Add(new FanReading(fanLabel, rpm, pct, $"AMD OD5 ({adapterName})"));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"AMD ADL2 telemetry sample error: {ex.Message}");
            }
        }

        private T? GetExport<T>(string name) where T : Delegate
        {
            if (_libHandle == IntPtr.Zero || !NativeLibrary.TryGetExport(_libHandle, name, out nint ptr))
                return null;
            return Marshal.GetDelegateForFunctionPointer<T>(ptr);
        }

        public void Dispose()
        {
            if (_context != IntPtr.Zero)
            {
                try { _destroy?.Invoke(_context); } catch { }
                _context = IntPtr.Zero;
            }
            _initialized = false;

            lock (_allocatedPtrs)
            {
                foreach (nint ptr in _allocatedPtrs)
                {
                    try { Marshal.FreeHGlobal(ptr); } catch { }
                }
                _allocatedPtrs.Clear();
            }

            if (_libHandle != IntPtr.Zero)
            {
                try { NativeLibrary.Free(_libHandle); } catch { }
                _libHandle = IntPtr.Zero;
            }
        }
    }
}
