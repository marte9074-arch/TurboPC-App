using System;
using System.Collections.Generic;
using LibreHardwareMonitor.Hardware;

namespace TurboPC_App;

internal sealed record GpuMetrics(
    string Name,
    double? Celsius,
    double? LoadPercent,
    double? CoreClockMhz,
    double? MemoryClockMhz,
    double? MemoryUsedMb,
    double? MemoryTotalMb);

internal sealed record TemperatureReading(
    double? Celsius,
    string Source,
    bool IsApproximate,
    bool SensorAvailable,
    IReadOnlyList<GpuMetrics>? Gpus = null);

internal sealed class TemperatureReader : IDisposable
{
    private Computer? _computer;
    private bool _initTried;

    public TemperatureReading Read()
    {
        EnsureOpen();

        var gpus = new List<GpuMetrics>();

        if (_computer is not null)
        {
            try
            {
                double? cpuPackage = null, cpuMax = null, anyMax = null;

                foreach (var hardware in _computer.Hardware)
                {
                    Collect(hardware, ref cpuPackage, ref cpuMax, ref anyMax, gpus);
                }

                if (cpuPackage is not null)
                    return new TemperatureReading(cpuPackage, "Sensor de CPU (LibreHardwareMonitor)", false, true, gpus);

                if (cpuMax is not null)
                    return new TemperatureReading(cpuMax, "Núcleos de CPU (LibreHardwareMonitor)", false, true, gpus);

                if (anyMax is not null)
                    return new TemperatureReading(anyMax, "Sensor de hardware (LibreHardwareMonitor)", false, true, gpus);
            }
            catch
            {
                // Sensores no disponibles con el monitor de hardware.
            }
        }

        // Respaldo por WMI: en muchos portátiles devuelve un valor ACPI fijo
        // (por ejemplo 25 °C), así que se marca como aproximado.
        double? wmi = SystemInfoProvider.ReadTemperature();
        if (wmi is not null)
        {
            return new TemperatureReading(wmi, "ACPI / WMI (aproximado)", true, false, gpus);
        }

        return new TemperatureReading(null, "No disponible", false, false, gpus);
    }

    private void EnsureOpen()
    {
        if (_initTried) return;
        _initTried = true;

        try
        {
            _computer = new Computer
            {
                IsCpuEnabled = true,
                IsMotherboardEnabled = true,
                IsGpuEnabled = true
            };
            _computer.Open();
        }
        catch
        {
            _computer = null;
        }
    }

    private static void Collect(IHardware hardware,
        ref double? cpuPackage, ref double? cpuMax, ref double? anyMax, List<GpuMetrics> gpus)
    {
        if (IsGpu(hardware.HardwareType))
        {
            var metrics = ReadGpu(hardware);
            if (metrics is not null) gpus.Add(metrics);
        }
        else
        {
            bool isCpu = hardware.HardwareType == HardwareType.Cpu;
            ReadCpu(hardware, isCpu, ref cpuPackage, ref cpuMax, ref anyMax);
        }

        foreach (var sub in hardware.SubHardware)
        {
            Collect(sub, ref cpuPackage, ref cpuMax, ref anyMax, gpus);
        }
    }

    private static bool IsGpu(HardwareType type) =>
        type is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;

    private static void ReadCpu(IHardware hardware, bool isCpu,
        ref double? cpuPackage, ref double? cpuMax, ref double? anyMax)
    {
        try
        {
            hardware.Update();

            foreach (var sensor in hardware.Sensors)
            {
                if (sensor.SensorType != SensorType.Temperature) continue;
                if (sensor.Value is not float value || value <= 0 || value >= 150) continue;

                anyMax = anyMax is null ? value : Math.Max(anyMax.Value, value);
                if (!isCpu) continue;

                cpuMax = cpuMax is null ? value : Math.Max(cpuMax.Value, value);

                if (sensor.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                {
                    cpuPackage = cpuPackage is null ? value : Math.Max(cpuPackage.Value, value);
                }
            }
        }
        catch
        {
            // Un sensor individual puede fallar.
        }
    }

    private static GpuMetrics? ReadGpu(IHardware hardware)
    {
        try
        {
            hardware.Update();

            double? temp = null, load = null;
            double? coreClock = null, memClock = null;
            double? memUsed = null, memTotal = null, memFree = null;

            foreach (var sensor in hardware.Sensors)
            {
                if (sensor.Value is not float value) continue;

                switch (sensor.SensorType)
                {
                    case SensorType.Temperature when value > 0 && value < 150:
                        bool isCore = sensor.Name.Contains("Core", StringComparison.OrdinalIgnoreCase);
                        if (isCore || temp is null) temp = isCore ? value : temp ?? value;
                        break;

                    case SensorType.Load:
                        if (sensor.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                            load = value;
                        break;

                    case SensorType.Clock:
                        if (sensor.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                            coreClock = value;
                        else if (sensor.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase))
                            memClock = value;
                        break;

                    case SensorType.SmallData:
                        if (sensor.Name.Contains("Memory Used", StringComparison.OrdinalIgnoreCase))
                            memUsed = value;
                        else if (sensor.Name.Contains("Memory Total", StringComparison.OrdinalIgnoreCase))
                            memTotal = value;
                        else if (sensor.Name.Contains("Memory Free", StringComparison.OrdinalIgnoreCase))
                            memFree = value;
                        break;
                }
            }

            if (memTotal is null && memUsed is not null && memFree is not null)
                memTotal = memUsed + memFree;

            return new GpuMetrics(hardware.Name, temp, load, coreClock, memClock, memUsed, memTotal);
        }
        catch
        {
            return null;
        }
    }

    public void Reset()
    {
        try { _computer?.Close(); } catch { }
        _computer = null;
        _initTried = false;
    }

    public void Dispose()
    {
        try { _computer?.Close(); } catch { }
        _computer = null;
    }
}
