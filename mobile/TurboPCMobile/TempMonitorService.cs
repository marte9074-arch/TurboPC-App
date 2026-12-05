using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace TurboPCMobile;

[Service(
    Name = "com.turbopc.mobile.TempMonitorService",
    Exported = false,
    ForegroundServiceType = ForegroundService.TypeSpecialUse)]
public sealed class TempMonitorService : Service
{
    public const string ActionStart = "com.turbopc.mobile.action.START_MONITOR";
    public const string ActionStop = "com.turbopc.mobile.action.STOP_MONITOR";

    private const string ChannelId = "turbo_temp_monitor";
    private const int NotificationId = 2107;
    private const int UpdateIntervalMs = 5000;

    private readonly RootShell _root = new();
    private Handler? _handler;
    private Action? _tick;
    private bool _running;
    private bool _rootChecked;
    private bool _rootAvailable;

    public static bool IsRunning { get; private set; }

    public override void OnCreate()
    {
        base.OnCreate();
        _handler = new Handler(Looper.MainLooper!);
        CreateChannel();
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionStop)
        {
            StopMonitor();
            return StartCommandResult.NotSticky;
        }

        if (!_running)
        {
            _running = true;
            IsRunning = true;
            StartInForeground("Leyendo CPU y GPU…");

            _tick = () => _ = UpdateAsync();
            _handler?.PostDelayed(_tick, 1000);
        }

