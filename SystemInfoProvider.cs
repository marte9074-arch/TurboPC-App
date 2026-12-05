using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;

namespace TurboPC_App;

internal sealed record CpuInfo(string Name, int Cores, int Threads, uint MaxClockMhz, uint CurrentClockMhz);
internal sealed record GpuInfo(string Name, string DriverVersion, string VideoProcessor, ulong VramBytes);
internal sealed record RamModule(string Manufacturer, ulong CapacityBytes, uint SpeedMhz);
internal sealed record RamInfo(double TotalGb, double UsedGb, double FreeGb, double UsagePercent, IReadOnlyList<RamModule> Modules);
internal sealed record DiskInfo(string Root, string Label, double TotalGb, double FreeGb, double UsedPercent, string Format, string DriveType);
internal sealed record NetworkInfo(string Name, string Ip, string Mac);
internal sealed record SystemDetails(
    string Motherboard,
    string Bios,
    string Windows,
    string Uptime,
    int RefreshRate,
    IReadOnlyList<NetworkInfo> Networks);

internal static class SystemInfoProvider
{
    private const double Gb = 1024.0 * 1024.0 * 1024.0;

    public static CpuInfo ReadCpu()
    {
        string name = "CPU desconocida";
        int cores = 0, threads = 0;
        uint maxClock = 0, currentClock = 0;

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, CurrentClockSpeed FROM Win32_Processor");

            foreach (ManagementObject mo in searcher.Get())
            {
                name = (mo["Name"]?.ToString() ?? name).Trim();
                cores = Convert.ToInt32(mo["NumberOfCores"] ?? 0);
                threads = Convert.ToInt32(mo["NumberOfLogicalProcessors"] ?? 0);
                maxClock = Convert.ToUInt32(Safe(mo["MaxClockSpeed"]));
                currentClock = Convert.ToUInt32(Safe(mo["CurrentClockSpeed"]));
                break;
            }
        }
        catch
        {
            // WMI no disponible.
        }

