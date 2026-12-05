using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Net;
using Android.OS;
using Android.Opengl;
using Android.Provider;

namespace TurboPCMobile;

public sealed class DeviceProbe
{
    private static string? _glRenderer;
    private static bool _glRendererChecked;

    private readonly Activity _activity;
    private readonly RootShell _root;
    private Dictionary<int, (long Total, long Idle)> _lastCpuTicks = new();

    public DeviceProbe(Activity activity, RootShell root)
    {
        _activity = activity;
        _root = root;
    }

    public void ResetRoot()
    {
        _root.Reset();
    }

    public async Task<MobileSnapshot> CollectAsync(bool allowRoot)
    {
        var snapshot = await Task.Run(CollectBasic).ConfigureAwait(false);

        if (allowRoot)
        {
            snapshot.Root = await _root.EnsureAvailableAsync().ConfigureAwait(false);
        }
        else
        {
            snapshot.Root = _root.Status();
        }

        if (snapshot.Root.Available)
        {
            await FillWithRootAsync(snapshot).ConfigureAwait(false);
        }
        else
        {
            FillWithoutRoot(snapshot);
        }

        ComputeHealth(snapshot);
        snapshot.UpdatedAt = DateTimeOffset.Now;
        return snapshot;
    }

    private MobileSnapshot CollectBasic()
    {
        var snapshot = new MobileSnapshot();
        CollectBattery(snapshot);
        CollectStorage(snapshot);
        CollectMemory(snapshot);
        CollectDevice(snapshot);
        CollectNetwork(snapshot);
        CollectCpuInfo(snapshot.Cpu);
        if (string.IsNullOrWhiteSpace(snapshot.Device.Soc))
        {
            snapshot.Device.Soc = !string.IsNullOrWhiteSpace(snapshot.Cpu.Hardware)
                ? snapshot.Cpu.Hardware
                : snapshot.Device.Hardware;
        }
        return snapshot;
    }

    private void CollectBattery(MobileSnapshot snapshot)
    {
        try
        {
            var batteryIntent = _activity.RegisterReceiver(null, new IntentFilter(Intent.ActionBatteryChanged));
            if (batteryIntent is null)
            {
                return;
            }

            int level = batteryIntent.GetIntExtra(BatteryManager.ExtraLevel, 0);
            int scale = Math.Max(1, batteryIntent.GetIntExtra(BatteryManager.ExtraScale, 100));
            snapshot.Battery.Percent = (int)Math.Round(level * 100.0 / scale);

            int status = batteryIntent.GetIntExtra(BatteryManager.ExtraStatus, -1);
            snapshot.Battery.Charging = status == (int)BatteryStatus.Charging || status == (int)BatteryStatus.Full;
            snapshot.Battery.Status = status switch
            {
                (int)BatteryStatus.Charging => "Cargando",
                (int)BatteryStatus.Discharging => "Descargando",
                (int)BatteryStatus.Full => "Completa",
                (int)BatteryStatus.NotCharging => "Sin carga",
                _ => "Desconocido"
            };

            int plugged = batteryIntent.GetIntExtra(BatteryManager.ExtraPlugged, 0);
            snapshot.Battery.PluggedAc = (plugged & 1) != 0;
            snapshot.Battery.PluggedUsb = (plugged & 2) != 0;
            snapshot.Battery.PluggedWireless = (plugged & 4) != 0;

            int temperature = batteryIntent.GetIntExtra(BatteryManager.ExtraTemperature, int.MinValue);
            if (temperature != int.MinValue)
            {
                snapshot.Battery.TempC = temperature / 10.0;
            }

            int voltage = batteryIntent.GetIntExtra(BatteryManager.ExtraVoltage, -1);
            if (voltage > 0)
            {
                snapshot.Battery.VoltageMv = voltage;
            }

            int health = batteryIntent.GetIntExtra(BatteryManager.ExtraHealth, -1);
            snapshot.Battery.Health = health switch
            {
                2 => "Buena",
                3 => "Sobrecalentamiento",
                4 => "Muerta",
                5 => "Sobrevoltaje",
                6 => "Fallo",
                7 => "Frío",
                _ => "Desconocida"
            };

            snapshot.Battery.Technology = batteryIntent.GetStringExtra(BatteryManager.ExtraTechnology) ?? "";
        }
        catch
        {
        }

        TryBatteryProperties(snapshot.Battery);

        if (snapshot.Battery.VoltageMv is int mv && snapshot.Battery.CurrentMa is double ma)
        {
            snapshot.Battery.PowerW = Math.Abs(mv / 1000.0 * ma / 1000.0);
        }
    }

    private void TryBatteryProperties(BatteryStats battery)
    {
        try
        {
            var manager = (BatteryManager?)_activity.GetSystemService(Context.BatteryService);
            if (manager is null)
            {
                return;
            }

            long currentNow = manager.GetLongProperty((int)BatteryProperty.CurrentNow);
            if (currentNow != long.MinValue && currentNow != 0 && (battery.CurrentMa is null || battery.CurrentMa == 0))
            {
                battery.CurrentMa = currentNow / 1000.0;
            }

            long chargeCounter = manager.GetLongProperty((int)BatteryProperty.ChargeCounter);
            if (chargeCounter > 0)
            {
                battery.ChargeCounterUah = chargeCounter;
            }

            int capacity = manager.GetIntProperty((int)BatteryProperty.Capacity);
            if (capacity is > 0 and <= 100 && battery.Percent <= 0)
            {
                battery.Percent = capacity;
            }
        }
        catch
        {
        }
    }

    private void CollectStorage(MobileSnapshot snapshot)
    {
        try
        {
            string path = Android.OS.Environment.DataDirectory?.AbsolutePath ?? _activity.FilesDir?.AbsolutePath ?? "/data";
            var stat = new StatFs(path);
            snapshot.Storage.TotalBytes = stat.TotalBytes;
            snapshot.Storage.AvailableBytes = stat.AvailableBytes;
            snapshot.Storage.UsedBytes = Math.Max(0, stat.TotalBytes - stat.AvailableBytes);
            snapshot.Storage.Percent = snapshot.Storage.TotalBytes > 0
                ? snapshot.Storage.UsedBytes * 100.0 / snapshot.Storage.TotalBytes
                : 0;
        }
        catch
        {
        }

        snapshot.Storage.CacheBytes = DirSize(_activity.CacheDir?.AbsolutePath)
            + DirSize(_activity.ExternalCacheDir?.AbsolutePath);

        if (snapshot.Storage.TotalBytes > 0)
        {
            snapshot.Mounts.Add(new DiskMount
            {
                FileSystem = "data",
                MountPoint = "/data",
                TotalBytes = snapshot.Storage.TotalBytes,
                AvailableBytes = snapshot.Storage.AvailableBytes,
                UsedBytes = snapshot.Storage.UsedBytes,
                Percent = snapshot.Storage.Percent
            });
        }
    }

