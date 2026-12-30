using System.Diagnostics;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using NothingExplorer.Core.Helpers;

namespace NothingExplorer.Native;

public sealed record HardwareTelemetrySnapshot
{
    // CPU
    public string CpuName { get; init; } = "CPU";
    public double CpuLoadPercent { get; init; }
    public string CpuClockAndCores { get; init; } = string.Empty;
    public string CpuTempText { get; init; } = "TEMP: N/A";
    public bool CpuIsHot { get; init; }

    // RAM
    public double RamLoadPercent { get; init; }
    public string RamUsedTotalText { get; init; } = "—";
    public string RamDetailsText { get; init; } = "—";

    // GPU
    public string GpuName { get; init; } = "GPU";
    public double GpuLoadPercent { get; init; }
    public string GpuVramText { get; init; } = "—";
    public string GpuTempText { get; init; } = "TEMP: N/A";
    public bool GpuIsHot { get; init; }

    // Network
    public string NetAdapterName { get; init; } = "NETWORK";
    public string NetDownText { get; init; } = "↓ 0 B/s";
    public string NetUpText { get; init; } = "↑ 0 B/s";
    public string NetIpAndLinkText { get; init; } = "OFFLINE";
    public double NetActivityRatio { get; init; }
}

/// <summary>
/// Ultra-lightweight native hardware telemetry reader:
/// - CPU: Win32 GetSystemTimes + Registry processor string/clock + WMI ACPI thermal zone
/// - RAM: Win32 GlobalMemoryStatusEx (used/total/available/committed)
/// - GPU: Native NVML (nvml.dll — exact load, VRAM, and °C temp without Admin!) + WMI/PDH fallback
/// - Network: System.Net.NetworkInformation live RX/TX deltas, link speed, and local IPv4
/// </summary>
public sealed class SystemTelemetryService : IDisposable
{
    // ==================== WIN32 CPU & MEMORY ====================
    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint Low;
        public uint High;
        public ulong ToUInt64() => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    // ==================== NVIDIA NVML (Exact GPU Temp, Load & VRAM without Admin) ====================
    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlInit_v2();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlShutdown();

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetTemperature(IntPtr device, uint sensorType, out uint temp);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);

    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);

    // ==================== STATE ====================
    private readonly string _cpuName;
    private readonly string _cpuClockAndCores;
    private readonly bool _nvmlAvailable;
    private readonly IntPtr _nvmlDevice;
    private readonly string _gpuFallbackName;
    private readonly ulong _gpuFallbackVram;

    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuSample;

    private long _prevRxBytes;
    private long _prevTxBytes;
    private DateTime _prevNetTimeUtc;
    private bool _hasNetSample;

    public SystemTelemetryService()
    {
        (_cpuName, _cpuClockAndCores) = ReadCpuStaticInfo();
        (_nvmlAvailable, _nvmlDevice, _gpuFallbackName, _gpuFallbackVram) = InitGpuInfo();
        SampleCpuLoad();
    }

    public HardwareTelemetrySnapshot Sample()
    {
        double cpuLoad = SampleCpuLoad();
        double? cpuTemp = TryReadCpuTempCelsius();

        var (ramPct, ramUsedTotal, ramDetails) = SampleMemory();
        var (gpuName, gpuLoad, gpuVram, gpuTemp) = SampleGpu();
        var (netName, netDown, netUp, netInfo, netRatio) = SampleNetwork();

        return new HardwareTelemetrySnapshot
        {
            CpuName = _cpuName,
            CpuLoadPercent = cpuLoad,
            CpuClockAndCores = _cpuClockAndCores,
            CpuTempText = cpuTemp.HasValue ? $"{cpuTemp.Value:0}°C" : "TEMP N/A",
            CpuIsHot = cpuLoad >= 85 || (cpuTemp.HasValue && cpuTemp.Value >= 82),

            RamLoadPercent = ramPct,
            RamUsedTotalText = ramUsedTotal,
            RamDetailsText = ramDetails,

            GpuName = gpuName,
            GpuLoadPercent = gpuLoad,
            GpuVramText = gpuVram,
            GpuTempText = gpuTemp.HasValue ? $"{gpuTemp.Value:0}°C" : "TEMP N/A",
            GpuIsHot = gpuLoad >= 85 || (gpuTemp.HasValue && gpuTemp.Value >= 82),

            NetAdapterName = netName,
            NetDownText = netDown,
            NetUpText = netUp,
            NetIpAndLinkText = netInfo,
            NetActivityRatio = netRatio
        };
    }

    private static (string Name, string ClockAndCores) ReadCpuStaticInfo()
    {
        string name = "PROCESSOR";
        double ghz = 0;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("ProcessorNameString") is string rawName)
            {
                name = rawName
                    .Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("(TM)", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("CPU", "", StringComparison.OrdinalIgnoreCase)
                    .Trim();
                while (name.Contains("  ", StringComparison.Ordinal))
                {
                    name = name.Replace("  ", " ", StringComparison.Ordinal);
                }
            }

            if (key?.GetValue("~MHz") is int mhz && mhz > 0)
            {
                ghz = mhz / 1000.0;
            }
        }
        catch { }

        var clock = ghz > 0 ? $"{ghz:0.00} GHz  ·  {Environment.ProcessorCount}T" : $"{Environment.ProcessorCount} THREADS";
        return (name, clock);
    }

    private double SampleCpuLoad()
    {
        if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            return 0;
        }

        ulong idle = idleFt.ToUInt64();
        ulong kernel = kernelFt.ToUInt64();
        ulong user = userFt.ToUInt64();

        if (!_hasCpuSample)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasCpuSample = true;
            return 0;
        }

        ulong idleDelta = idle - _prevIdle;
        ulong totalDelta = (kernel - _prevKernel) + (user - _prevUser);

        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        if (totalDelta == 0) return 0;
        double load = (1.0 - ((double)idleDelta / totalDelta)) * 100.0;
        return Math.Clamp(load, 0, 100);
    }

    private static double? TryReadCpuTempCelsius()
    {
        try
        {
            // Method 1: Standard ACPI Thermal Zone (works when elevated or supported by OEM BIOS)
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            foreach (var obj in searcher.Get())
            {
                var raw = Convert.ToDouble(obj["CurrentTemperature"]);
                var celsius = (raw / 10.0) - 273.15;
                if (celsius is > 10 and < 120)
                {
                    return celsius;
                }
            }
        }
        catch { }

        try
        {
            // Method 2: Non-admin CIMV2 ThermalZoneInformation fallback
            using var searcher = new ManagementObjectSearcher(@"root\CIMV2", "SELECT HighPrecisionTemperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            foreach (var obj in searcher.Get())
            {
                var raw = Convert.ToDouble(obj["HighPrecisionTemperature"]);
                var celsius = (raw / 10.0) - 273.15;
                if (celsius is > 10 and < 120)
                {
                    return celsius;
                }
            }
        }
        catch { }

        return null;
    }

    private static (double Percent, string UsedTotal, string Details) SampleMemory()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem))
        {
            return (0, "—", "—");
        }

        ulong used = mem.ullTotalPhys - mem.ullAvailPhys;
        double usedGb = used / (1024.0 * 1024.0 * 1024.0);
        double totalGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
        double availGb = mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
        double commitUsedGb = (mem.ullTotalPageFile - mem.ullAvailPageFile) / (1024.0 * 1024.0 * 1024.0);

        return (
            mem.dwMemoryLoad,
            $"{usedGb:F1} / {totalGb:F1} GB",
            $"{availGb:F1} GB FREE  ·  COMMIT {commitUsedGb:F1} GB");
    }

    private static (bool NvmlOk, IntPtr Device, string FallbackName, ulong FallbackVram) InitGpuInfo()
    {
        // Try NVIDIA NVML first (instant, zero-Admin, full temp + VRAM + core load!)
        try
        {
            if (nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out var dev) == 0)
            {
                var nameBuf = new byte[96];
                string gpuName = "NVIDIA GPU";
                if (nvmlDeviceGetName(dev, nameBuf, (uint)nameBuf.Length) == 0)
                {
                    int nul = Array.IndexOf(nameBuf, (byte)0);
                    gpuName = System.Text.Encoding.ASCII.GetString(nameBuf, 0, nul >= 0 ? nul : nameBuf.Length).Trim();
                }

                return (true, dev, gpuName, 0);
            }
        }
        catch
        {
            // nvml.dll not present (non-NVIDIA GPU) — fallback to WMI VideoController.
        }

        string fallbackName = "GPU ADAPTER";
        ulong maxVram = 0;
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController");
            foreach (var obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString()?.Trim();
                var ram = obj["AdapterRAM"] is not null ? Convert.ToUInt64(obj["AdapterRAM"]) : 0UL;
                if (!string.IsNullOrWhiteSpace(name) && (ram >= maxVram || fallbackName == "GPU ADAPTER"))
                {
                    fallbackName = name;
                    maxVram = ram;
                }
            }
        }
        catch { }

        return (false, IntPtr.Zero, fallbackName, maxVram);
    }

    private (string Name, double LoadPercent, string VramText, double? TempC) SampleGpu()
    {
        if (_nvmlAvailable && _nvmlDevice != IntPtr.Zero)
        {
            try
            {
                double load = 0;
                if (nvmlDeviceGetUtilizationRates(_nvmlDevice, out var util) == 0)
                {
                    load = Math.Clamp(util.Gpu, 0, 100);
                }

                double? temp = null;
                if (nvmlDeviceGetTemperature(_nvmlDevice, 0, out var t) == 0)
                {
                    temp = t;
                }

                string vram = "—";
                if (nvmlDeviceGetMemoryInfo(_nvmlDevice, out var mem) == 0 && mem.Total > 0)
                {
                    double usedGb = mem.Used / (1024.0 * 1024.0 * 1024.0);
                    double totalGb = mem.Total / (1024.0 * 1024.0 * 1024.0);
                    vram = $"VRAM {usedGb:F1} / {totalGb:F1} GB";
                }

                return (_gpuFallbackName, load, vram, temp);
            }
            catch { }
        }

        var fallbackVramText = _gpuFallbackVram > 0
            ? $"VRAM {FormattingHelper.FormatBytes((long)_gpuFallbackVram)}"
            : "INTEGRATED / SHARED";

        return (_gpuFallbackName, 0, fallbackVramText, null);
    }

    private (string AdapterName, string DownText, string UpText, string IpAndLink, double ActivityRatio) SampleNetwork()
    {
        try
        {
            NetworkInterface? primaryPhysical = null;
            NetworkInterface? fallbackAny = null;
            long totalRx = 0;
            long totalTx = 0;

            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                bool isVirtual = IsVirtualOrTunnelAdapter(nic);
                fallbackAny ??= nic;

                if (!isVirtual)
                {
                    var stats = nic.GetIPv4Statistics();
                    totalRx += stats.BytesReceived;
                    totalTx += stats.BytesSent;

                    if (primaryPhysical is null || nic.Speed > primaryPhysical.Speed)
                    {
                        primaryPhysical = nic;
                    }
                }
            }

            var primary = primaryPhysical ?? fallbackAny;
            if (primaryPhysical is null && fallbackAny is not null)
            {
                var stats = fallbackAny.GetIPv4Statistics();
                totalRx = stats.BytesReceived;
                totalTx = stats.BytesSent;
            }

            var now = DateTime.UtcNow;
            double downBps = 0;
            double upBps = 0;

            if (_hasNetSample)
            {
                var elapsed = (now - _prevNetTimeUtc).TotalSeconds;
                if (elapsed > 0.1)
                {
                    downBps = Math.Max(0, (totalRx - _prevRxBytes) / elapsed);
                    upBps = Math.Max(0, (totalTx - _prevTxBytes) / elapsed);
                }
            }

            _prevRxBytes = totalRx;
            _prevTxBytes = totalTx;
            _prevNetTimeUtc = now;
            _hasNetSample = true;

            if (primary is null)
            {
                return ("NO NETWORK", "↓ 0 B/s", "↑ 0 B/s", "DISCONNECTED", 0);
            }

            var ip = primary.GetIPProperties().UnicastAddresses
                .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "NO IP";

            var linkMbps = primary.Speed > 0 ? primary.Speed / 1_000_000.0 : 0;
            var linkText = linkMbps >= 1000 ? $"{linkMbps / 1000.0:0.#} Gbps" : $"{linkMbps:0} Mbps";

            // Scale segmented bar logarithmically against 50 MB/s peak for responsive visual feedback
            double totalBytesPerSec = downBps + upBps;
            double ratio = totalBytesPerSec > 0
                ? Math.Clamp(Math.Log10(1 + (totalBytesPerSec / 10240.0)) / 3.7, 0.05, 1.0)
                : 0.0;

            return (
                primary.Name.ToUpperInvariant(),
                $"↓ {FormattingHelper.FormatBytes((long)downBps)}/s",
                $"↑ {FormattingHelper.FormatBytes((long)upBps)}/s",
                $"{ip}  ·  {linkText}",
                ratio);
        }
        catch
        {
            return ("NETWORK", "↓ 0 B/s", "↑ 0 B/s", "UNAVAILABLE", 0);
        }
    }

    private static bool IsVirtualOrTunnelAdapter(NetworkInterface nic)
    {
        var combined = $"{nic.Name} {nic.Description}";
        return combined.Contains("TUN", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("TAP", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("vEthernet", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("Wintun", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("WireGuard", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
               combined.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (_nvmlAvailable)
        {
            try { nvmlShutdown(); } catch { }
        }
    }
}
