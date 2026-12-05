using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace TurboPC_App;

public enum StartupKind { Registry, Folder }

public sealed class StartupEntry
{
    public string Name { get; set; } = string.Empty;
    public string Command { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public StartupKind Kind { get; set; }
    public string Hive { get; set; } = string.Empty;
    public string SubKey { get; set; } = string.Empty;
    public string ValueName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
}

public sealed class StartupItemView
{
    public string Name { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Command { get; set; } = string.Empty;
    public string StatusText { get; set; } = string.Empty;
    public string ActionText { get; set; } = string.Empty;
    public string ImpactText { get; set; } = string.Empty;
    public string ImpactColor { get; set; } = "#94A3B8";
    public StartupEntry Entry { get; set; } = new();
}

internal static class StartupManager
{
    private const string DisabledStore = @"Software\TurboPC\DisabledStartup";

    public static List<StartupEntry> Enumerate()
    {
        var list = new List<StartupEntry>();

        AddRegistryEntries(list, "HKCU", @"Software\Microsoft\Windows\CurrentVersion\Run", "Usuario · registro");
        AddRegistryEntries(list, "HKLM", @"Software\Microsoft\Windows\CurrentVersion\Run", "Todos · registro");
        AddRegistryEntries(list, "HKLM", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Todos 32-bit · registro");

        AddDisabledRegistryEntries(list);

        AddStartupFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Usuario · carpeta");
        AddStartupFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "Todos · carpeta");

        return list.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void AddRegistryEntries(List<StartupEntry> list, string hive, string subKey, string source)
    {
        try
        {
            using var baseKey = hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
            using var key = baseKey.OpenSubKey(subKey);
            if (key is null) return;

            foreach (var valueName in key.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(valueName)) continue;

                list.Add(new StartupEntry
                {
                    Name = valueName,
                    Command = key.GetValue(valueName)?.ToString() ?? string.Empty,
                    Source = source,
                    Enabled = true,
                    Kind = StartupKind.Registry,
                    Hive = hive,
                    SubKey = subKey,
                    ValueName = valueName
                });
            }
        }
        catch
        {
            // Sin acceso a esa rama del registro.
        }
    }

    private static void AddDisabledRegistryEntries(List<StartupEntry> list)
    {
        try
        {
            using var store = Registry.CurrentUser.OpenSubKey(DisabledStore);
            if (store is null) return;

            foreach (var encoded in store.GetValueNames())
            {
                var parts = encoded.Split(new[] { '|' }, 3);
                if (parts.Length != 3) continue;

                list.Add(new StartupEntry
                {
                    Name = parts[2],
                    Command = store.GetValue(encoded)?.ToString() ?? string.Empty,
                    Source = parts[0] == "HKCU" ? "Usuario · registro" : "Todos · registro",
                    Enabled = false,
                    Kind = StartupKind.Registry,
                    Hive = parts[0],
                    SubKey = parts[1],
                    ValueName = parts[2]
                });
            }
        }
        catch
        {
            // Sin acceso a la tienda de deshabilitados.
        }
    }

    private static void AddStartupFolder(List<StartupEntry> list, string folder, string source)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;

        try
        {
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

                bool disabled = fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);

                list.Add(new StartupEntry
                {
                    Name = disabled ? Path.GetFileNameWithoutExtension(fileName) : fileName,
                    Command = file,
                    Source = source,
                    Enabled = !disabled,
                    Kind = StartupKind.Folder,
                    FilePath = file
                });
            }
        }
        catch
        {
            // Sin acceso a la carpeta de inicio.
        }
    }

    public static (bool Success, string Message) Toggle(StartupEntry entry)
    {
        try
        {
            return entry.Kind == StartupKind.Registry
                ? ToggleRegistry(entry)
                : ToggleFolder(entry);
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "Se necesitan permisos de administrador para cambiar este elemento.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static (bool Success, string Message) AddUserStartup(string name, string command)
    {
        try
        {
            string cleanName = string.IsNullOrWhiteSpace(name) ? "Programa" : name.Trim();
            using var key = Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true)
                ?? throw new UnauthorizedAccessException();

            key.SetValue(cleanName, command);
            return (true, "añadido al inicio de Windows.");
        }
        catch (Exception ex)
        {
            return (false, "No se pudo añadir: " + ex.Message);
        }
    }

    private static (bool, string) ToggleRegistry(StartupEntry entry)
    {
        if (entry.Enabled)
        {
            using var baseKey = entry.Hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
            using var key = baseKey.OpenSubKey(entry.SubKey, writable: true)
                            ?? throw new UnauthorizedAccessException();
            key.DeleteValue(entry.ValueName, throwOnMissingValue: false);

            using var store = Registry.CurrentUser.CreateSubKey(DisabledStore);
            string encoded = $"{entry.Hive}|{entry.SubKey}|{entry.ValueName}";
            store.SetValue(encoded, entry.Command);

            return (true, "programa deshabilitado al iniciar.");
        }
        else
        {
            using var store = Registry.CurrentUser.OpenSubKey(DisabledStore, writable: true);
            string encoded = $"{entry.Hive}|{entry.SubKey}|{entry.ValueName}";
            string? command = store?.GetValue(encoded)?.ToString() ?? entry.Command;

            using var baseKey = entry.Hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
            using var key = baseKey.OpenSubKey(entry.SubKey, writable: true)
                            ?? throw new UnauthorizedAccessException();
            key.SetValue(entry.ValueName, command);

            store?.DeleteValue(encoded, throwOnMissingValue: false);
            return (true, "programa habilitado al iniciar.");
        }
    }

    private static (bool, string) ToggleFolder(StartupEntry entry)
    {
        if (entry.Enabled)
        {
            string target = entry.FilePath + ".disabled";
            File.Move(entry.FilePath, target, overwrite: true);
            return (true, "programa deshabilitado al iniciar.");
        }
        else
        {
            string target = entry.FilePath.Substring(0, entry.FilePath.Length - ".disabled".Length);
            File.Move(entry.FilePath, target, overwrite: true);
            return (true, "programa habilitado al iniciar.");
        }
    }
}