    private void CollectMemory(MobileSnapshot snapshot)
    {
        try
        {
            var activityManager = (ActivityManager?)_activity.GetSystemService(Context.ActivityService);
            if (activityManager is not null)
            {
                var memoryInfo = new ActivityManager.MemoryInfo();
                activityManager.GetMemoryInfo(memoryInfo);
                snapshot.Memory.TotalBytes = memoryInfo.TotalMem;
                snapshot.Memory.AvailableBytes = memoryInfo.AvailMem;
                snapshot.Memory.UsedBytes = Math.Max(0, memoryInfo.TotalMem - memoryInfo.AvailMem);
                snapshot.Memory.Percent = memoryInfo.TotalMem > 0
                    ? snapshot.Memory.UsedBytes * 100.0 / memoryInfo.TotalMem
                    : 0;
            }
        }
        catch
        {
        }
    }

    private void CollectDevice(MobileSnapshot snapshot)
    {
        var device = snapshot.Device;
        device.Manufacturer = Build.Manufacturer ?? "";
        device.Brand = Build.Brand ?? "";
        device.Model = Build.Model ?? "";
        device.Device = Build.Device ?? "";
        device.Product = Build.Product ?? "";
        device.Board = Build.Board ?? "";
        device.Hardware = Build.Hardware ?? "";
        device.AndroidRelease = Build.VERSION.Release ?? "";
        device.Api = (int)Build.VERSION.SdkInt;
        device.BuildId = Build.Id ?? "";
        device.Fingerprint = Build.Fingerprint ?? "";
        device.Abi = Build.SupportedAbis is { Count: > 0 } abis
            ? string.Join(", ", abis)
            : "";
        device.Kernel = Java.Lang.JavaSystem.GetProperty("os.version") ?? "";
        device.SecurityPatch = Build.VERSION.SecurityPatch ?? "";
        device.UptimeMs = SystemClock.ElapsedRealtime();

        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            string socModel = Build.SocModel ?? "";
            string socManufacturer = Build.SocManufacturer ?? "";
            device.Soc = string.Join(" ", new[] { socManufacturer, socModel }
                .Where(value => !string.IsNullOrWhiteSpace(value) && value != "unknown"));
        }
    }

    private void CollectNetwork(MobileSnapshot snapshot)
    {
        try
        {
            var connectivity = (ConnectivityManager?)_activity.GetSystemService(Context.ConnectivityService);
            if (connectivity is null || !OperatingSystem.IsAndroidVersionAtLeast(23))
            {
                snapshot.Network.Type = "Sin conexión";
                return;
            }

            var network = connectivity.ActiveNetwork;
            if (network is null)
            {
                snapshot.Network.Type = "Sin conexión";
                return;
            }

            var capabilities = connectivity.GetNetworkCapabilities(network);
            if (capabilities is not null)
            {
                if (capabilities.HasTransport(TransportType.Wifi))
                {
                    snapshot.Network.Type = "WiFi";
                }
                else if (capabilities.HasTransport(TransportType.Cellular))
                {
                    snapshot.Network.Type = "Datos móviles";
                }
                else if (capabilities.HasTransport(TransportType.Ethernet))
                {
                    snapshot.Network.Type = "Ethernet";
                }
                else
                {
                    snapshot.Network.Type = "Conectado";
                }

                snapshot.Network.HasInternet = capabilities.HasCapability(NetCapability.Internet);
                if (snapshot.Network.HasInternet)
                {
                    snapshot.Network.Type += " · Internet";
                }
            }

            var linkProperties = connectivity.GetLinkProperties(network);
            var linkAddress = linkProperties?.LinkAddresses?
                .FirstOrDefault(address => address.Address is Java.Net.Inet4Address);
            if (linkAddress?.Address is not null)
            {
                snapshot.Network.IpAddress = linkAddress.Address.HostAddress ?? "—";
            }
        }
        catch
        {
            snapshot.Network.Type = "No disponible";
        }
    }

    private void CollectCpuInfo(CpuStats cpu)
    {
        string? cpuInfo = ReadFile("/proc/cpuinfo");
        if (!string.IsNullOrWhiteSpace(cpuInfo))
        {
            ParseCpuInfo(cpu, cpuInfo!);
        }

        int presentCores = CountCpuRange(ReadFile("/sys/devices/system/cpu/present"));
        if (presentCores > 0)
        {
            cpu.Cores = Math.Max(cpu.Cores, presentCores);
        }

        if (cpu.Cores <= 0)
        {
            cpu.Cores = Math.Max(1, System.Environment.ProcessorCount);
        }

        EnsureCoreList(cpu);
    }

    private async Task FillWithRootAsync(MobileSnapshot snapshot)
    {
        string scriptPath = Path.Combine(_activity.FilesDir!.AbsolutePath, "turbopc_probe.sh");
        File.WriteAllText(scriptPath, ProbeScript.Replace("\r\n", "\n"));

        var result = await _root.RunRootAsync($"sh '{scriptPath}'", 20000).ConfigureAwait(false);
        if (result.TimedOut)
        {
            snapshot.Root.Message = "Root sin respuesta";
            FillWithoutRoot(snapshot);
            return;
        }

        var sections = ParseSections(result.StdOut);
        ApplyCpuInfo(snapshot.Cpu, sections);
        ApplyCpuFreq(snapshot.Cpu, sections);
        FillMissingCpuFreq(snapshot.Cpu);
        ApplyCpuUsage(snapshot.Cpu, sections);
        ApplyThermal(snapshot, sections);
        ApplyBattery(snapshot.Battery, sections);
        ApplyMemory(snapshot.Memory, sections);
        ApplyMounts(snapshot, sections);
        ApplyGpu(snapshot, sections);
        ApplyDevFreq(snapshot, sections);
        ApplySystemDetails(snapshot, sections);

        if (snapshot.Gpu.MaxKhz <= 0)
        {
            TryGpuFromSysFs(snapshot);
        }
        if (snapshot.Thermal.Count == 0)
        {
            TryThermalFromSysFs(snapshot);
            EnsureBatteryThermal(snapshot);
        }
    }

    private void FillWithoutRoot(MobileSnapshot snapshot)
    {
        string? stat = ReadFile("/proc/stat");
        if (!string.IsNullOrWhiteSpace(stat))
        {
            ParseCpuUsage(snapshot.Cpu, stat!);
        }

        foreach (var core in snapshot.Cpu.CoreList)
        {
            string basePath = $"/sys/devices/system/cpu/cpu{core.Index}/cpufreq";
            core.CurrentKhz = ParseLong(ReadFile($"{basePath}/scaling_cur_freq"));
            core.MinKhz = ParseLong(ReadFile($"{basePath}/cpuinfo_min_freq"));
            core.MaxKhz = ParseLong(ReadFile($"{basePath}/cpuinfo_max_freq"));
            core.Governor = ReadFile($"{basePath}/scaling_governor")?.Trim() ?? "";
        }

        FillMissingCpuFreq(snapshot.Cpu);
        ApplyCpuAverages(snapshot.Cpu);

        string? memInfo = ReadFile("/proc/meminfo");
        if (!string.IsNullOrWhiteSpace(memInfo))
        {
            ApplyMemoryLines(snapshot.Memory, memInfo!.Split('\n'));
        }

        TryBatteryFromSysFs(snapshot.Battery);
        TryThermalFromSysFs(snapshot);
        EnsureBatteryThermal(snapshot);
        TryGpuFromSysFs(snapshot);
        TryDevFreqFromSysFs(snapshot);
        ApplyRootlessExtras(snapshot);
    }

    private static void ApplyRootlessExtras(MobileSnapshot snapshot)
    {
        string? kernel = ReadFile("/proc/version");
        if (!string.IsNullOrWhiteSpace(kernel))
        {
            snapshot.Device.Kernel = kernel!.Trim();
        }

        string? selinux = ReadFile("/sys/fs/selinux/enforce")?.Trim();
        if (selinux == "1")
        {
            snapshot.Device.Selinux = "enforcing";
        }
        else if (selinux == "0")
        {
            snapshot.Device.Selinux = "permissive";
        }
    }

    private static void ApplyCpuInfo(CpuStats cpu, Dictionary<string, List<string>> sections)
    {
        if (sections.TryGetValue("CPUINFO", out var lines) && lines.Count > 0)
        {
            ParseCpuInfo(cpu, string.Join("\n", lines));
        }
    }

    private static void ApplyCpuFreq(CpuStats cpu, Dictionary<string, List<string>> sections)
    {
        if (!sections.TryGetValue("CPUFREQ", out var lines) || lines.Count == 0)
        {
            return;
        }

        var parsed = new Dictionary<int, CoreStats>();
        foreach (string line in lines)
        {
            var parts = line.Split('|');
            if (parts.Length < 5)
            {
                continue;
            }

            int index = ParseCoreIndex(parts[0]);
            if (index < 0)
            {
                continue;
            }

            parsed[index] = new CoreStats
            {
                Index = index,
                Name = $"CPU {index}",
                CurrentKhz = ParseLong(parts[1]),
                MinKhz = ParseLong(parts[2]),
                MaxKhz = ParseLong(parts[3]),
                Governor = parts[4].Trim()
            };
        }

        if (parsed.Count == 0)
        {
            return;
        }

        foreach (var existing in cpu.CoreList)
        {
            if (parsed.TryGetValue(existing.Index, out var updated))
            {
                updated.UsagePct = existing.UsagePct;
                updated.HasUsage = existing.HasUsage;
            }
        }

        cpu.CoreList = parsed.Values.OrderBy(core => core.Index).ToList();
        cpu.Cores = cpu.CoreList.Count;
    }

    private static void FillMissingCpuFreq(CpuStats cpu)
    {
        var sources = new List<CoreStats>();
        foreach (var core in cpu.CoreList.OrderBy(core => core.Index))
        {
            if (core.CurrentKhz > 0 || core.MinKhz > 0 || core.MaxKhz > 0)
            {
                sources.Add(core);
                continue;
            }

            var source = sources.LastOrDefault(candidate => candidate.Index <= core.Index)
                ?? sources.FirstOrDefault();
            if (source is null)
            {
                continue;
            }

            core.CurrentKhz = source.CurrentKhz;
            core.MinKhz = source.MinKhz;
            core.MaxKhz = source.MaxKhz;
            core.Governor = source.Governor;
        }
    }

    private void ApplyCpuUsage(CpuStats cpu, Dictionary<string, List<string>> sections)
    {
        if (sections.TryGetValue("STAT", out var lines) && lines.Count > 0)
        {
            ParseCpuUsage(cpu, string.Join("\n", lines));
        }
        ApplyCpuAverages(cpu);
    }

    private static void ApplyCpuAverages(CpuStats cpu)
    {
        var usedCores = cpu.CoreList.Where(core => core.HasUsage).ToList();
        cpu.HasUsage = usedCores.Count > 0;
        cpu.AverageUsage = cpu.HasUsage ? usedCores.Average(core => core.UsagePct) : 0;
    }

    private static void ApplyThermal(MobileSnapshot snapshot, Dictionary<string, List<string>> sections)
    {
        if (sections.TryGetValue("THERMAL", out var lines))
        {
            ApplyThermalLines(snapshot, lines);
        }
    }

    private static void ApplyThermalLines(MobileSnapshot snapshot, IEnumerable<string> lines)
    {
        var grouped = new Dictionary<string, ThermalSensor>(StringComparer.OrdinalIgnoreCase);

        foreach (string line in lines)
        {
            var parts = line.Split('|', 3);
            if (parts.Length < 3 || !long.TryParse(parts[2].Trim(), out long raw))
            {
                continue;
            }

            double value = NormalizeTemperature(raw);
            if (Double.IsNaN(value) || value < -20 || value > 150)
            {
                continue;
            }

            string name = string.IsNullOrWhiteSpace(parts[1]) ? parts[0] : parts[1].Trim();
            if (grouped.TryGetValue(name, out var sensor))
            {
                sensor.Count++;
                if (value > sensor.TempC)
                {
                    sensor.TempC = value;
                    sensor.Zone = parts[0];
                    sensor.Raw = raw;
                }
            }
            else
            {
                grouped[name] = new ThermalSensor
                {
                    Zone = parts[0],
                    Name = name,
                    TempC = value,
                    Raw = raw
                };
            }
        }

        snapshot.Thermal = grouped.Values
            .OrderByDescending(sensor => sensor.TempC)
            .ToList();
    }

    private static void ApplyBattery(BatteryStats battery, Dictionary<string, List<string>> sections)
    {
        if (!sections.TryGetValue("BATTERY", out var lines))
        {
            return;
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines)
        {
            int separator = line.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }
            values[line[..separator].Trim()] = line[(separator + 1)..].Trim();
        }

        if (values.TryGetValue("capacity", out var capacity) && int.TryParse(capacity, out int percent))
        {
            battery.Percent = percent;
        }

        if (values.TryGetValue("status", out var status) && !string.IsNullOrWhiteSpace(status))
        {
            battery.Status = status == "Charging" ? "Cargando"
                : status == "Discharging" ? "Descargando"
                : status == "Full" ? "Completa"
                : status == "Not charging" ? "Sin carga"
                : status;
            battery.Charging = status is "Charging" or "Full";
        }

        if (battery.TempC is null && values.TryGetValue("temp", out var temp)
            && double.TryParse(temp, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double tempValue))
        {
            battery.TempC = Math.Abs(tempValue) >= 200 ? tempValue / 10.0 : tempValue;
        }

        if (battery.VoltageMv is null && values.TryGetValue("voltage_now", out var voltage)
            && double.TryParse(voltage, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double voltageValue)
            && voltageValue > 0)
        {
            battery.VoltageMv = (int)Math.Round(voltageValue / 1000.0);
        }

        if (values.TryGetValue("current_now", out var current)
            && double.TryParse(current, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double currentValue))
        {
            battery.CurrentMa = currentValue / 1000.0;
        }

        if (values.TryGetValue("power_now", out var power)
            && double.TryParse(power, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double powerValue))
        {
            battery.PowerW = Math.Abs(powerValue / 1000000.0);
        }

        if (values.TryGetValue("health", out var health) && !string.IsNullOrWhiteSpace(health))
        {
            battery.Health = health == "Good" ? "Buena" : health;
        }

        if (values.TryGetValue("technology", out var technology) && !string.IsNullOrWhiteSpace(technology))
        {
            battery.Technology = technology;
        }

        if (values.TryGetValue("cycle_count", out var cycles) && int.TryParse(cycles, out int cycleCount))
        {
            battery.CycleCount = cycleCount;
        }

        if (values.TryGetValue("charge_counter", out var chargeCounter) && long.TryParse(chargeCounter, out long counter))
        {
            battery.ChargeCounterUah = counter;
        }

        if (values.TryGetValue("charge_full", out var chargeFull) && long.TryParse(chargeFull, out long full))
        {
            battery.ChargeFullUah = full;
        }

        if (battery.PowerW is null && battery.VoltageMv is int mv && battery.CurrentMa is double ma)
        {
            battery.PowerW = Math.Abs(mv / 1000.0 * ma / 1000.0);
        }
    }

    private static void ApplyMemory(MemoryStats memory, Dictionary<string, List<string>> sections)
    {
        if (sections.TryGetValue("MEMINFO", out var lines) && lines.Count > 0)
        {
            ApplyMemoryLines(memory, lines);
        }
    }

    private static void ApplyMemoryLines(MemoryStats memory, IEnumerable<string> lines)
    {
        long total = 0;
        long available = 0;
        long cached = 0;
        long swapTotal = 0;
        long swapFree = 0;

        foreach (string line in lines)
        {
            int separator = line.IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }

            string key = line[..separator].Trim();
            string valueText = line[(separator + 1)..].Trim();
            int space = valueText.IndexOf(' ');
            if (space > 0)
            {
                valueText = valueText[..space];
            }
            if (!long.TryParse(valueText, out long value))
            {
                continue;
            }

            value *= 1024;
            switch (key)
            {
                case "MemTotal": total = value; break;
                case "MemAvailable": available = value; break;
                case "Cached": cached = value; break;
                case "SwapTotal": swapTotal = value; break;
                case "SwapFree": swapFree = value; break;
            }
        }

        if (total > 0)
        {
            memory.TotalBytes = total;
        }
        if (available > 0)
        {
            memory.AvailableBytes = available;
        }
        memory.CachedBytes = cached;
        memory.SwapTotalBytes = swapTotal;
        memory.SwapUsedBytes = Math.Max(0, swapTotal - swapFree);
        memory.UsedBytes = Math.Max(0, memory.TotalBytes - memory.AvailableBytes);
        memory.Percent = memory.TotalBytes > 0 ? memory.UsedBytes * 100.0 / memory.TotalBytes : 0;
    }

    private static void ApplyMounts(MobileSnapshot snapshot, Dictionary<string, List<string>> sections)
    {
        if (!sections.TryGetValue("DF", out var lines))
        {
            return;
        }

        var mounts = new Dictionary<string, DiskMount>(StringComparer.Ordinal);
        foreach (string line in lines)
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 6 || parts[0] == "Filesystem")
            {
                continue;
            }

            if (!long.TryParse(parts[1], out long totalKb)
                || !long.TryParse(parts[2], out long usedKb)
                || !long.TryParse(parts[3], out long availableKb))
            {
                continue;
            }

            string mountPoint = parts[^1];
            if (string.IsNullOrWhiteSpace(mountPoint) || !mountPoint.StartsWith('/'))
            {
                continue;
            }

            long total = totalKb * 1024;
            if (total <= 0 || IsNoiseMount(parts[0], mountPoint))
            {
                continue;
            }

            mounts[mountPoint] = new DiskMount
            {
                FileSystem = parts[0],
                MountPoint = mountPoint,
                TotalBytes = total,
                UsedBytes = usedKb * 1024,
                AvailableBytes = availableKb * 1024,
                Percent = usedKb * 100.0 / totalKb
            };
        }

        if (mounts.Count > 0)
        {
            snapshot.Mounts = mounts.Values
                .GroupBy(mount => (mount.TotalBytes, mount.UsedBytes, mount.AvailableBytes))
                .Select(group => group.OrderBy(mount => MountPriority(mount.MountPoint)).First())
                .OrderByDescending(mount => mount.TotalBytes)
                .ToList();
        }
    }

    private static bool IsNoiseMount(string fileSystem, string mountPoint)
    {
        string fs = fileSystem.Trim().ToLowerInvariant();
        if (fs is "tmpfs" or "devtmpfs" or "proc" or "sysfs" or "cgroup" or "cgroup2"
            or "debugfs" or "tracefs" or "configfs" or "functionfs" or "overlay"
            or "magisk" or "none" or "ramfs" or "rootfs")
        {
            return true;
        }

        return mountPoint.StartsWith("/mnt/installer/", StringComparison.Ordinal)
            || mountPoint.StartsWith("/mnt/user/", StringComparison.Ordinal)
            || mountPoint.StartsWith("/data/media", StringComparison.Ordinal)
            || mountPoint.StartsWith("/apex/", StringComparison.Ordinal)
            || mountPoint.StartsWith("/system/", StringComparison.Ordinal)
            || mountPoint.StartsWith("/system_ext/", StringComparison.Ordinal)
            || mountPoint.StartsWith("/product/", StringComparison.Ordinal)
            || mountPoint.StartsWith("/vendor/", StringComparison.Ordinal)
            || mountPoint.StartsWith("/odm/", StringComparison.Ordinal)
            || mountPoint == "/dev"
            || mountPoint.StartsWith("/dev/", StringComparison.Ordinal);
    }

    private static int MountPriority(string mountPoint)
    {
        if (mountPoint.StartsWith("/storage/emulated", StringComparison.Ordinal)) return 0;
        if (mountPoint == "/data") return 1;
        if (mountPoint == "/") return 2;
        if (mountPoint.StartsWith("/mnt/media_rw", StringComparison.Ordinal)) return 3;
        return 4;
    }

    private static void ApplyGpu(MobileSnapshot snapshot, Dictionary<string, List<string>> sections)
    {
        if (!sections.TryGetValue("GPU", out var lines) || lines.Count == 0)
        {
            return;
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines)
        {
            int separator = line.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }
            values[line[..separator].Trim()] = line[(separator + 1)..].Trim();
        }

        if (values.TryGetValue("model", out var model))
        {
            snapshot.Gpu.Model = model;
        }
        if (values.TryGetValue("clock", out var clock))
        {
            snapshot.Gpu.CurrentKhz = ParseLong(clock);
        }
        if (values.TryGetValue("min_clock", out var min))
        {
            snapshot.Gpu.MinKhz = ParseLong(min);
        }
        if (values.TryGetValue("max_clock", out var max))
        {
            snapshot.Gpu.MaxKhz = ParseLong(max);
        }
        if (values.TryGetValue("governor", out var governor))
        {
            snapshot.Gpu.Governor = governor;
        }
        if (values.TryGetValue("busy", out var busy))
        {
            string numeric = new(busy.Where(ch => char.IsDigit(ch) || ch == '.' || ch == '-').ToArray());
            if (double.TryParse(numeric, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double load))
            {
                snapshot.Gpu.LoadPct = Math.Clamp(load, 0, 100);
                snapshot.Gpu.HasLoad = true;
            }
        }
        if (values.TryGetValue("tmu", out var tmu)
            && double.TryParse(tmu, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double temperature))
        {
            snapshot.Gpu.TempC = temperature;
        }
    }

    private static void ApplyDevFreq(MobileSnapshot snapshot, Dictionary<string, List<string>> sections)
    {
        if (!sections.TryGetValue("DEVFREQ", out var lines) || lines.Count == 0)
        {
            return;
        }

        var frequencies = new List<FrequencyPoint>();
        foreach (string line in lines)
        {
            var parts = line.Split('|');
            if (parts.Length < 5)
            {
                continue;
            }

            frequencies.Add(new FrequencyPoint
            {
                Name = DevFreqName(parts[0]),
                CurrentHz = NormalizeDevFreqHz(ParseLong(parts[1])),
                MinHz = NormalizeDevFreqHz(ParseLong(parts[2])),
                MaxHz = NormalizeDevFreqHz(ParseLong(parts[3])),
                Governor = parts[4].Trim()
            });
        }

        snapshot.GpuFrequencies = frequencies;
    }

    private static long NormalizeDevFreqHz(long value)
    {
        return value > 0 && value < 10_000_000 ? value * 1000 : value;
    }

    private static string DevFreqName(string raw)
    {
        string name = raw.Contains('.') ? raw[(raw.LastIndexOf('.') + 1)..] : raw;
        return name switch
        {
            "devfreq_mif" => "Memoria MIF",
            "devfreq_int" => "Bus INT",
            "devfreq_intcam" => "Cámara INTCAM",
            "devfreq_disp" => "Pantalla DISP",
            "devfreq_cam" => "Cámara CAM",
            "devfreq_aud" => "Audio AUD",
            "devfreq_iva" => "IVA",
            "devfreq_score" => "Score",
            "devfreq_fsys0" => "FSYS0",
            _ => name
        };
    }

    private static void ApplySystemDetails(MobileSnapshot snapshot, Dictionary<string, List<string>> sections)
    {
        if (sections.TryGetValue("VERSION", out var version) && version.Count > 0)
        {
            snapshot.Device.Kernel = version[0];
        }

        if (sections.TryGetValue("SELINUX", out var selinux) && selinux.Count > 0)
        {
            snapshot.Device.Selinux = selinux[0];
        }

        if (sections.TryGetValue("PROPS", out var properties))
        {
            foreach (string line in properties)
            {
                int separator = line.IndexOf('=');
                if (separator <= 0)
                {
                    continue;
                }

                string key = line[..separator].Trim();
                string value = line[(separator + 1)..].Trim();
                if (key == "security_patch" && !string.IsNullOrWhiteSpace(value))
                {
                    snapshot.Device.SecurityPatch = value;
                }
                else if (key == "boot_selinux" && !string.IsNullOrWhiteSpace(value))
                {
                    snapshot.Device.Selinux = value;
                }
            }
        }
    }

    private static void ParseCpuInfo(CpuStats cpu, string text)
    {
        int cores = 0;
        string hardware = "";
        string model = "";
        string processorName = "";
        string architecture = "";

        foreach (string rawLine in text.Split('\n'))
        {
            int separator = rawLine.IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }

            string key = rawLine[..separator].Trim().ToLowerInvariant();
            string value = rawLine[(separator + 1)..].Trim();

            switch (key)
            {
                case "processor":
                    if (int.TryParse(value, out int index))
                    {
                        cores = Math.Max(cores, index + 1);
                    }
                    else if (!string.IsNullOrWhiteSpace(value))
                    {
                        processorName = value;
                    }
                    break;
                case "hardware":
                    hardware = value;
                    break;
                case "model name":
                    model = value;
                    break;
                case "cpu architecture":
                    architecture = value;
                    break;
            }
        }

        cpu.Cores = Math.Max(cpu.Cores, cores);
        cpu.Hardware = string.IsNullOrWhiteSpace(hardware) ? cpu.Hardware : hardware;
        cpu.Model = !string.IsNullOrWhiteSpace(cpu.Hardware)
            ? cpu.Hardware
            : !string.IsNullOrWhiteSpace(model)
                ? model
                : processorName;
        cpu.Architecture = string.IsNullOrWhiteSpace(architecture) ? cpu.Architecture : architecture;
    }

    private void ParseCpuUsage(CpuStats cpu, string text)
    {
        var newTicks = new Dictionary<int, (long Total, long Idle)>();

        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith("cpu", StringComparison.Ordinal) || line.Length <= 3)
            {
                continue;
            }

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 6 || !int.TryParse(parts[0][3..], out int index))
            {
                continue;
            }

            long total = 0;
            for (int i = 1; i < parts.Length; i++)
            {
                if (long.TryParse(parts[i], out long value))
                {
                    total += value;
                }
            }

            long idle = ParseLong(parts[4]) + ParseLong(parts[5]);
            newTicks[index] = (total, idle);
        }

        if (newTicks.Count == 0)
        {
            return;
        }

        var current = new Dictionary<int, CoreStats>();
        foreach (var core in cpu.CoreList)
        {
            current[core.Index] = core;
        }

        foreach (int index in newTicks.Keys)
        {
            if (current.ContainsKey(index))
            {
                continue;
            }

            var core = new CoreStats
            {
                Index = index,
                Name = $"CPU {index}"
            };
            cpu.CoreList.Add(core);
            current[index] = core;
        }

        foreach (var pair in newTicks)
        {
            if (!current.TryGetValue(pair.Key, out var core))
            {
                continue;
            }
            if (TryPreviousTicks(pair.Key, pair.Value.Total, pair.Value.Idle, out double usage))
            {
                core.UsagePct = Math.Clamp(usage, 0, 100);
                core.HasUsage = true;
            }
        }

        _lastCpuTicks = newTicks;
        cpu.Cores = Math.Max(cpu.Cores, newTicks.Keys.Max() + 1);
        cpu.CoreList = cpu.CoreList.OrderBy(core => core.Index).ToList();
        ApplyCpuAverages(cpu);
    }

    private bool TryPreviousTicks(int index, long total, long idle, out double usage)
    {
        usage = 0;
        if (!_lastCpuTicks.TryGetValue(index, out var previous))
        {
            return false;
        }

        long deltaTotal = total - previous.Total;
        long deltaIdle = idle - previous.Idle;
        if (deltaTotal <= 0)
        {
            return false;
        }

        usage = (1.0 - deltaIdle / (double)deltaTotal) * 100.0;
        return true;
    }

    private static void EnsureCoreList(CpuStats cpu)
    {
        if (cpu.CoreList.Count > 0)
        {
            return;
        }

        for (int index = 0; index < Math.Max(1, cpu.Cores); index++)
        {
            cpu.CoreList.Add(new CoreStats
            {
                Index = index,
                Name = $"CPU {index}"
            });
        }
    }

    private static int ParseCoreIndex(string value)
    {
        string digits = new(value.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out int index) ? index : -1;
    }

    private static int CountCpuRange(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0;
        }

        int count = 0;
        foreach (string part in value!.Trim().Split(','))
        {
            string[] bounds = part.Split('-');
            if (bounds.Length == 2
                && int.TryParse(bounds[0].Trim(), out int first)
                && int.TryParse(bounds[1].Trim(), out int last)
                && last >= first)
            {
                count += last - first + 1;
            }
            else if (bounds.Length == 1 && int.TryParse(bounds[0].Trim(), out _))
            {
                count++;
            }
        }
        return count;
    }

    private static Dictionary<string, List<string>> ParseSections(string output)
    {
        var sections = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string? current = null;

        foreach (string rawLine in output.Replace("\r\n", "\n").Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (line.StartsWith('@'))
            {
                current = line[1..].Trim();
                sections[current] = new List<string>();
            }
            else if (current is not null && line.Length > 0)
            {
                sections[current].Add(line);
            }
        }

        return sections;
    }

    private static void TryBatteryFromSysFs(BatteryStats battery)
    {
        const string basePath = "/sys/class/power_supply/battery";
        var lines = new List<string>();
        foreach (string name in new[] { "status", "capacity", "voltage_now", "temp", "current_now", "power_now", "charge_counter", "charge_full", "cycle_count", "health", "technology" })
        {
            string? value = ReadFile($"{basePath}/{name}");
            if (value is not null)
            {
                lines.Add($"{name}={value.Trim()}");
            }
        }

        if (lines.Count > 0)
        {
            ApplyBattery(battery, new Dictionary<string, List<string>> { ["BATTERY"] = lines });
        }
    }

    private static void TryThermalFromSysFs(MobileSnapshot snapshot)
    {
        try
        {
            string basePath = "/sys/class/thermal";
            if (!Directory.Exists(basePath))
            {
                return;
            }

            var lines = new List<string>();
            foreach (string directory in Directory.EnumerateDirectories(basePath, "thermal_zone*"))
            {
                string? type = ReadFile(Path.Combine(directory, "type"));
                string? temp = ReadFile(Path.Combine(directory, "temp"));
                if (type is not null && temp is not null)
                {
                    lines.Add($"{Path.GetFileName(directory)}|{type.Trim()}|{temp.Trim()}");
                }
            }

            if (lines.Count > 0)
            {
                ApplyThermalLines(snapshot, lines);
            }
        }
        catch
        {
        }
    }

    private static void EnsureBatteryThermal(MobileSnapshot snapshot)
    {
        if (snapshot.Battery.TempC is not double batteryTemp)
        {
            return;
        }
        if (snapshot.Thermal.Any(sensor =>
            sensor.Name.Contains("battery", StringComparison.OrdinalIgnoreCase)
            || sensor.Name.Contains("batería", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        snapshot.Thermal.Add(new ThermalSensor
        {
            Zone = "battery",
            Name = "Battery",
            TempC = batteryTemp,
            Raw = (long)Math.Round(batteryTemp * 1000)
        });
        snapshot.Thermal = snapshot.Thermal
            .OrderByDescending(sensor => sensor.TempC)
            .ToList();
    }

    private static void TryGpuFromSysFs(MobileSnapshot snapshot)
    {
        try
        {
            var gpu = snapshot.Gpu;
            if (string.IsNullOrWhiteSpace(gpu.Model))
            {
                gpu.Model = ReadFile("/sys/kernel/gpu/gpu_model")?.Trim() ?? "";
            }
            if (gpu.MaxKhz <= 0)
            {
                gpu.CurrentKhz = NormalizeGpuKhz(ParseLong(ReadFile("/sys/kernel/gpu/gpu_clock")));
                gpu.MinKhz = NormalizeGpuKhz(ParseLong(ReadFile("/sys/kernel/gpu/gpu_min_clock")));
                gpu.MaxKhz = NormalizeGpuKhz(ParseLong(ReadFile("/sys/kernel/gpu/gpu_max_clock")));
                gpu.Governor = ReadFile("/sys/kernel/gpu/gpu_governor")?.Trim() ?? "";
            }
            if (gpu.MaxKhz <= 0)
            {
                gpu.Model = string.IsNullOrWhiteSpace(gpu.Model)
                    ? ReadFile("/sys/class/kgsl/kgsl-3d0/gpu_model")?.Trim() ?? ""
                    : gpu.Model;
                gpu.CurrentKhz = NormalizeGpuKhz(ParseLong(
                    ReadFile("/sys/class/kgsl/kgsl-3d0/gpuclk")
                    ?? ReadFile("/sys/class/kgsl/kgsl-3d0/devfreq/cur_freq")));
                gpu.MinKhz = NormalizeGpuKhz(ParseLong(
                    ReadFile("/sys/class/kgsl/kgsl-3d0/min_gpuclk")
                    ?? ReadFile("/sys/class/kgsl/kgsl-3d0/devfreq/min_freq")));
                gpu.MaxKhz = NormalizeGpuKhz(ParseLong(
                    ReadFile("/sys/class/kgsl/kgsl-3d0/max_gpuclk")
                    ?? ReadFile("/sys/class/kgsl/kgsl-3d0/devfreq/max_freq")));
                gpu.Governor = ReadFile("/sys/class/kgsl/kgsl-3d0/devfreq/governor")?.Trim() ?? "";
            }
            if (gpu.MaxKhz <= 0)
            {
                string? gpuDirectory = Directory.Exists("/sys/class/devfreq")
                    ? Directory.EnumerateDirectories("/sys/class/devfreq")
                        .FirstOrDefault(directory =>
                            Path.GetFileName(directory).Contains("gpu", StringComparison.OrdinalIgnoreCase)
                            || Path.GetFileName(directory).Contains("kgsl", StringComparison.OrdinalIgnoreCase))
                    : null;
                if (gpuDirectory is not null)
                {
                    gpu.CurrentKhz = NormalizeGpuKhz(ParseLong(ReadFile(Path.Combine(gpuDirectory, "cur_freq"))));
                    gpu.MinKhz = NormalizeGpuKhz(ParseLong(ReadFile(Path.Combine(gpuDirectory, "min_freq"))));
                    gpu.MaxKhz = NormalizeGpuKhz(ParseLong(ReadFile(Path.Combine(gpuDirectory, "max_freq"))));
                    gpu.Governor = ReadFile(Path.Combine(gpuDirectory, "governor"))?.Trim() ?? "";
                }
            }
            if (gpu.MaxKhz <= 0)
            {
                TryMtkGpu(gpu);
            }

            if (gpu.TempC is null)
            {
                string? tmu = ReadFile("/sys/kernel/gpu/gpu_tmu");
                if (tmu is not null
                    && double.TryParse(tmu.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double tmuValue))
                {
                    gpu.TempC = tmuValue;
                }
                else
                {
                    string? gpuTemp = ReadFile("/sys/class/kgsl/kgsl-3d0/temp");
                    long rawTemp = ParseLong(gpuTemp);
                    if (rawTemp != 0)
                    {
                        gpu.TempC = NormalizeTemperature(rawTemp);
                    }
                }
            }

            if (!gpu.HasLoad)
            {
                string? busy = ReadFile("/sys/kernel/gpu/gpu_busy")
                    ?? ReadFile("/sys/class/kgsl/kgsl-3d0/gpu_busy_percentage");
                if (!string.IsNullOrWhiteSpace(busy))
                {
                    string numeric = new(busy!.Where(ch => char.IsDigit(ch) || ch == '.' || ch == '-').ToArray());
                    if (double.TryParse(numeric, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double load))
                    {
                        gpu.LoadPct = Math.Clamp(load, 0, 100);
                        gpu.HasLoad = true;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(gpu.Model))
            {
                gpu.Model = TryOpenGlRenderer() ?? "";
            }
        }
        catch
        {
        }
    }

    private static void TryMtkGpu(GpuStats gpu)
    {
        string? dump = ReadFile("/proc/gpufreq/gpufreq_var_dump");
        if (!string.IsNullOrWhiteSpace(dump))
        {
            var currentMatch = Regex.Match(
                dump!,
                @"GPU current frequency\s*=\s*(\d+)",
                RegexOptions.IgnoreCase);
            if (currentMatch.Success && long.TryParse(currentMatch.Groups[1].Value, out long current) && current > 0)
            {
                gpu.CurrentKhz = NormalizeGpuKhz(current);
            }
        }

        string? opp = ReadFile("/proc/gpufreq/gpufreq_opp_dump");
        if (string.IsNullOrWhiteSpace(opp))
        {
            return;
        }

        var frequencies = Regex.Matches(opp!, @"freq\s*=\s*(\d+)", RegexOptions.IgnoreCase)
            .Select(match => long.TryParse(match.Groups[1].Value, out long value) ? NormalizeGpuKhz(value) : 0)
            .Where(value => value > 0)
            .ToList();
        if (frequencies.Count == 0)
        {
            return;
        }

        gpu.MinKhz = frequencies.Min();
        gpu.MaxKhz = frequencies.Max();
    }

    private static string? TryOpenGlRenderer()
    {
        if (_glRendererChecked)
        {
            return _glRenderer;
        }
        _glRendererChecked = true;

        EGLDisplay? display = null;
        EGLSurface? surface = null;
        EGLContext? context = null;
        try
        {
            display = EGL14.EglGetDisplay(EGL14.EglDefaultDisplay);
            if (display is null || display == EGL14.EglNoDisplay)
            {
                return null;
            }

            if (!EGL14.EglInitialize(display, new int[1], 0, new int[1], 0))
            {
                return null;
            }

            var configAttributes = new[]
            {
                EGL14.EglRenderableType,
                EGL14.EglOpenglEs2Bit,
                EGL14.EglSurfaceType,
                EGL14.EglPbufferBit,
                EGL14.EglNone
            };
            var configs = new EGLConfig[1];
            var configCount = new int[1];
            if (!EGL14.EglChooseConfig(display, configAttributes, 0, configs, 0, 1, configCount, 0)
                || configCount[0] == 0)
            {
                return null;
            }

            context = EGL14.EglCreateContext(
                display,
                configs[0],
                EGL14.EglNoContext,
                new[] { EGL14.EglContextClientVersion, 2, EGL14.EglNone },
                0);
            if (context is null || context == EGL14.EglNoContext)
            {
                return null;
            }

            surface = EGL14.EglCreatePbufferSurface(
                display,
                configs[0],
                new[] { EGL14.EglWidth, 1, EGL14.EglHeight, 1, EGL14.EglNone },
                0);
            if (surface is null || surface == EGL14.EglNoSurface)
            {
                return null;
            }

            if (!EGL14.EglMakeCurrent(display, surface, surface, context))
            {
                return null;
            }

            string? renderer = GLES20.GlGetString(GLES20.GlRenderer)?.Trim();
            _glRenderer = string.IsNullOrWhiteSpace(renderer) ? null : renderer;
            return _glRenderer;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (display is not null)
            {
                try { EGL14.EglMakeCurrent(display, EGL14.EglNoSurface, EGL14.EglNoSurface, EGL14.EglNoContext); } catch { }
                if (surface is not null)
                {
                    try { EGL14.EglDestroySurface(display, surface); } catch { }
                }
                if (context is not null)
                {
                    try { EGL14.EglDestroyContext(display, context); } catch { }
                }
                try { EGL14.EglTerminate(display); } catch { }
            }
        }
    }

    private static long NormalizeGpuKhz(long value)
    {
        return value > 1_000_000 ? value / 1000 : value;
    }

    private static void TryDevFreqFromSysFs(MobileSnapshot snapshot)
    {
        try
        {
            const string basePath = "/sys/class/devfreq";
            if (!Directory.Exists(basePath))
            {
                return;
            }

            var frequencies = new List<FrequencyPoint>();
            foreach (string directory in Directory.EnumerateDirectories(basePath))
            {
                string? current = ReadFile(Path.Combine(directory, "cur_freq"));
                if (current is null)
                {
                    continue;
                }

                frequencies.Add(new FrequencyPoint
                {
                    Name = DevFreqName(Path.GetFileName(directory)),
                    CurrentHz = NormalizeDevFreqHz(ParseLong(current)),
                    MinHz = NormalizeDevFreqHz(ParseLong(ReadFile(Path.Combine(directory, "min_freq")))),
                    MaxHz = NormalizeDevFreqHz(ParseLong(ReadFile(Path.Combine(directory, "max_freq")))),
                    Governor = ReadFile(Path.Combine(directory, "governor"))?.Trim() ?? ""
                });
            }

            if (frequencies.Count > 0)
            {
                snapshot.GpuFrequencies = frequencies;
            }
        }
        catch
        {
        }
    }

    private static void ComputeHealth(MobileSnapshot snapshot)
    {
        var alerts = new List<string>();

        if (snapshot.Storage.Percent > 85)
        {
            alerts.Add("Almacenamiento casi lleno");
        }
        if (snapshot.Memory.Percent > 85)
        {
            alerts.Add("RAM muy exigida");
        }
        if (snapshot.Battery.TempC is double batteryTemp && batteryTemp > 42)
        {
            alerts.Add("Batería caliente");
        }
        if (!snapshot.Battery.Charging && snapshot.Battery.Percent < 20)
        {
            alerts.Add("Batería baja");
        }

        double maxTemp = snapshot.Thermal.Count > 0 ? snapshot.Thermal[0].TempC : 0;
        if (maxTemp > 65)
        {
            alerts.Add("Sensor térmico alto");
        }

        int score = 100;
        score -= (int)Math.Round(Math.Clamp(snapshot.Storage.Percent, 0, 100) * 0.30);
        score -= (int)Math.Round(Math.Clamp(snapshot.Memory.Percent, 0, 100) * 0.30);

        double batteryPenalty = snapshot.Battery.Charging ? 0 : Math.Max(0, 50 - snapshot.Battery.Percent);
        score -= (int)Math.Round(Math.Min(20, batteryPenalty * 0.40));

        if (maxTemp > 45)
        {
            score -= (int)Math.Round(Math.Min(20, (maxTemp - 45) * 1.2));
        }
        if (snapshot.Battery.TempC is double temp && temp > 40)
        {
            score -= (int)Math.Round(Math.Min(15, (temp - 40) * 1.5));
        }

        snapshot.Health.Score = Math.Clamp(score, 0, 100);
        if (snapshot.Health.Score >= 85)
        {
            snapshot.Health.Status = "Excelente";
            snapshot.Health.ColorHex = "#34D399";
        }
        else if (snapshot.Health.Score >= 70)
        {
            snapshot.Health.Status = "Buena";
            snapshot.Health.ColorHex = "#3B82F6";
        }
        else if (snapshot.Health.Score >= 50)
        {
            snapshot.Health.Status = "Aceptable";
            snapshot.Health.ColorHex = "#F59E0B";
        }
        else
        {
            snapshot.Health.Status = "Baja";
            snapshot.Health.ColorHex = "#F87171";
        }

        snapshot.Alerts = alerts;
        snapshot.Health.Summary = alerts.Count > 0
            ? string.Join(" · ", alerts.Take(3))
            : "Sin alertas";
    }

    private static double NormalizeTemperature(long raw)
    {
        double value = raw;
        if (Math.Abs(value) >= 1000)
        {
            value /= 1000.0;
        }
        else if (Math.Abs(value) >= 200)
        {
            value /= 10.0;
        }

        return Math.Round(value, 1);
    }

    private static long ParseLong(string? value)
    {
        return long.TryParse(value?.Trim(), out long parsed) ? parsed : 0;
    }

    private static string? ReadFile(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch
        {
            return null;
        }
    }

    private static long DirSize(string? path)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            return 0;
        }

        try
        {
            long total = 0;
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                try { total += file.Length; } catch { }
            }
            return total;
        }
        catch
        {
            return 0;
        }
    }

    private const string ProbeScript = """
echo '@CPUINFO'
cat /proc/cpuinfo 2>/dev/null
echo '@CPUFREQ'
for c in /sys/devices/system/cpu/cpu[0-9]*; do
  f="$c/cpufreq"
  [ -d "$f" ] || continue
  echo "$(basename "$c")|$(cat "$f/scaling_cur_freq" 2>/dev/null)|$(cat "$f/cpuinfo_min_freq" 2>/dev/null)|$(cat "$f/cpuinfo_max_freq" 2>/dev/null)|$(cat "$f/scaling_governor" 2>/dev/null)"
done
echo '@DEVFREQ'
for d in /sys/class/devfreq/*; do
  [ -d "$d" ] || continue
  echo "$(basename "$d")|$(cat "$d/cur_freq" 2>/dev/null)|$(cat "$d/min_freq" 2>/dev/null)|$(cat "$d/max_freq" 2>/dev/null)|$(cat "$d/governor" 2>/dev/null)"
done
echo '@GPU'
for f in model clock min_clock max_clock governor busy tmu; do
  v=$(cat "/sys/kernel/gpu/gpu_$f" 2>/dev/null)
  echo "$f=$v"
done
echo '@THERMAL'
for z in /sys/class/thermal/thermal_zone*; do
  [ -d "$z" ] || continue
  echo "$(basename "$z")|$(cat "$z/type" 2>/dev/null)|$(cat "$z/temp" 2>/dev/null)"
done
echo '@BATTERY'
for f in status capacity voltage_now temp current_now power_now charge_counter charge_full charge_full_design cycle_count health technology present; do
  v=$(cat "/sys/class/power_supply/battery/$f" 2>/dev/null)
  echo "$f=$v"
done
echo '@MEMINFO'
cat /proc/meminfo 2>/dev/null
echo '@STAT'
cat /proc/stat 2>/dev/null
echo '@LOADAVG'
cat /proc/loadavg 2>/dev/null
echo '@VERSION'
cat /proc/version 2>/dev/null
echo '@PROPS'
echo "security_patch=$(getprop ro.build.version.security_patch 2>/dev/null)"
echo "boot_selinux=$(getprop ro.boot.selinux 2>/dev/null)"
echo '@DF'
df -k 2>/dev/null
echo '@SELINUX'
getenforce 2>/dev/null
""";
}