        return new CpuInfo(name, cores, threads, maxClock, currentClock);
    }

    public static IReadOnlyList<GpuInfo> ReadGpus()
    {
        var list = new List<GpuInfo>();

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, DriverVersion, VideoProcessor, AdapterRAM FROM Win32_VideoController");

            foreach (ManagementObject mo in searcher.Get())
            {
                string name = (mo["Name"]?.ToString() ?? "GPU desconocida").Trim();
                string driver = mo["DriverVersion"]?.ToString() ?? "—";
                string processor = mo["VideoProcessor"]?.ToString() ?? "—";
                ulong vram = Convert.ToUInt64(Safe(mo["AdapterRAM"]));

                ulong registryVram = ReadVramFromRegistry(name);
                if (registryVram > vram)
                {
                    vram = registryVram;
                }

                list.Add(new GpuInfo(name, driver, processor, vram));
            }
        }
        catch
        {
            // Sin información de GPU.
        }

        return list;
    }

    private static ulong ReadVramFromRegistry(string gpuName)
    {
        try
        {
            using var video = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Video");
            if (video is null) return 0;

            foreach (string guid in video.GetSubKeyNames())
            {
                using var guidKey = video.OpenSubKey(guid);
                using var pnp = guidKey?.OpenSubKey("0000");
                if (pnp is null) continue;

                if (!string.Equals(pnp.GetValue("DriverDesc")?.ToString(), gpuName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                object? raw = pnp.GetValue("HardwareInformation.qwMemorySize");
                if (raw is null) continue;

                return raw switch
                {
                    long l => (ulong)l,
                    int i => (ulong)i,
                    byte[] bytes when bytes.Length >= 8 => BitConverter.ToUInt64(bytes, 0),
                    _ => 0
                };
            }
        }
        catch
        {
            // Sin acceso al registro.
        }

        return 0;
    }

    public static double? ReadTemperature()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\WMI",
                "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");

            double? highest = null;

            foreach (ManagementObject mo in searcher.Get())
            {
                try
                {
                    // El valor llega en décimas de Kelvin.
                    double kelvin = Convert.ToDouble(mo["CurrentTemperature"]) / 10.0;
                    double celsius = kelvin - 273.15;

                    if (celsius > 0 && celsius < 150)
                    {
                        highest = highest is null ? celsius : Math.Max(highest.Value, celsius);
                    }
                }
                catch
                {
                    // Zona térmica no válida.
                }
            }

            return highest;
        }
        catch
        {
            // El hardware no expone temperatura por WMI.
            return null;
        }
    }

    public static RamInfo ReadRam()
    {
        var status = NativeMethods.MEMORYSTATUSEX.Create();
        double totalGb = 0, freeGb = 0, usedGb = 0, usedPct = 0;

        if (NativeMethods.GlobalMemoryStatusEx(ref status))
        {
            totalGb = status.ullTotalPhys / Gb;
            freeGb = status.ullAvailPhys / Gb;
            usedGb = totalGb - freeGb;
            usedPct = status.dwMemoryLoad;
        }

        var modules = new List<RamModule>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Manufacturer, Capacity, Speed FROM Win32_PhysicalMemory");

            foreach (ManagementObject mo in searcher.Get())
            {
                modules.Add(new RamModule(
                    mo["Manufacturer"]?.ToString()?.Trim() ?? "—",
                    Convert.ToUInt64(Safe(mo["Capacity"])),
                    Convert.ToUInt32(Safe(mo["Speed"]))));
            }
        }
        catch
        {
            // Sin datos de módulos.
        }

        return new RamInfo(totalGb, usedGb, freeGb, usedPct, modules);
    }

    public static SystemDetails ReadSystemDetails()
    {
        string board = "—", bios = "—", windows = "—";
        int refresh = 0;
        var networks = new List<NetworkInfo>();

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Manufacturer, Product FROM Win32_BaseBoard");
            foreach (ManagementObject mo in searcher.Get())
            {
                board = $"{mo["Manufacturer"]} {mo["Product"]}".Trim();
                if (string.IsNullOrWhiteSpace(board)) board = "—";
                break;
            }
        }
        catch
        {
            // Placa no disponible.
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Manufacturer, SMBIOSBIOSVersion FROM Win32_BIOS");
            foreach (ManagementObject mo in searcher.Get())
            {
                string version = mo["SMBIOSBIOSVersion"]?.ToString()?.Trim() ?? string.Empty;
                string maker = mo["Manufacturer"]?.ToString()?.Trim() ?? string.Empty;
                bios = string.IsNullOrWhiteSpace(version)
                    ? (string.IsNullOrWhiteSpace(maker) ? "—" : maker)
                    : version;
                break;
            }
        }
        catch
        {
            // BIOS no disponible.
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Caption, BuildNumber FROM Win32_OperatingSystem");
            foreach (ManagementObject mo in searcher.Get())
            {
                string caption = mo["Caption"]?.ToString()?.Trim() ?? "Windows";
                string build = mo["BuildNumber"]?.ToString() ?? "—";
                windows = $"{caption} · compilación {build}";
                break;
            }
        }
        catch
        {
            // Sistema operativo no disponible.
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT CurrentRefreshRate FROM Win32_VideoController");
            foreach (ManagementObject mo in searcher.Get())
            {
                int rate = Convert.ToInt32(Safe(mo["CurrentRefreshRate"]));
                if (rate > refresh) refresh = rate;
            }
        }
        catch
        {
            // Tasa de refresco no disponible.
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Description, IPAddress, MACAddress FROM Win32_NetworkAdapterConfiguration WHERE IPEnabled = True");
            foreach (ManagementObject mo in searcher.Get())
            {
                string name = mo["Description"]?.ToString()?.Trim() ?? "Adaptador de red";
                string mac = mo["MACAddress"]?.ToString() ?? "—";
                string ip = "—";

                if (mo["IPAddress"] is string[] addresses)
                {
                    var valid = addresses.Where(a => !string.IsNullOrWhiteSpace(a)).ToArray();
                    if (valid.Length > 0) ip = string.Join(", ", valid);
                }

                networks.Add(new NetworkInfo(name, ip, mac));
            }
        }
        catch
        {
            // Adaptadores de red no disponibles.
        }

        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        string uptimeText = uptime.Days > 0
            ? $"{uptime.Days} d {uptime.Hours} h {uptime.Minutes} min"
            : $"{uptime.Hours} h {uptime.Minutes} min";

        return new SystemDetails(board, bios, windows, uptimeText, refresh, networks);
    }

    public static IReadOnlyList<DiskInfo> ReadDisks()
    {
        var list = new List<DiskInfo>();

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady) continue;

                double totalGb = drive.TotalSize / Gb;
                double freeGb = drive.AvailableFreeSpace / Gb;
                double usedPct = totalGb > 0 ? (totalGb - freeGb) / totalGb * 100.0 : 0;

                list.Add(new DiskInfo(
                    drive.RootDirectory.FullName,
                    string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Disco local" : drive.VolumeLabel,
                    totalGb,
                    freeGb,
                    usedPct,
                    drive.DriveFormat,
                    drive.DriveType.ToString()));
            }
            catch
            {
                // Unidad no accesible.
            }
        }

        return list;
    }

    private static object Safe(object? value) => value ?? 0;
}
