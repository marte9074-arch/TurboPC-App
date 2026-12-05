using System;
using System.Collections.Generic;

namespace TurboPC_App;

internal sealed class PcSnapshot
{
    public long Time { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public string Host { get; set; } = Environment.MachineName;
    public PcCpu? Cpu { get; set; }
    public PcGpu? Gpu { get; set; }
    public List<PcGpu> Gpus { get; set; } = new();
    public PcRam? Ram { get; set; }
    public PcTemp? Temp { get; set; }
    public List<PcDisk> Disks { get; set; } = new();
    public List<PcProc> Processes { get; set; } = new();
    public PcSys? Sys { get; set; }
    public List<PcNet> Network { get; set; } = new();
}

internal sealed class PcCpu
{
    public string Name { get; set; } = "";
    public int Cores { get; set; }
    public int Threads { get; set; }
    public double Usage { get; set; }
}

internal sealed class PcGpu
{
    public string Name { get; set; } = "";
    public double? Load { get; set; }
    public double? Temp { get; set; }
    public double? ClockMhz { get; set; }
    public double? MemoryUsedMb { get; set; }
    public double? MemoryTotalMb { get; set; }
}

internal sealed class PcRam
{
    public double TotalGb { get; set; }
    public double UsedGb { get; set; }
    public double Percent { get; set; }
}

internal sealed class PcTemp
{
    public double? Celsius { get; set; }
    public string Source { get; set; } = "";
    public bool Approximate { get; set; }
}

internal sealed class PcDisk
{
    public string Root { get; set; } = "";
    public string Label { get; set; } = "";
    public double TotalGb { get; set; }
    public double FreeGb { get; set; }
    public double Percent { get; set; }
    public string Format { get; set; } = "";
    public string DriveType { get; set; } = "";
}

internal sealed class PcProc
{
    public string Name { get; set; } = "";
    public long MemoryBytes { get; set; }
}

internal sealed class PcSys
{
    public string Windows { get; set; } = "";
    public string Uptime { get; set; } = "";
    public string Board { get; set; } = "";
    public string Bios { get; set; } = "";
    public int RefreshRate { get; set; }
}

internal sealed class PcNet
{
    public string Name { get; set; } = "";
    public string Ip { get; set; } = "";
    public string Mac { get; set; } = "";
}
