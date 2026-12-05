using System;
using System.Collections.Generic;

namespace TurboPCMobile;

public sealed class MobileSnapshot
{
    public HealthStats Health { get; set; } = new();
    public BatteryStats Battery { get; set; } = new();
    public StorageStats Storage { get; set; } = new();
    public MemoryStats Memory { get; set; } = new();
    public DeviceStats Device { get; set; } = new();
    public CpuStats Cpu { get; set; } = new();
    public GpuStats Gpu { get; set; } = new();
    public NetworkStats Network { get; set; } = new();
    public RootStatus Root { get; set; } = new();
    public List<ThermalSensor> Thermal { get; set; } = new();
    public List<FrequencyPoint> GpuFrequencies { get; set; } = new();
    public List<DiskMount> Mounts { get; set; } = new();
    public List<string> Alerts { get; set; } = new();
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class HealthStats
{
    public int Score { get; set; }
    public string Status { get; set; } = "";
    public string ColorHex { get; set; } = "#34D399";
    public string Summary { get; set; } = "";
}

public sealed class BatteryStats
{
    public int Percent { get; set; }
    public bool Charging { get; set; }
    public bool PluggedAc { get; set; }
    public bool PluggedUsb { get; set; }
    public bool PluggedWireless { get; set; }
    public string Status { get; set; } = "";
    public double? TempC { get; set; }
    public int? VoltageMv { get; set; }
    public double? CurrentMa { get; set; }
    public double? PowerW { get; set; }
    public string Health { get; set; } = "";
    public string Technology { get; set; } = "";
    public int? CycleCount { get; set; }
    public long? ChargeCounterUah { get; set; }
    public long? ChargeFullUah { get; set; }
}

public sealed class StorageStats
{
    public long TotalBytes { get; set; }
    public long AvailableBytes { get; set; }
    public long UsedBytes { get; set; }
    public double Percent { get; set; }
    public long CacheBytes { get; set; }
}

public sealed class MemoryStats
{
    public long TotalBytes { get; set; }
    public long AvailableBytes { get; set; }
    public long UsedBytes { get; set; }
    public long CachedBytes { get; set; }
    public long SwapTotalBytes { get; set; }
    public long SwapUsedBytes { get; set; }
    public double Percent { get; set; }
}

public sealed class DeviceStats
{
    public string Manufacturer { get; set; } = "";
    public string Brand { get; set; } = "";
    public string Model { get; set; } = "";
    public string Device { get; set; } = "";
    public string Product { get; set; } = "";
    public string Board { get; set; } = "";
    public string Hardware { get; set; } = "";
    public string Soc { get; set; } = "";
    public string AndroidRelease { get; set; } = "";
    public int Api { get; set; }
    public string Kernel { get; set; } = "";
    public string BuildId { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string SecurityPatch { get; set; } = "";
    public string Abi { get; set; } = "";
    public string Selinux { get; set; } = "";
    public long UptimeMs { get; set; }
}

public sealed class CpuStats
{
    public string Model { get; set; } = "";
    public string Hardware { get; set; } = "";
    public string Architecture { get; set; } = "";
    public int Cores { get; set; }
    public double AverageUsage { get; set; }
    public bool HasUsage { get; set; }
    public List<CoreStats> CoreList { get; set; } = new();
}

public sealed class CoreStats
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public long CurrentKhz { get; set; }
    public long MinKhz { get; set; }
    public long MaxKhz { get; set; }
    public string Governor { get; set; } = "";
    public double UsagePct { get; set; }
    public bool HasUsage { get; set; }
}

public sealed class GpuStats
{
    public string Model { get; set; } = "";
    public long CurrentKhz { get; set; }
    public long MinKhz { get; set; }
    public long MaxKhz { get; set; }
    public string Governor { get; set; } = "";
    public double LoadPct { get; set; }
    public bool HasLoad { get; set; }
    public double? TempC { get; set; }
}

public sealed class FrequencyPoint
{
    public string Name { get; set; } = "";
    public long CurrentHz { get; set; }
    public long MinHz { get; set; }
    public long MaxHz { get; set; }
    public string Governor { get; set; } = "";
}

public sealed class ThermalSensor
{
    public string Zone { get; set; } = "";
    public string Name { get; set; } = "";
    public double TempC { get; set; }
    public int Count { get; set; } = 1;
    public long Raw { get; set; }
}

public sealed class NetworkStats
{
    public string Type { get; set; } = "";
    public string IpAddress { get; set; } = "—";
    public bool HasInternet { get; set; }
}

public sealed class RootStatus
{
    public bool Checked { get; set; }
    public bool Available { get; set; }
    public string Message { get; set; } = "No comprobado";
    public string Mode { get; set; } = "";
}

public sealed class DiskMount
{
    public string FileSystem { get; set; } = "";
    public string MountPoint { get; set; } = "";
    public long TotalBytes { get; set; }
    public long UsedBytes { get; set; }
    public long AvailableBytes { get; set; }
    public double Percent { get; set; }
}
