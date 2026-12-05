using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace TurboPC_App;

internal static class SensorDriverInstaller
{
    // Instalador oficial de PawnIO (driver firmado que usa LibreHardwareMonitor).
    private const string InstallerUrl =
        "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe";

    // Hash oficial del instalador 2.2.0 para verificar que no fue alterado.
    private const string ExpectedSha256 =
        "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032";

    private const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\PawnIO";

    public static bool IsInstalled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(ServiceKey);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<OptimizationResult> InstallAsync()
    {
        string path = Path.Combine(Path.GetTempPath(), "PawnIO_setup.exe");

        try
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) })
            {
                byte[] data = await http.GetByteArrayAsync(InstallerUrl);
                await File.WriteAllBytesAsync(path, data);
            }

            byte[] fileBytes = await File.ReadAllBytesAsync(path);
            string hash = Convert.ToHexString(SHA256.HashData(fileBytes));

            if (!string.Equals(hash, ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                return new OptimizationResult(false,
                    "El instalador descargado no coincide con la firma esperada. Se canceló por seguridad.");
            }

            var psi = new ProcessStartInfo
            {
                FileName = path,
                Arguments = "-install -silent",
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process is null)
            {
                return new OptimizationResult(false, "No se pudo iniciar el instalador de PawnIO.");
            }

            if (!process.WaitForExit(120000))
            {
                try { process.Kill(true); } catch { }
                return new OptimizationResult(false, "La instalación tardó demasiado y se canceló.");
            }

            // 3010 = instalado correctamente, pero requiere reinicio.
            if (process.ExitCode != 0 && process.ExitCode != 3010)
            {
                return new OptimizationResult(false,
                    $"El instalador de PawnIO devolvió el código {process.ExitCode}.");
            }

            bool installed = IsInstalled();

            if (!installed)
            {
                return new OptimizationResult(false,
                    "La instalación terminó pero el driver no se detecta. Reinicia el equipo e inténtalo de nuevo.");
            }

            return new OptimizationResult(true,
                process.ExitCode == 3010
                    ? "Driver de sensores PawnIO instalado. Reinicia el equipo para que la temperatura aparezca."
                    : "Driver de sensores PawnIO instalado correctamente.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false,
                "No se pudo instalar el driver de sensores: " + ex.Message);
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