        return StartCommandResult.Sticky;
    }

    public override void OnDestroy()
    {
        _running = false;
        IsRunning = false;
        if (_tick is not null)
        {
            _handler?.RemoveCallbacks(_tick);
        }
        base.OnDestroy();
    }

    public override IBinder? OnBind(Intent? intent) => null;

    private async Task UpdateAsync()
    {
        if (!_running)
        {
            return;
        }

        string text;
        try
        {
            text = await ReadTemperaturesAsync();
        }
        catch
        {
            text = "No se pudieron leer los sensores.";
        }

        if (!_running)
        {
            return;
        }

        var manager = (NotificationManager?)GetSystemService(NotificationService);
        manager?.Notify(NotificationId, BuildNotification(text));

        if (_running && _tick is not null)
        {
            _handler?.PostDelayed(_tick, UpdateIntervalMs);
        }
    }

    private async Task<string> ReadTemperaturesAsync()
    {
        var thermal = new List<(string Name, double Temp)>();
        double? gpuValue = null;
        double? batteryValue = null;

        bool rootTimedOut = false;
        if (_rootChecked && !_rootAvailable)
        {
            ReadFromSysFs(thermal, ref gpuValue, ref batteryValue);
        }
        else
        {
            var result = await _root.RunRootAsync(ProbeCommand, 8000);
            _rootChecked = true;
            _rootAvailable = !result.TimedOut && result.ExitCode == 0;
            rootTimedOut = result.TimedOut;

            if (_rootAvailable)
            {
                ParseRootOutput(result.StdOut, thermal, ref gpuValue, ref batteryValue);
            }
            else
            {
                ReadFromSysFs(thermal, ref gpuValue, ref batteryValue);
            }
        }

        batteryValue ??= TryBatteryManagerTemperature();

        double? cpu = thermal
            .Where(item => IsCpuSensor(item.Name))
            .Select(item => (double?)item.Temp)
            .Max();

        if (gpuValue is null)
        {
            gpuValue = thermal
                .Where(item => item.Name.Contains("gpu", StringComparison.OrdinalIgnoreCase)
                    || item.Name.Contains("g3d", StringComparison.OrdinalIgnoreCase))
                .Select(item => (double?)item.Temp)
                .Max();
        }

        var pieces = new List<string>();
        if (cpu is double cpuTemp)
        {
            pieces.Add($"CPU {cpuTemp:0} °C");
        }
        if (gpuValue is double gpuTemp)
        {
            pieces.Add($"GPU {gpuTemp:0} °C");
        }
        if (batteryValue is double batteryTemp)
        {
            pieces.Add($"Batería {batteryTemp:0} °C");
        }

        if (pieces.Count > 0)
        {
            return string.Join(" · ", pieces);
        }

        return rootTimedOut
            ? "Root sin respuesta. Revisa Magisk."
            : "Sensores térmicos no disponibles en este kernel.";
    }

    private static void ParseRootOutput(
        string output,
        List<(string Name, double Temp)> thermal,
        ref double? gpuValue,
        ref double? batteryValue)
    {
        foreach (string rawLine in output.Replace("\r\n", "\n").Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            string[] parts = line.Split('|');
            if (parts[0] == "T" && parts.Length >= 3)
            {
                double? value = NormalizeThermal(parts[2]);
                if (value is double temperature && temperature > -20 && temperature < 150)
                {
                    thermal.Add((parts[1].Trim(), temperature));
                }
            }
            else if (parts[0] == "GPU" && parts.Length >= 2)
            {
                gpuValue = ParseDouble(parts[1]);
            }
            else if (parts[0] == "BATT" && parts.Length >= 2)
            {
                double? value = NormalizeThermal(parts[1]);
                if (value is double temperature)
                {
                    batteryValue = temperature;
                }
            }
        }
    }

    private static void ReadFromSysFs(
        List<(string Name, double Temp)> thermal,
        ref double? gpuValue,
        ref double? batteryValue)
    {
        try
        {
            foreach (string zone in Directory.EnumerateDirectories("/sys/class/thermal"))
            {
                string? name = TryReadFile(Path.Combine(zone, "type"))?.Trim();
                string? raw = TryReadFile(Path.Combine(zone, "temp"))?.Trim();
                if (string.IsNullOrWhiteSpace(name) || raw is null)
                {
                    continue;
                }

                double? value = NormalizeThermal(raw);
                if (value is double temperature && temperature > -20 && temperature < 150)
                {
                    thermal.Add((name, temperature));
                }
            }
        }
        catch
        {
        }

        gpuValue ??= NormalizeThermal(TryReadFile("/sys/kernel/gpu/gpu_tmu") ?? string.Empty);

        double? battery = NormalizeThermal(
            TryReadFile("/sys/class/power_supply/battery/temp") ?? string.Empty);
        if (battery is not null)
        {
            batteryValue = battery;
        }
    }

    private static string? TryReadFile(string path)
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

    private double? TryBatteryManagerTemperature()
    {
        try
        {
            var filter = new IntentFilter(Intent.ActionBatteryChanged);
            var status = RegisterReceiver(null, filter);
            int tenths = status?.GetIntExtra("temperature", int.MinValue) ?? int.MinValue;
            if (tenths == int.MinValue || tenths == 0)
            {
                return null;
            }

            double celsius = tenths / 10.0;
            return celsius > -20 && celsius < 150 ? Math.Round(celsius, 1) : null;
        }
        catch
        {
            return null;
        }
    }

    private void StartInForeground(string text)
    {
        var notification = BuildNotification(text);
        if (Build.VERSION.SdkInt >= BuildVersionCodes.UpsideDownCake)
        {
            StartForeground(NotificationId, notification, ForegroundService.TypeSpecialUse);
        }
        else
        {
            StartForeground(NotificationId, notification);
        }
    }

    private void StopMonitor()
    {
        _running = false;
        IsRunning = false;
        if (_tick is not null)
        {
            _handler?.RemoveCallbacks(_tick);
        }
        StopForeground(true);
        StopSelf();
    }

    private Notification BuildNotification(string text)
    {
        var builder = Build.VERSION.SdkInt >= BuildVersionCodes.O
            ? new Notification.Builder(this, ChannelId)
            : new Notification.Builder(this);

        builder
            .SetContentTitle("Turbo Android · Monitor")
            .SetContentText(text)
            .SetSmallIcon(Resource.Drawable.ic_stat_temp)
            .SetContentIntent(OpenAppIntent())
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetShowWhen(false)
            .SetCategory("service")
            .SetVisibility(NotificationVisibility.Public);

        if (Build.VERSION.SdkInt >= BuildVersionCodes.JellyBean)
        {
            builder.SetStyle(new Notification.BigTextStyle().BigText(text));
        }

        var stop = new Intent(this, typeof(TempMonitorService));
        stop.SetAction(ActionStop);
        var stopPending = PendingIntent.GetService(this, 2, stop, PendingFlags());
        builder.AddAction(new Notification.Action.Builder(
            Resource.Drawable.ic_stat_stop,
            "Detener",
            stopPending).Build());

        return builder.Build();
    }

    private PendingIntent OpenAppIntent()
    {
        var intent = new Intent(this, typeof(MainActivity));
        intent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(this, 1, intent, PendingFlags())!;
    }

    private static PendingIntentFlags PendingFlags()
    {
        return Build.VERSION.SdkInt >= BuildVersionCodes.M
            ? PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable
            : PendingIntentFlags.UpdateCurrent;
    }

    private void CreateChannel()
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O)
        {
            return;
        }

        var manager = (NotificationManager?)GetSystemService(NotificationService);
        if (manager is null)
        {
            return;
        }

        var channel = new NotificationChannel(
            ChannelId,
            "Temperatura de CPU y GPU",
            NotificationImportance.Low)
        {
            Description = "Monitor en segundo plano para juegos",
            LockscreenVisibility = NotificationVisibility.Public
        };
        channel.SetShowBadge(false);
        manager.CreateNotificationChannel(channel);
    }

    private static bool IsCpuSensor(string name)
    {
        return name.Contains("cpu", StringComparison.OrdinalIgnoreCase)
            || name.Contains("big", StringComparison.OrdinalIgnoreCase)
            || name.Contains("little", StringComparison.OrdinalIgnoreCase)
            || name.Contains("mid", StringComparison.OrdinalIgnoreCase)
            || name.Contains("cluster", StringComparison.OrdinalIgnoreCase);
    }

    private static double? NormalizeThermal(string value)
    {
        double parsed = ParseDouble(value) ?? 0;
        if (parsed == 0)
        {
            return null;
        }
        if (Math.Abs(parsed) >= 1000)
        {
            parsed /= 1000.0;
        }
        else if (Math.Abs(parsed) >= 200)
        {
            parsed /= 10.0;
        }
        return Math.Round(parsed, 1);
    }

    private static double? ParseDouble(string? value)
    {
        return double.TryParse(
            value?.Trim(),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out double parsed)
            ? parsed
            : null;
    }

    private const string ProbeCommand = """
for z in /sys/class/thermal/thermal_zone*; do
  [ -r "$z/type" ] || continue
  n=$(cat "$z/type" 2>/dev/null)
  v=$(cat "$z/temp" 2>/dev/null)
  echo "T|$n|$v"
done
v=$(cat /sys/kernel/gpu/gpu_tmu 2>/dev/null)
echo "GPU|$v"
v=$(cat /sys/class/power_supply/battery/temp 2>/dev/null)
echo "BATT|$v"
""";
}
