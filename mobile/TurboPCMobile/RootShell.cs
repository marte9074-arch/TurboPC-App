using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace TurboPCMobile;

public sealed class ShellResult
{
    public int ExitCode { get; init; }
    public string StdOut { get; init; } = "";
    public string StdErr { get; init; } = "";
    public bool TimedOut { get; init; }
}

public sealed class RootShell
{
    private static readonly string[] SuPaths =
    {
        "/vendor/bin/su",
        "/system/bin/su",
        "/system/xbin/su",
        "/sbin/su",
        "/su/bin/su"
    };

    private bool _checked;
    private bool _available;
    private string _message = "No comprobado";

    public bool Available => _available;
    public bool Checked => _checked;
    public string Message => _message;

    public RootStatus Status()
    {
        return new RootStatus
        {
            Checked = _checked,
            Available = _available,
            Message = _message,
            Mode = _available ? "su" : ""
        };
    }

    public void Reset()
    {
        _checked = false;
        _available = false;
        _message = "No comprobado";
    }

    public async Task<RootStatus> EnsureAvailableAsync()
    {
        if (_checked)
        {
            return Status();
        }

        _message = "Solicitando root…";
        var result = await RunAsync("id", 25000, true).ConfigureAwait(false);

        _checked = true;
        _available = !result.TimedOut
            && result.ExitCode == 0
            && result.StdOut.Contains("uid=0", StringComparison.Ordinal);

        if (_available)
        {
            _message = "Root disponible";
        }
        else if (result.TimedOut)
        {
            _message = "Sin respuesta de root";
        }
        else
        {
            string error = result.StdErr.Trim();
            if (error.Length > 120)
            {
                error = error[..120];
            }

            if (error.Contains("no se encontró el binario su", StringComparison.OrdinalIgnoreCase))
            {
                _message = "Sin root: no se encontró el binario su";
            }
            else
            {
                _message = string.IsNullOrWhiteSpace(error)
                    ? "Root no concedido"
                    : $"Root no concedido: {error}";
            }
        }

        return Status();
    }

    public Task<ShellResult> RunRootAsync(string command, int timeoutMs = 15000)
    {
        return RunAsync(command, timeoutMs, true);
    }

    public async Task<ShellResult> RunAsync(string command, int timeoutMs, bool root)
    {
        Java.Lang.Process? process = null;
        try
        {
            string[] arguments = root
                ? new[] { FindSu(), "-c", command }
                : new[] { "sh", "-c", command };

            process = Java.Lang.Runtime.GetRuntime()?.Exec(arguments);
            if (process is null)
            {
                return new ShellResult { ExitCode = -1, StdErr = "No se pudo crear el proceso" };
            }

            var stdoutTask = Task.Run(() => ReadAll(process.InputStream));
            var stderrTask = Task.Run(() => ReadAll(process.ErrorStream));
            var waitTask = Task.Run(() => process.WaitFor());

            var completed = await Task.WhenAny(waitTask, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (completed != waitTask)
            {
                try { process.Destroy(); } catch { }
                return new ShellResult
                {
                    ExitCode = -1,
                    StdOut = await SafeResult(stdoutTask).ConfigureAwait(false),
                    StdErr = await SafeResult(stderrTask).ConfigureAwait(false),
                    TimedOut = true
                };
            }

            int exitCode = await waitTask.ConfigureAwait(false);
            string stdout = await SafeResult(stdoutTask).ConfigureAwait(false);
            string stderr = await SafeResult(stderrTask).ConfigureAwait(false);

            return new ShellResult
            {
                ExitCode = exitCode,
                StdOut = stdout,
                StdErr = stderr
            };
        }
        catch (Exception ex)
        {
            string message = ex.Message;
            if (root
                && (message.Contains("Error running exec", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("No such file", StringComparison.OrdinalIgnoreCase)))
            {
                message = "No se encontró el binario su";
            }
            return new ShellResult { ExitCode = -1, StdErr = message };
        }
        finally
        {
            try { process?.Destroy(); } catch { }
        }
    }

    private static string FindSu()
    {
        foreach (string path in SuPaths)
        {
            try
            {
                if (File.Exists(path))
                {
                    return path;
                }
            }
            catch
            {
            }
        }

        return "su";
    }

    private static async Task<string> SafeResult(Task<string> task)
    {
        var completed = await Task.WhenAny(task, Task.Delay(2000)).ConfigureAwait(false);
        return completed == task ? await task.ConfigureAwait(false) : "";
    }

    private static string ReadAll(Stream? input)
    {
        var builder = new StringBuilder();
        if (input is null)
        {
            return "";
        }

        try
        {
            using var reader = new StreamReader(input, Encoding.UTF8);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                builder.AppendLine(line);
            }
        }
        catch
        {
        }
        return builder.ToString();
    }
}
