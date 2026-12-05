using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading.Tasks;

namespace TurboPC_App;

internal sealed record OptimizationResult(bool Success, string Message);

internal sealed record TopCpuApp(string Name, int Pid, double CpuPercent);

internal static class OptimizationService
{
    private const double Gb = 1024.0 * 1024.0 * 1024.0;
    private const string HighPerformanceGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    // -----------------------------------------------------------------
    //  Liberar memoria RAM (recorta el working set de los procesos)
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> FreeRamAsync() => Task.Run(() =>
    {
        double before = GetAvailableGb();
        int trimmed = 0, failed = 0;

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (NativeMethods.EmptyWorkingSet(process.Handle))
                {
                    trimmed++;
                }
                else
                {
                    failed++;
                }
            }
            catch
            {
                failed++;
            }
            finally
            {
                process.Dispose();
            }
        }

        double after = GetAvailableGb();
        double freedMb = Math.Max(0, (after - before) * 1024.0);

        return new OptimizationResult(true,
            $"Se optimizaron {trimmed} procesos y se liberaron aproximadamente {freedMb:N0} MB de RAM.");
    });

    private static double GetAvailableGb()
    {
        var status = NativeMethods.MEMORYSTATUSEX.Create();
        return NativeMethods.GlobalMemoryStatusEx(ref status) ? status.ullAvailPhys / Gb : 0;
    }

    // -----------------------------------------------------------------
    //  Limpiar archivos temporales
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> CleanTempAsync() => Task.Run(() =>
    {
        long freed = 0;

        string userTemp = Path.GetTempPath();
        freed += DeleteDirectoryContents(userTemp);

        try
        {
            string winTemp = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");

            if (!string.Equals(
                    winTemp.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    userTemp.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
            {
                freed += DeleteDirectoryContents(winTemp);
            }
        }
        catch
        {
            // Requiere permisos elevados.
        }

        double mb = freed / 1024.0 / 1024.0;
        return new OptimizationResult(true, freed > 0
            ? $"Se liberaron {mb:N1} MB de archivos temporales."
            : "No había archivos temporales que eliminar.");
    });

    private static long DeleteDirectoryContents(string directory)
    {
        long freed = 0;
        if (!Directory.Exists(directory)) return 0;

        try
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                try
                {
                    long length = new FileInfo(file).Length;
                    File.Delete(file);
                    freed += length;
                }
                catch
                {
                    // Archivo en uso o sin permisos.
                }
            }
        }
        catch
        {
            // No se pudo enumerar.
        }

        try
        {
            foreach (var sub in Directory.EnumerateDirectories(directory))
            {
                try
                {
                    freed += DeleteDirectoryContents(sub);
                    Directory.Delete(sub, true);
                }
                catch
                {
                    // Subcarpeta en uso.
                }
            }
        }
        catch
        {
            // No se pudieron enumerar las subcarpetas.
        }

        return freed;
    }

    // -----------------------------------------------------------------
    //  Vaciar papelera de reciclaje
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> EmptyRecycleBinAsync() => Task.Run(() =>
    {
        try
        {
            int hr = NativeMethods.SHEmptyRecycleBin(
                IntPtr.Zero,
                null,
                NativeMethods.SHERB_NOCONFIRMATION | NativeMethods.SHERB_NOPROGRESSUI | NativeMethods.SHERB_NOSOUND);

            return new OptimizationResult(true,
                hr == 0 ? "La papelera de reciclaje se vació correctamente." : "La papelera ya estaba vacía.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false, "No se pudo vaciar la papelera: " + ex.Message);
        }
    });

    // -----------------------------------------------------------------
    //  Vaciar caché DNS
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> FlushDnsAsync() => Task.Run(() =>
    {
        var output = RunCommand("ipconfig", "/flushdns", 20000);
        return output.Error
            ? new OptimizationResult(false, "No se pudo vaciar el caché DNS: " + output.Message)
            : new OptimizationResult(true, "Caché DNS vaciado. La resolución de dominios será más limpia.");
    });

    // -----------------------------------------------------------------
    //  Activar plan de energía de alto rendimiento
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> SetHighPerformanceAsync() => Task.Run(() =>
    {
        var output = RunCommand("powercfg", $"/setactive {HighPerformanceGuid}", 20000);
        if (output.Error)
        {
            return new OptimizationResult(false,
                "No se pudo activar el plan de alto rendimiento (requiere permisos de administrador o el equipo no lo tiene disponible).");
        }

        return new OptimizationResult(true, "Plan de energía de alto rendimiento activado.");
    });

    // -----------------------------------------------------------------
    //  Optimizar unidad (TRIM en SSD / desfragmentar en HDD)
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> OptimizeDiskAsync(string driveLetter) => Task.Run(() =>
    {
        string letter = string.IsNullOrWhiteSpace(driveLetter) ? "C" : driveLetter.TrimEnd(':', '\\', '/');
        var output = RunCommand("defrag", $"{letter}: /O /U", 300000);

        if (output.Error)
        {
            return new OptimizationResult(false,
                "La optimización del disco requiere permisos de administrador o no está disponible.");
        }

        return new OptimizationResult(true, $"Optimización de la unidad {letter}: completada.");
    });

    // -----------------------------------------------------------------
    //  Limpiar caché de Windows Update
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> CleanWindowsUpdateAsync() => Task.Run(() =>
    {
        if (!IsAdministrator())
        {
            return new OptimizationResult(false,
                "Necesitas ejecutar TurboPC como administrador para limpiar la caché de Windows Update.");
        }

        try
        {
            RunCommand("net", "stop wuauserv", 30000);
            RunCommand("net", "stop bits", 30000);

            string download = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "SoftwareDistribution", "Download");

            long freed = DeleteDirectoryContents(download);

            RunCommand("net", "start wuauserv", 30000);
            RunCommand("net", "start bits", 30000);

            double mb = freed / 1024.0 / 1024.0;
            return new OptimizationResult(true, freed > 0
                ? $"Se liberaron {mb:N1} MB de la caché de Windows Update."
                : "No había archivos de Windows Update que eliminar.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false, "No se pudo limpiar Windows Update: " + ex.Message);
        }
    });

    // -----------------------------------------------------------------
    //  Modo gaming
    // -----------------------------------------------------------------
    public static async Task<OptimizationResult> ActivateGamingModeAsync()
    {
        await SetHighPerformanceAsync();
        await FreeRamAsync();
        await FlushDnsAsync();

        try
        {
            using var gameBar = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\GameBar");
            gameBar?.SetValue("AutoGameModeEnabled", 1, Microsoft.Win32.RegistryValueKind.DWord);
            gameBar?.SetValue("AllowAutoGameMode", 1, Microsoft.Win32.RegistryValueKind.DWord);
        }
        catch
        {
            // El Modo juego de Windows no está disponible.
        }

        return new OptimizationResult(true,
            "Modo gaming activado: alto rendimiento, RAM liberada, caché DNS limpia y Modo juego de Windows encendido.");
    }

    // -----------------------------------------------------------------
    //  Limpieza profunda
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> CleanErrorReportsAsync() => Task.Run(() =>
    {
        long freed = 0;

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        string[] targets =
        {
            Path.Combine(programData, "Microsoft", "Windows", "WER"),
            Path.Combine(localAppData, "Microsoft", "Windows", "WER"),
            Path.Combine(windows, "Minidump"),
            Path.Combine(localAppData, "CrashDumps")
        };

        foreach (var dir in targets) freed += DeleteDirectoryContents(dir);

        double mb = freed / 1024.0 / 1024.0;
        return new OptimizationResult(true, freed > 0
            ? $"Se liberaron {mb:N1} MB de reportes de errores y minivolcados."
            : "No había reportes de errores que eliminar.");
    });

    public static Task<OptimizationResult> CleanPrintQueueAsync() => Task.Run(() =>
    {
        RunCommand("net", "stop spooler", 30000);

        string spool = Path.Combine(Environment.SystemDirectory, "spool", "PRINTERS");
        long freed = DeleteDirectoryContents(spool);

        RunCommand("net", "start spooler", 30000);

        double mb = freed / 1024.0 / 1024.0;
        return new OptimizationResult(true, freed > 0
            ? $"Se liberaron {mb:N1} MB de la cola de impresión."
            : "La cola de impresión estaba vacía.");
    });

    public static Task<OptimizationResult> CleanThumbnailCacheAsync() => Task.Run(() =>
    {
        string explorer = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "Windows", "Explorer");

        long freed = 0;
        int removed = 0;

        try
        {
            foreach (var pattern in new[] { "thumbcache_*.db", "iconcache_*.db" })
            {
                foreach (var file in Directory.EnumerateFiles(explorer, pattern))
                {
                    try
                    {
                        long length = new FileInfo(file).Length;
                        File.Delete(file);
                        freed += length;
                        removed++;
                    }
                    catch
                    {
                        // Archivo en uso por el Explorador.
                    }
                }
            }
        }
        catch
        {
            // Carpeta no accesible.
        }

        double mb = freed / 1024.0 / 1024.0;
        return new OptimizationResult(true, removed > 0
            ? $"Se limpiaron {removed} archivos de miniaturas ({mb:N1} MB). Reinicia el Explorador si ves iconos en blanco."
            : "No se pudieron borrar las cachés (pueden estar en uso). Reinicia el Explorador e inténtalo de nuevo.");
    });

    public static Task<OptimizationResult> CleanStoreCacheAsync() => Task.Run(() =>
    {
        string packages = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");

        string[] names =
        {
            "Microsoft.WindowsStore_8wekyb3d8bbwe",
            "Microsoft.StorePurchaseApp_8wekyb3d8bbwe"
        };

        long freed = 0;

        foreach (var name in names)
        {
            string baseDir = Path.Combine(packages, name);
            freed += DeleteDirectoryContents(Path.Combine(baseDir, "LocalCache"));
            freed += DeleteDirectoryContents(Path.Combine(baseDir, "TempState"));
        }

        double mb = freed / 1024.0 / 1024.0;
        return new OptimizationResult(true, freed > 0
            ? $"Se liberaron {mb:N1} MB de la caché de Microsoft Store."
            : "No había caché de Microsoft Store que eliminar.");
    });

    public static Task<OptimizationResult> CleanDeliveryOptimizationAsync() => Task.Run(() =>
    {
        long freed = 0;

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        freed += DeleteDirectoryContents(Path.Combine(windows, "SoftwareDistribution", "DeliveryOptimization"));
        freed += DeleteDirectoryContents(Path.Combine(
            windows, "ServiceProfiles", "NetworkService", "AppData", "Local",
            "Microsoft", "Windows", "DeliveryOptimization"));

        RunCommand("powershell",
            "-NoProfile -NonInteractive -Command \"Delete-DeliveryOptimizationCache -Force -ErrorAction SilentlyContinue\"",
            60000);

        double mb = freed / 1024.0 / 1024.0;
        return new OptimizationResult(true, freed > 0
            ? $"Se liberaron {mb:N1} MB de Delivery Optimization."
            : "No había archivos de Delivery Optimization que eliminar.");
    });

    // -----------------------------------------------------------------
    //  Red
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> SetDnsAsync(string primary, string secondary) => Task.Run(() =>
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT * FROM Win32_NetworkAdapterConfiguration WHERE IPEnabled = TRUE");

            int changed = 0;

            foreach (ManagementObject mo in searcher.Get())
            {
                try
                {
                    var args = mo.GetMethodParameters("SetDNSServerSearchOrder");
                    args["DNSServerSearchOrder"] = new[] { primary, secondary };
                    var result = mo.InvokeMethod("SetDNSServerSearchOrder", args, null);

                    if (Convert.ToUInt32(result?["ReturnValue"] ?? 1) == 0)
                    {
                        changed++;
                    }
                }
                catch
                {
                    // Un adaptador puede rechazar el cambio.
                }
                finally
                {
                    mo.Dispose();
                }
            }

            return changed > 0
                ? new OptimizationResult(true, $"DNS cambiado a {primary} / {secondary} en {changed} adaptador(es).")
                : new OptimizationResult(false, "No se pudo cambiar el DNS. Requiere administrador o no hay adaptadores activos.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false, "No se pudo cambiar el DNS: " + ex.Message);
        }
    });

    public static Task<OptimizationResult> FlushArpRenewAsync() => Task.Run(() =>
    {
        RunCommand("arp", "-d *", 20000);
        var renew = RunCommand("ipconfig", "/renew", 60000);

        return renew.Error
            ? new OptimizationResult(false, "No se pudo renovar la dirección IP: " + renew.Message)
            : new OptimizationResult(true, "Caché ARP vaciada y dirección IP renovada.");
    });

    public static Task<OptimizationResult> ResetNetworkStackAsync() => Task.Run(() =>
    {
        var winsock = RunCommand("netsh", "winsock reset", 30000);
        var ip = RunCommand("netsh", "int ip reset", 60000);

        bool ok = !winsock.Error && !ip.Error;
        return new OptimizationResult(ok, ok
            ? "Pila de red restablecida. Reinicia el equipo para completar el cambio."
            : "No se pudo restablecer la pila de red. Ejecuta TurboPC como administrador.");
    });

    // -----------------------------------------------------------------
    //  Rendimiento y energía
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> SetUltimatePerformanceAsync() => Task.Run(() =>
    {
        const string ultimate = "e9a42b02-d5df-448d-aa00-03f14749eb61";

        var set = RunCommand("powercfg", $"/setactive {ultimate}", 20000);

        if (set.Error)
        {
            // En algunas ediciones el plan está oculto: se duplica primero.
            var duplicate = RunCommand("powercfg", $"-duplicatescheme {ultimate}", 20000);

            if (!duplicate.Error)
            {
                var match = System.Text.RegularExpressions.Regex.Match(
                    duplicate.Message, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");

                string guid = match.Success ? match.Value : ultimate;
                set = RunCommand("powercfg", $"/setactive {guid}", 20000);
            }
        }

        return set.Error
            ? new OptimizationResult(false, "No se pudo activar el plan de rendimiento máximo en esta edición de Windows.")
            : new OptimizationResult(true, "Plan de rendimiento máximo (Ultimate Performance) activado.");
    });

    public static Task<OptimizationResult> SetVisualEffectsPerformanceAsync() => Task.Run(() =>
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects");

            key?.SetValue("VisualFXSetting", 2, Microsoft.Win32.RegistryValueKind.DWord);

            NativeMethods.SystemParametersInfo(
                NativeMethods.SPI_SETUIEFFECTS, 0, IntPtr.Zero,
                NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);

            return new OptimizationResult(true, "Efectos visuales ajustados para máximo rendimiento.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false, "No se pudieron ajustar los efectos visuales: " + ex.Message);
        }
    });

    public static Task<OptimizationResult> DisableTelemetryAsync() => Task.Run(() =>
    {
        try
        {
            using (var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(
                       @"SOFTWARE\Policies\Microsoft\Windows\DataCollection"))
            {
                key?.SetValue("AllowTelemetry", 0, Microsoft.Win32.RegistryValueKind.DWord);
            }

            using (var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(
                       @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection"))
            {
                key?.SetValue("AllowTelemetry", 0, Microsoft.Win32.RegistryValueKind.DWord);
            }

            RunCommand("sc", "config DiagTrack start= disabled", 20000);
            RunCommand("sc", "stop DiagTrack", 20000);
            RunCommand("sc", "config dmwappushservice start= disabled", 20000);
            RunCommand("sc", "stop dmwappushservice", 20000);

            return new OptimizationResult(true, "Telemetría de Windows desactivada. Se aplicará por completo tras reiniciar.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false, "No se pudo desactivar la telemetría: " + ex.Message);
        }
    });

    // -----------------------------------------------------------------
    //  Mantenimiento
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> RestartExplorerAsync() => Task.Run(() =>
    {
        try
        {
            RunCommand("taskkill", "/f /im explorer.exe", 20000);
            System.Threading.Thread.Sleep(1500);
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
            return new OptimizationResult(true, "Explorador de Windows reiniciado.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false, "No se pudo reiniciar el Explorador: " + ex.Message);
        }
    });

    public static Task<OptimizationResult> RepairSystemFilesAsync() => Task.Run(() =>
    {
        var dism = RunCommand("DISM", "/Online /Cleanup-Image /RestoreHealth", 1800000);
        var sfc = RunCommand("sfc", "/scannow", 1800000);

        bool ok = !dism.Error && !sfc.Error;
        return new OptimizationResult(ok, ok
            ? "Reparación de archivos del sistema completada (DISM y SFC)."
            : "La reparación terminó con avisos. Asegúrate de ejecutar TurboPC como administrador.");
    });

    public static Task<OptimizationResult> ScheduleWeeklyCleanupAsync() => Task.Run(() =>
    {
        string scriptPath = Path.Combine(Path.GetTempPath(), "turbopc_cleanup.ps1");

        string script =
            "$action = New-ScheduledTaskAction -Execute 'cmd.exe' -Argument '/c del /q /f /s \"%TEMP%\\*\" >nul 2>&1 & del /q /f /s \"%WINDIR%\\Temp\\*\" >nul 2>&1';" +
            "$trigger = New-ScheduledTaskTrigger -Weekly -DaysOfWeek Sunday -At 3am;" +
            "Register-ScheduledTask -TaskName 'TurboPC Limpieza semanal' -Action $action -Trigger $trigger -RunLevel Highest -Force | Out-Null";

        try
        {
            File.WriteAllText(scriptPath, script);

            var result = RunCommand("powershell",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPath}\"", 60000);

            return result.Error
                ? new OptimizationResult(false, "No se pudo crear la tarea programada: " + result.Message)
                : new OptimizationResult(true,
                    "Tarea 'TurboPC Limpieza semanal' creada: cada domingo a las 3:00 limpiará temporales.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false, "No se pudo programar la limpieza: " + ex.Message);
        }
        finally
        {
            try { if (File.Exists(scriptPath)) File.Delete(scriptPath); } catch { }
        }
    });

    // -----------------------------------------------------------------
    //  Avanzado
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> DisableUnnecessaryServicesAsync() => Task.Run(() =>
    {
        string[] services =
        {
            "DiagTrack", "dmwappushservice", "MapsBroker", "RetailDemo", "Fax", "RemoteRegistry"
        };

        int changed = 0;

        foreach (var service in services)
        {
            var config = RunCommand("sc", $"config {service} start= disabled", 20000);
            RunCommand("sc", $"stop {service}", 20000);
            if (!config.Error) changed++;
        }

        return new OptimizationResult(changed > 0,
            changed > 0
                ? $"Se desactivaron {changed} servicios innecesarios. Reinicia para liberar recursos."
                : "No se pudo desactivar ningún servicio. Requiere administrador.");
    });

    public static Task<OptimizationResult> CleanPrefetchAsync() => Task.Run(() =>
    {
        string prefetch = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");

        long freed = DeleteDirectoryContents(prefetch);
        double mb = freed / 1024.0 / 1024.0;

        return new OptimizationResult(true, freed > 0
            ? $"Se liberaron {mb:N1} MB de Prefetch. Windows lo regenerará según uses las apps."
            : "No se pudo limpiar Prefetch (requiere administrador o ya estaba vacío).");
    });

    public static Task<OptimizationResult> CloseTopCpuAppsAsync() => Task.Run(() =>
    {
        var apps = GetTopCpuApps(5);
        int self = Process.GetCurrentProcess().Id;
        int closed = 0;
        var names = new List<string>();

        foreach (var app in apps)
        {
            if (app.Pid == self || app.Pid <= 4) continue;

            try
            {
                using var process = Process.GetProcessById(app.Pid);
                process.Kill(true);
                closed++;
                names.Add(app.Name);
            }
            catch
            {
                // El proceso ya cerró o no se puede terminar.
            }
        }

        return new OptimizationResult(closed > 0,
            closed > 0
                ? $"Se cerraron {closed} aplicación(es): {string.Join(", ", names)}."
                : "No se pudo cerrar ninguna aplicación con consumo alto.");
    });

    private static readonly HashSet<string> ProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services",
        "lsass", "lsaiso", "svchost", "dwm", "fontdrvhost", "explorer", "MemCompression",
        "audiodg", "conhost", "WUDFHost"
    };

    public static IReadOnlyList<TopCpuApp> GetTopCpuApps(int count = 5)
    {
        var firstSample = new Dictionary<int, TimeSpan>();
        var names = new Dictionary<int, string>();
        int self = Process.GetCurrentProcess().Id;

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == self || process.Id <= 4 || ProtectedProcesses.Contains(process.ProcessName))
                {
                    continue;
                }

                firstSample[process.Id] = process.TotalProcessorTime;
                names[process.Id] = process.ProcessName;
            }
            catch
            {
                // Proceso protegido o ya cerrado.
            }
            finally
            {
                process.Dispose();
            }
        }

        System.Threading.Thread.Sleep(1000);
        int cores = Math.Max(1, Environment.ProcessorCount);
        var apps = new List<TopCpuApp>();

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (firstSample.TryGetValue(process.Id, out var start))
                {
                    double delta = (process.TotalProcessorTime - start).TotalMilliseconds;
                    double percent = Math.Clamp(delta / (1000.0 * cores) * 100.0, 0, 100);

                    apps.Add(new TopCpuApp(
                        names.TryGetValue(process.Id, out var name) ? name : process.ProcessName,
                        process.Id,
                        percent));
                }
            }
            catch
            {
                // Proceso cerrado durante la medición.
            }
            finally
            {
                process.Dispose();
            }
        }

        return apps.OrderByDescending(a => a.CpuPercent).Take(count).ToList();
    }

    // -----------------------------------------------------------------
    //  No seguras (bajo responsabilidad del usuario)
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> DisableSysMainAsync() => Task.Run(() =>
    {
        var config = RunCommand("sc", "config SysMain start= disabled", 20000);
        RunCommand("sc", "stop SysMain", 20000);

        return config.Error
            ? new OptimizationResult(false, "No se pudo desactivar SysMain. Requiere administrador.")
            : new OptimizationResult(true, "SysMain (Superfetch) desactivado. En discos HDD puede notarse más lento.");
    });

    public static Task<OptimizationResult> DisableWindowsSearchAsync() => Task.Run(() =>
    {
        var config = RunCommand("sc", "config WSearch start= disabled", 20000);
        RunCommand("sc", "stop WSearch", 20000);

        return config.Error
            ? new OptimizationResult(false, "No se pudo desactivar la indexación de Windows.")
            : new OptimizationResult(true, "Indexación de Windows desactivada. La búsqueda del menú Inicio será más lenta.");
    });

    public static Task<OptimizationResult> DisableGameDvrAsync() => Task.Run(() =>
    {
        try
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"System\GameConfigStore"))
            {
                key?.SetValue("GameDVR_Enabled", 0, Microsoft.Win32.RegistryValueKind.DWord);
            }

            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                       @"Software\Microsoft\Windows\CurrentVersion\GameDVR"))
            {
                key?.SetValue("AppCaptureEnabled", 0, Microsoft.Win32.RegistryValueKind.DWord);
            }

            using (var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(
                       @"SOFTWARE\Policies\Microsoft\Windows\GameDVR"))
            {
                key?.SetValue("AllowGameDVR", 0, Microsoft.Win32.RegistryValueKind.DWord);
            }

            return new OptimizationResult(true, "Game DVR desactivado. Ya no se grabará en segundo plano.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false, "No se pudo desactivar Game DVR: " + ex.Message);
        }
    });

    public static Task<OptimizationResult> DisablePowerThrottlingAsync() => Task.Run(() =>
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(
                @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling");

            key?.SetValue("PowerThrottlingOff", 1, Microsoft.Win32.RegistryValueKind.DWord);
            return new OptimizationResult(true, "Power Throttling desactivado. Reinicia para aplicarlo por completo.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false, "No se pudo desactivar Power Throttling: " + ex.Message);
        }
    });

    public static Task<OptimizationResult> DisableMemoryCompressionAsync() => Task.Run(() =>
    {
        var result = RunCommand("powershell",
            "-NoProfile -NonInteractive -Command \"Disable-MMAgent -MemoryCompression -ErrorAction Stop\"", 60000);

        return result.Error
            ? new OptimizationResult(false, "No se pudo desactivar la compresión de memoria: " + result.Message)
            : new OptimizationResult(true, "Compresión de memoria desactivada. Reinicia para aplicarlo.");
    });

    public static Task<OptimizationResult> DisableHibernationAsync() => Task.Run(() =>
    {
        var result = RunCommand("powercfg", "/h off", 20000);

        return result.Error
            ? new OptimizationResult(false, "No se pudo desactivar la hibernación. Requiere administrador.")
            : new OptimizationResult(true, "Hibernación y arranque rápido desactivados. Se liberó el archivo hiberfil.sys.");
    });

    public static Task<OptimizationResult> DisableNagleAsync() => Task.Run(() =>
    {
        try
        {
            using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces", writable: true);

            if (root is null)
            {
                return new OptimizationResult(false, "No se pudo abrir la configuración de red.");
            }

            int changed = 0;

            foreach (var name in root.GetSubKeyNames())
            {
                using var iface = root.OpenSubKey(name, writable: true);
                if (iface is null) continue;

                iface.SetValue("TcpAckFrequency", 1, Microsoft.Win32.RegistryValueKind.DWord);
                iface.SetValue("TCPNoDelay", 1, Microsoft.Win32.RegistryValueKind.DWord);
                changed++;
            }

            return new OptimizationResult(changed > 0,
                changed > 0
                    ? $"Algoritmo de Nagle desactivado en {changed} interfaz(es). Reinicia para aplicarlo."
                    : "No se encontraron interfaces de red para ajustar.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false, "No se pudo desactivar Nagle: " + ex.Message);
        }
    });

    public static Task<OptimizationResult> ReduceWindowsExtrasAsync() => Task.Run(() =>
    {
        try
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                       @"Software\Microsoft\Windows\CurrentVersion\Search"))
            {
                key?.SetValue("SearchboxTaskbarMode", 0, Microsoft.Win32.RegistryValueKind.DWord);
            }

            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                       @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced"))
            {
                key?.SetValue("TaskbarDa", 0, Microsoft.Win32.RegistryValueKind.DWord);
            }

            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                       @"Software\Policies\Microsoft\Windows\WindowsCopilot"))
            {
                key?.SetValue("TurnOffWindowsCopilot", 1, Microsoft.Win32.RegistryValueKind.DWord);
            }

            using (var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(
                       @"SOFTWARE\Policies\Microsoft\Windows\Windows Search"))
            {
                key?.SetValue("AllowCortana", 0, Microsoft.Win32.RegistryValueKind.DWord);
            }

            return new OptimizationResult(true, "Cortana, Widgets, Copilot y el cuadro de búsqueda ocultados. Reinicia el Explorador para verlo.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false, "No se pudieron ocultar los extras de Windows: " + ex.Message);
        }
    });

    public static Task<OptimizationResult> DisableTelemetryTasksAsync() => Task.Run(() =>
    {
        string[] tasks =
        {
            @"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser",
            @"\Microsoft\Windows\Application Experience\ProgramDataUpdater",
            @"\Microsoft\Windows\Application Experience\StartupAppTask",
            @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator",
            @"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip",
            @"\Microsoft\Windows\Feedback\Siuf\DmClient",
            @"\Microsoft\Windows\Feedback\Siuf\DmClientOnScenarioDownload"
        };

        int disabled = 0;

        foreach (var task in tasks)
        {
            var result = RunCommand("schtasks", $"/Change /TN \"{task}\" /DISABLE", 20000);
            if (!result.Error) disabled++;
        }

        return new OptimizationResult(disabled > 0,
            disabled > 0
                ? $"Se desactivaron {disabled} tareas de telemetría."
                : "No se pudo desactivar ninguna tarea de telemetría.");
    });

    // -----------------------------------------------------------------
    //  Restaurar valores recomendados
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> RestoreRecommendedAsync() => Task.Run(() =>
    {
        RunCommand("sc", "config SysMain start= automatic", 20000);
        RunCommand("sc", "start SysMain", 20000);
        RunCommand("sc", "config WSearch start= automatic", 20000);
        RunCommand("sc", "start WSearch", 20000);
        RunCommand("powercfg", "/h on", 20000);
        RunCommand("powershell",
            "-NoProfile -NonInteractive -Command \"Enable-MMAgent -MemoryCompression -ErrorAction SilentlyContinue\"", 60000);

        try
        {
            using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                       @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", writable: true))
            {
                key?.DeleteValue("PowerThrottlingOff", throwOnMissingValue: false);
            }

            using (var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                       @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces", writable: true))
            {
                if (root is not null)
                {
                    foreach (var name in root.GetSubKeyNames())
                    {
                        using var iface = root.OpenSubKey(name, writable: true);
                        iface?.DeleteValue("TcpAckFrequency", throwOnMissingValue: false);
                        iface?.DeleteValue("TCPNoDelay", throwOnMissingValue: false);
                    }
                }
            }

            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"System\GameConfigStore"))
            {
                key?.SetValue("GameDVR_Enabled", 1, Microsoft.Win32.RegistryValueKind.DWord);
            }

            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                       @"Software\Microsoft\Windows\CurrentVersion\GameDVR"))
            {
                key?.SetValue("AppCaptureEnabled", 1, Microsoft.Win32.RegistryValueKind.DWord);
            }

            using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                       @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", writable: true))
            {
                key?.DeleteValue("AllowGameDVR", throwOnMissingValue: false);
            }

            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                       @"Software\Microsoft\Windows\CurrentVersion\Search"))
            {
                key?.SetValue("SearchboxTaskbarMode", 1, Microsoft.Win32.RegistryValueKind.DWord);
            }

            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                       @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced"))
            {
                key?.SetValue("TaskbarDa", 1, Microsoft.Win32.RegistryValueKind.DWord);
            }

            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                       @"Software\Policies\Microsoft\Windows\WindowsCopilot"))
            {
                key?.DeleteValue("TurnOffWindowsCopilot", throwOnMissingValue: false);
            }

            using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                       @"SOFTWARE\Policies\Microsoft\Windows\Windows Search", writable: true))
            {
                key?.DeleteValue("AllowCortana", throwOnMissingValue: false);
            }
        }
        catch
        {
            // Algunos valores pueden no existir.
        }

        return new OptimizationResult(true, "Valores recomendados restaurados. Reinicia para que todo vuelva a la normalidad.");
    });

    // -----------------------------------------------------------------
    //  Punto de restauración del sistema
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> CreateRestorePointAsync() => Task.Run(() =>
    {
        if (!IsAdministrator())
        {
            return new OptimizationResult(false,
                "Necesitas ejecutar TurboPC como administrador para crear un punto de restauración.");
        }

        const string restoreKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
        bool hadFrequency = false;
        object? previous = null;

        try
        {
            using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(restoreKey, writable: true))
            {
                if (key is not null)
                {
                    hadFrequency = key.GetValueNames().Contains("SystemRestorePointCreationFrequency");
                    previous = key.GetValue("SystemRestorePointCreationFrequency");
                    key.SetValue("SystemRestorePointCreationFrequency", 0, Microsoft.Win32.RegistryValueKind.DWord);
                }
            }

            RunCommand("powershell",
                "-NoProfile -NonInteractive -Command \"Enable-ComputerRestore -Drive 'C:\\' -ErrorAction SilentlyContinue\"",
                60000);

            var output = RunCommand("powershell",
                "-NoProfile -NonInteractive -Command \"Checkpoint-Computer -Description 'TurboPC' -RestorePointType 'MODIFY_SETTINGS'\"",
                180000);

            if (output.Error)
            {
                return new OptimizationResult(false,
                    "No se pudo crear el punto de restauración. Activa la Protección del sistema en la unidad C: e inténtalo de nuevo.");
            }

            return new OptimizationResult(true, "Punto de restauración 'TurboPC' creado correctamente.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false, "No se pudo crear el punto de restauración: " + ex.Message);
        }
        finally
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(restoreKey, writable: true);
                if (key is not null)
                {
                    if (hadFrequency && previous is not null)
                    {
                        key.SetValue("SystemRestorePointCreationFrequency", previous);
                    }
                    else
                    {
                        key.DeleteValue("SystemRestorePointCreationFrequency", throwOnMissingValue: false);
                    }
                }
            }
            catch
            {
                // No se pudo restaurar el valor original.
            }
        }
    });

    // -----------------------------------------------------------------
    //  Perfiles de energía
    // -----------------------------------------------------------------
    private const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string PowerSaverGuid = "a1841308-3541-4fab-bc81-f71556f20b4a";

    private static Task<OptimizationResult> SetPowerPlanAsync(string guid, string name) => Task.Run(() =>
    {
        var output = RunCommand("powercfg", $"/setactive {guid}", 20000);
        return output.Error
            ? new OptimizationResult(false, $"No se pudo activar el plan '{name}'.")
            : new OptimizationResult(true, $"Plan de energía '{name}' activado.");
    });

    public static Task<OptimizationResult> SetBalancedAsync() => SetPowerPlanAsync(BalancedGuid, "Equilibrado");

    public static Task<OptimizationResult> SetPowerSaverAsync() => SetPowerPlanAsync(PowerSaverGuid, "Ahorro de energía");

    public static async Task<OptimizationResult> ActivateWorkModeAsync()
    {
        await SetBalancedAsync();
        await FlushDnsAsync();
        return new OptimizationResult(true, "Modo trabajo activado: plan equilibrado y caché DNS limpia.");
    }

    public static async Task<OptimizationResult> ActivateBatteryModeAsync()
    {
        await SetPowerSaverAsync();
        await FreeRamAsync();
        return new OptimizationResult(true, "Modo batería activado: ahorro de energía y memoria RAM liberada.");
    }

    // -----------------------------------------------------------------
    //  Limpieza de cachés de aplicaciones
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> CleanAppCachesAsync() => Task.Run(() =>
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        var roots = new List<string>
        {
            Path.Combine(local, "Google", "Chrome", "User Data", "Default", "Cache"),
            Path.Combine(local, "Google", "Chrome", "User Data", "Default", "Code Cache"),
            Path.Combine(local, "Microsoft", "Edge", "User Data", "Default", "Cache"),
            Path.Combine(local, "Microsoft", "Edge", "User Data", "Default", "Code Cache"),
            Path.Combine(local, "Microsoft", "Teams", "Cache"),
            Path.Combine(local, "Spotify", "Storage"),
            Path.Combine(roaming, "discord", "Cache"),
            Path.Combine(roaming, "discord", "Code Cache"),
            Path.Combine(roaming, "discord", "GPUCache"),
            Path.Combine(roaming, "Microsoft", "Teams", "Cache")
        };

        try
        {
            string profiles = Path.Combine(local, "Mozilla", "Firefox", "Profiles");
            if (Directory.Exists(profiles))
            {
                foreach (var profile in Directory.GetDirectories(profiles))
                {
                    roots.Add(Path.Combine(profile, "cache2"));
                    roots.Add(Path.Combine(profile, "startupCache"));
                }
            }
        }
        catch
        {
            // Perfiles de Firefox no accesibles.
        }

        long freed = 0;
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            freed += DeleteTree(root);
        }

        double mb = freed / 1024.0 / 1024.0;
        return new OptimizationResult(true, freed > 0
            ? $"Se liberaron {mb:N1} MB de caché de aplicaciones (navegadores, Discord, Teams, Spotify)."
            : "No se encontraron cachés que limpiar. Cierra los navegadores o apps abiertas e inténtalo otra vez.");
    });

    private static long DeleteTree(string directory)
    {
        long freed = 0;
        if (!Directory.Exists(directory)) return 0;

        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                try
                {
                    long length = new FileInfo(file).Length;
                    File.Delete(file);
                    freed += length;
                }
                catch
                {
                    // Archivo en uso o sin permisos.
                }
            }
        }
        catch
        {
            // Carpeta no accesible.
        }

        try
        {
            foreach (var dir in Directory.GetDirectories(directory, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
            {
                try { Directory.Delete(dir, recursive: false); } catch { }
            }
        }
        catch
        {
            // Subcarpetas no accesibles.
        }

        return freed;
    }

    // -----------------------------------------------------------------
    //  Registros de eventos
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> CleanEventLogsAsync() => Task.Run(() =>
    {
        if (!IsAdministrator())
        {
            return new OptimizationResult(false,
                "Necesitas ejecutar TurboPC como administrador para vaciar los registros de eventos.");
        }

        int cleared = 0;
        foreach (var log in new[] { "Application", "System" })
        {
            var output = RunCommand("wevtutil", $"cl {log}", 30000);
            if (!output.Error) cleared++;
        }

        return new OptimizationResult(cleared > 0,
            cleared > 0
                ? $"Se vaciaron {cleared} registro(s) de eventos (Aplicación y Sistema)."
                : "No se pudieron vaciar los registros de eventos.");
    });

    // -----------------------------------------------------------------
    //  IPv6 y servicios extra
    // -----------------------------------------------------------------
    public static Task<OptimizationResult> DisableIpv6Async() => Task.Run(() =>
    {
        if (!IsAdministrator())
        {
            return new OptimizationResult(false, "Necesitas ejecutar TurboPC como administrador para desactivar IPv6.");
        }

        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(
                @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters");
            key?.SetValue("DisabledComponents", 0xFF, Microsoft.Win32.RegistryValueKind.DWord);
            return new OptimizationResult(true, "IPv6 desactivado. Reinicia el equipo para aplicarlo.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false, "No se pudo desactivar IPv6: " + ex.Message);
        }
    });

    public static Task<OptimizationResult> EnableIpv6Async() => Task.Run(() =>
    {
        if (!IsAdministrator())
        {
            return new OptimizationResult(false, "Necesitas ejecutar TurboPC como administrador para restaurar IPv6.");
        }

        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters", writable: true);
            key?.DeleteValue("DisabledComponents", throwOnMissingValue: false);
            return new OptimizationResult(true, "IPv6 restaurado. Reinicia el equipo para aplicarlo.");
        }
        catch (Exception ex)
        {
            return new OptimizationResult(false, "No se pudo restaurar IPv6: " + ex.Message);
        }
    });

    public static Task<OptimizationResult> DisableExtraServicesAsync() => Task.Run(() =>
    {
        if (!IsAdministrator())
        {
            return new OptimizationResult(false,
                "Necesitas ejecutar TurboPC como administrador para desactivar servicios.");
        }

        var services = new[] { "RetailDemo", "WMPNetworkSvc", "RemoteRegistry", "PcaSvc", "WerSvc" };
        int disabled = 0;

        foreach (var service in services)
        {
            var config = RunCommand("sc", $"config {service} start= disabled", 15000);
            if (!config.Error) disabled++;
            RunCommand("sc", $"stop {service}", 15000);
        }

        return new OptimizationResult(disabled > 0,
            disabled > 0
                ? $"Se desactivaron {disabled} servicios adicionales. Reinicia para completar el cambio."
                : "No se pudo desactivar ningún servicio adicional.");
    });

    // -----------------------------------------------------------------
    //  Utilidades de ejecución
    // -----------------------------------------------------------------
    private static bool IsAdministrator()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static (bool Error, string Message) RunCommand(string file, string arguments, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = file,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process is null) return (true, "No se pudo iniciar el proceso.");

            // Leer la salida de forma asíncrona para evitar bloqueos con comandos largos.
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            bool exited = process.WaitForExit(timeoutMs);
            if (!exited)
            {
                try { process.Kill(true); } catch { }
                process.WaitForExit(5000);
                return (true, "El proceso tardó demasiado y se canceló.");
            }

            string body = stdoutTask.GetAwaiter().GetResult().Trim();
            if (string.IsNullOrWhiteSpace(body))
            {
                body = stderrTask.GetAwaiter().GetResult().Trim();
            }

            return (process.ExitCode != 0, string.IsNullOrWhiteSpace(body) ? "Hecho." : body);
        }
        catch (Exception ex)
        {
            return (true, ex.Message);
        }
    }
}
