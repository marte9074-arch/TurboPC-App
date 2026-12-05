using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace TurboPC_App;

// Mantiene un túnel "adb reverse tcp:8138 tcp:8138" para cada dispositivo USB
// conectado, de modo que la app Android pueda usar http://127.0.0.1:8138 por cable.
internal sealed class UsbBridge : IDisposable
{
    private const int IntervalMs = 8000;

    private readonly int _port;
    private readonly string? _adbPath;
    private readonly string _logPath = Path.Combine(Path.GetTempPath(), "turbopc_usb.log");
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _enabled = true;
    private volatile int _deviceCount;

    public UsbBridge(int port)
    {
        _port = port;
        _adbPath = FindAdb();
        Log("init adb=" + (_adbPath ?? "NULL"));
    }

    private void Log(string message)
    {
        try
        {
            File.WriteAllText(_logPath, $"{DateTime.Now:HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    public string? AdbPath => _adbPath;
    public volatile string Status = "USB: iniciando";
    public string? LastError { get; private set; }
    public int DeviceCount => _deviceCount;
    public bool Enabled => _enabled;

    public void Start()
    {
        if (_running) return;
        _running = true;

        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "TurboPC-UsbBridge"
        };
        _thread.Start();
    }

    private void Loop()
    {
        while (_running)
        {
            try
            {
                SetupOnce();
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Status = "USB: error";
                Log("loop error: " + ex.Message);
            }

            for (int i = 0; i < IntervalMs / 250 && _running; i++)
            {
                Thread.Sleep(250);
            }
        }
    }

    public void SetupOnce()
    {
        if (_adbPath is null)
        {
            Status = "USB: adb no encontrado";
            Log("setup: adb NULL");
            return;
        }

        var devices = ListDevices();
        _deviceCount = devices.Count;
        Log($"setup: devices={devices.Count} [{string.Join(",", devices)}]");

        if (!_enabled)
        {
            Status = $"USB: desactivado ({devices.Count})";
            return;
        }

        if (devices.Count == 0)
        {
            Status = "USB: sin dispositivos";
            return;
        }

        int ready = 0;
        foreach (var serial in devices)
        {
            if (EnsureReverse(serial)) ready++;
        }

        Status = ready > 0 ? $"USB listo ({ready})" : "USB: no disponible";
        Log($"setup: ready={ready} status={Status}");
    }

    private bool EnsureReverse(string serial)
    {
        var (listCode, listOut, listErr) = Run($"-s {serial} reverse --list");
        Log($"rev-list {serial} code={listCode} out='{listOut.Trim()}' err='{listErr.Trim()}'");

        if (listCode == 0 && listOut.Contains($"tcp:{_port} tcp:{_port}", StringComparison.Ordinal))
        {
            return true;
        }

        var (code, _, err) = Run($"-s {serial} reverse tcp:{_port} tcp:{_port}");
        Log($"rev-add {serial} code={code} err='{err.Trim()}'");
        return code == 0;
    }

    private List<string> ListDevices()
    {
        var result = new List<string>();
        var (code, stdout, stderr) = Run("devices");

        if (code != 0 && string.IsNullOrWhiteSpace(stdout))
        {
            LastError = stderr;
            return result;
        }

        foreach (var raw in stdout.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("*", StringComparison.Ordinal)) continue;
            if (line.StartsWith("adb", StringComparison.OrdinalIgnoreCase)) continue;

            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            if (!string.Equals(parts[1], "device", StringComparison.Ordinal)) continue;

            result.Add(parts[0]);
        }

        return result;
    }

    private (int Code, string Out, string Err) Run(string arguments, int timeoutMs = 10000)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _adbPath!,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var process = new Process { StartInfo = psi };
            process.Start();

            var outTask = process.StandardOutput.ReadToEndAsync();
            var errTask = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(true); } catch { }
                return (-1, "", "timeout");
            }

            string output = outTask.Wait(2000) ? outTask.Result : "";
            string error = errTask.Wait(2000) ? errTask.Result : "";
            return (process.ExitCode, output, error);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }

    private static string? FindAdb()
    {
        var candidates = new List<string>();

        void AddFile(params string[] parts)
        {
            try { candidates.Add(Path.Combine(parts)); } catch { }
        }

        AddFile(AppContext.BaseDirectory, "adb.exe");
        AddFile(AppContext.BaseDirectory, "platform-tools", "adb.exe");

        string? localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        string? userProfile = Environment.GetEnvironmentVariable("USERPROFILE");
        string? androidHome = Environment.GetEnvironmentVariable("ANDROID_HOME");
        string? androidSdkRoot = Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT");

        AddFile(localAppData ?? "", "Android", "Sdk", "platform-tools", "adb.exe");
        AddFile(localAppData ?? "", "TurboPC-Mobile", "android-sdk", "platform-tools", "adb.exe");
        AddFile(userProfile ?? "", "AppData", "Local", "Android", "Sdk", "platform-tools", "adb.exe");
        AddFile(userProfile ?? "", "Documents", "platform-tools-latest-windows", "platform-tools", "adb.exe");
        AddFile(androidHome ?? "", "platform-tools", "adb.exe");
        AddFile(androidSdkRoot ?? "", "platform-tools", "adb.exe");

        string? path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(path))
        {
            foreach (var dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                AddFile(dir.Trim(), "adb.exe");
            }
        }

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            try
            {
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
            }
        }

        return null;
    }

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        if (!enabled)
        {
            ClearReverse();
            Status = $"USB: desactivado ({_deviceCount})";
        }
        else
        {
            Status = "USB: activando";
        }
    }

    public void ClearReverse()
    {
        if (_adbPath is null) return;
        foreach (var serial in ListDevices())
        {
            Run($"-s {serial} reverse --remove-all");
        }
        Log("reverse clear");
    }

    public void Stop()
    {
        _running = false;
        _thread = null;
    }

    public void Dispose() => Stop();
}
