using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TurboPC_App;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly CpuUsageReader _cpuReader = new();
    private readonly TemperatureReader _temperatureReader = new();
    private readonly List<string> _log = new();
    private readonly Queue<double> _cpuHistory = new();
    private readonly Queue<double> _ramHistory = new();
    private readonly Queue<double> _gpuHistory = new();
    private readonly Queue<double> _tempHistory = new();

    private const int MaxHistoryPoints = 60;
    private double _lastCpu;
    private bool _isPaused;

    private CpuInfo? _cpu;
    private IReadOnlyList<GpuInfo> _gpus = Array.Empty<GpuInfo>();
    private RamInfo? _ram;
    private IReadOnlyList<DiskInfo> _disks = Array.Empty<DiskInfo>();
    private SystemDetails? _systemDetails;
    private TemperatureReading? _temperatureReading;
    private GpuMetrics? _gpuMetrics;
    private List<GpuCardItem> _gpuCards = new();
    private List<StartupItemView> _startupItems = new();

    private bool _isRefreshing;
    private bool _readingTemperature;
    private int _ticks;
    private double _liveRamUsagePercent = -1;

    private MonitorServer? _monitorServer;
    private UsbBridge? _usbBridge;
    private bool _mobileEnabled = true;
    private readonly List<string> _wifiUrls = new();
    private List<PcProc> _lastProcesses = new();

    public MainWindow()
    {
        InitializeComponent();
        BuildExtraOptimizations();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => OnTick();

        ApplyAdaptiveSize();
        SetupElevation();
        Loaded += MainWindow_Loaded;
        Closed += (_, _) =>
        {
            _timer.Stop();
            _temperatureReader.Dispose();
            _monitorServer?.Stop();
            _usbBridge?.Dispose();
        };
    }

    private void ApplyAdaptiveSize()
    {
        var area = SystemParameters.WorkArea;

        // Si la pantalla es pequeña, ajusta la ventana para que la barra de título
        // (minimizar, maximizar y cerrar) siempre quede visible.
        if (area.Width < 1000 || area.Height < 740)
        {
            WindowState = WindowState.Maximized;
            return;
        }

        Width = Math.Min(Width, area.Width - 60);
        Height = Math.Min(Height, area.Height - 60);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _cpuReader.Read();
        _timer.Start();
        await RefreshAllAsync();
        LoadStartupItems();

        _monitorServer = new MonitorServer(8138);
        _monitorServer.Start();
        PublishSnapshot();

        _usbBridge = new UsbBridge(8138);
        _usbBridge.Start();
    }

    // ---------------------------------------------------------------
    //  Navegación
    // ---------------------------------------------------------------
    private void BtnMenu_Click(object sender, RoutedEventArgs e) => MenuOverlay.Visibility = Visibility.Visible;

    private void Overlay_MouseDown(object sender, MouseButtonEventArgs e) => MenuOverlay.Visibility = Visibility.Collapsed;

    private void MenuHome_Click(object sender, RoutedEventArgs e)
    {
        ShowView(HomeView);
        MenuOverlay.Visibility = Visibility.Collapsed;
    }

    private void MenuFeatures_Click(object sender, RoutedEventArgs e)
    {
        ShowView(FeaturesView);
        MenuOverlay.Visibility = Visibility.Collapsed;
    }

    private void MenuPerformance_Click(object sender, RoutedEventArgs e)
    {
        ShowView(PerformanceView);
        MenuOverlay.Visibility = Visibility.Collapsed;
        RedrawGraphs();
    }

    private void MenuStartup_Click(object sender, RoutedEventArgs e)
    {
        ShowView(StartupView);
        MenuOverlay.Visibility = Visibility.Collapsed;
        LoadStartupItems();
    }

    private void MenuOptimize_Click(object sender, RoutedEventArgs e)
    {
        ShowView(OptimizeView);
        MenuOverlay.Visibility = Visibility.Collapsed;
    }

    private void MenuMobile_Click(object sender, RoutedEventArgs e)
    {
        ShowView(MobileView);
        MenuOverlay.Visibility = Visibility.Collapsed;
        RefreshWifiInfo();
        RefreshMobileStatus();
    }

    private void ShowView(UIElement view)
    {
        HomeView.Visibility = Visibility.Collapsed;
        FeaturesView.Visibility = Visibility.Collapsed;
        PerformanceView.Visibility = Visibility.Collapsed;
        StartupView.Visibility = Visibility.Collapsed;
        OptimizeView.Visibility = Visibility.Collapsed;
        MobileView.Visibility = Visibility.Collapsed;
        view.Visibility = Visibility.Visible;
    }

    // ---------------------------------------------------------------
    //  Conexión con el móvil
    // ---------------------------------------------------------------
    private void BtnMobileToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_mobileEnabled) DisableMobile(); else EnableMobile();
    }

    private void BtnMobileDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (!IsPhoneConnected(out _, out _)) return;
        DisableMobile();
    }

    private void BtnMobileWifiInfo_Click(object sender, RoutedEventArgs e)
    {
        RefreshWifiInfo();
        string urls = _wifiUrls.Count == 0
            ? "No se detectó ninguna red local."
            : string.Join(Environment.NewLine, _wifiUrls);

        MessageBox.Show(this,
            "Para conectar TurboMobile por WiFi:\n\n" +
            "1) Abre TurboMobile y ve a la pestaña PC.\n" +
            "2) Elige el modo WiFi.\n" +
            "3) Escribe la IP y el puerto 8138, y pulsa Conectar.\n\n" +
            "Direcciones de este PC:\n" + urls + "\n\n" +
            "El celular y la PC deben estar en la misma red WiFi.",
            "TurboPC · Conectar por WiFi");
    }

    private void BtnCopyWifi_Click(object sender, RoutedEventArgs e)
    {
        RefreshWifiInfo();
        if (_wifiUrls.Count == 0)
        {
            MessageBox.Show(this, "No se detectó ninguna red local.", "TurboPC");
            return;
        }

        string text = string.Join(Environment.NewLine, _wifiUrls);
        try
        {
            Clipboard.SetText(text);
            MessageBox.Show(this, "Datos copiados al portapapeles:\n\n" + text, "TurboPC");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "No se pudo copiar: " + ex.Message, "TurboPC");
        }
    }

    private void EnableMobile()
    {
        _mobileEnabled = true;
        _monitorServer?.Start();
        _usbBridge?.SetEnabled(true);
        RefreshMobileStatus();
    }

    private void DisableMobile()
    {
        _mobileEnabled = false;
        _usbBridge?.SetEnabled(false);
        _monitorServer?.Stop();
        RefreshMobileStatus();
    }

    private bool IsPhoneConnected(out bool usb, out bool wifi)
    {
        usb = false;
        wifi = false;

        if (!_mobileEnabled) return false;

        DateTime last = _monitorServer?.LastRequestUtc ?? DateTime.MinValue;
        bool recent = last != DateTime.MinValue && (DateTime.UtcNow - last).TotalSeconds < 6;
        string? remote = _monitorServer?.LastRemote;
        bool loopback = remote is not null &&
            (remote.StartsWith("127.", StringComparison.Ordinal) ||
             remote.StartsWith("::1", StringComparison.Ordinal) ||
             remote.Contains("[::1]", StringComparison.Ordinal));

        usb = (_usbBridge?.DeviceCount ?? 0) > 0 || (recent && loopback);
        wifi = recent && !loopback;
        return usb || wifi;
    }

    private void RefreshMobileStatus()
    {
        if (TxtMobileState is null) return;

        bool usb, wifi;
        bool connected = IsPhoneConnected(out usb, out wifi);

        DateTime last = _monitorServer?.LastRequestUtc ?? DateTime.MinValue;
        double ago = last == DateTime.MinValue ? -1 : (DateTime.UtcNow - last).TotalSeconds;
        string? remote = _monitorServer?.LastRemote;
        int devices = _usbBridge?.DeviceCount ?? 0;
        bool recent = ago >= 0 && ago < 6;

        if (!_mobileEnabled)
        {
            TxtMobileState.Text = "Conexión móvil desactivada";
            TxtMobileState.Foreground = (Brush)FindResource("MutedBrush");
            TxtMobilePhone.Text = "El celular no puede conectarse, ni por cable ni por WiFi.";
            TxtMobileDetail.Text = "Pulsa «Activar conexión móvil» para volver a habilitarla.";
        }
        else
        {
            TxtMobileState.Text = connected ? "Celular conectado" : "Esperando al celular";
            TxtMobileState.Foreground = (Brush)FindResource(connected ? "GreenBrush" : "TextBrush");

            if (usb && recent && remote is not null && (remote.StartsWith("127.", StringComparison.Ordinal) || remote.Contains("[::1]", StringComparison.Ordinal)))
                TxtMobilePhone.Text = "Por USB (cable) · app conectada.";
            else if (usb)
                TxtMobilePhone.Text = $"Por USB (cable) · {devices} dispositivo(s) detectado(s). Abre TurboMobile y pulsa Conectar.";
            else if (wifi)
                TxtMobilePhone.Text = "Por WiFi · " + remote;
            else
                TxtMobilePhone.Text = "Sin celular conectado todavía.";

            string serverState = _monitorServer?.IsRunning == true
                ? "Servidor 8138 activo"
                : "Servidor detenido" + (_monitorServer?.LastError is string e ? " (" + e + ")" : "");

            string lastState = ago < 0 ? "sin accesos" : ago < 1.5 ? "ahora" : $"hace {ago:0} s";
            TxtMobileDetail.Text = $"{serverState} · {devices} por USB · último acceso: {lastState}" +
                (remote is not null ? $" ({remote})" : "");
        }

        TxtUsbInfo.Text = _usbBridge?.AdbPath is string adb
            ? $"adb: {adb}\nDispositivos USB detectados: {devices}"
            : "adb no encontrado. El modo USB no estará disponible (el WiFi sí).";

        BtnMobileToggle.Content = _mobileEnabled
            ? "Desactivar conexión móvil"
            : "Activar conexión móvil";

        BtnMobileDisconnect.IsEnabled = connected;
        BtnMobileDisconnect.Content = connected ? "Desconectar celular" : "Celular no conectado";
    }

    private void RefreshWifiInfo()
    {
        _wifiUrls.Clear();

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;

                    string ip = ua.Address.ToString();
                    if (ip.StartsWith("169.254.", StringComparison.Ordinal)) continue;

                    string url = "http://" + ip + ":8138";
                    if (!_wifiUrls.Contains(url)) _wifiUrls.Add(url);
                }
            }
        }
        catch
        {
        }

        TxtWifiInfo.Text = _wifiUrls.Count == 0
            ? "No se detectó ninguna red local."
            : string.Join("   ", _wifiUrls.Select(u => u.Replace("http://", "")));
    }

    // ---------------------------------------------------------------
    //  Análisis / datos estáticos
    // ---------------------------------------------------------------
    private async void BtnAnalyze_Click(object sender, RoutedEventArgs e)
    {
        if (_isRefreshing) return;
        await RefreshAllAsync();
    }

    private async Task RefreshAllAsync()
    {
        _isRefreshing = true;
        BtnAnalyze.IsEnabled = false;
        TxtStatus.Text = "Analizando...";

        try
        {
            CpuInfo cpu = new("CPU desconocida", 0, 0, 0, 0);
            IReadOnlyList<GpuInfo> gpus = Array.Empty<GpuInfo>();
            RamInfo ram = new(0, 0, 0, 0, Array.Empty<RamModule>());
            IReadOnlyList<DiskInfo> disks = Array.Empty<DiskInfo>();
            SystemDetails details = new("—", "—", "—", "—", 0, Array.Empty<NetworkInfo>());

            await Task.Run(() =>
            {
                cpu = SystemInfoProvider.ReadCpu();
                gpus = SystemInfoProvider.ReadGpus();
                ram = SystemInfoProvider.ReadRam();
                disks = SystemInfoProvider.ReadDisks();
                details = SystemInfoProvider.ReadSystemDetails();
            });

            _cpu = cpu;
            _gpus = gpus;
            _ram = ram;
            _disks = disks;
            _systemDetails = details;

            await RefreshTemperatureAsync();

            ApplyStaticInfo();
            RefreshProcesses();
            UpdateLiveUsage();
        }
        catch (Exception ex)
        {
            TxtStatus.Text = "Error";
            TxtStatus.Foreground = (Brush)FindResource("RedBrush");
            TxtLastUpdate.Text = "No se pudo leer el sistema: " + ex.Message;
        }
        finally
        {
            BtnAnalyze.IsEnabled = true;
            _isRefreshing = false;
        }
    }

    private void ApplyStaticInfo()
    {
        if (_cpu is { } cpu)
        {
            TxtCpuModel.Text = cpu.Name;
            TxtCpuDetails.Text = cpu.Cores > 0
                ? $"{cpu.Cores} núcleos · {cpu.Threads} hilos"
                : "Información de núcleos no disponible";

            TxtFeatCpuName.Text = cpu.Name;
            TxtFeatCpuDetails.Text = cpu.Cores > 0
                ? $"{cpu.Cores} núcleos físicos · {cpu.Threads} hilos lógicos"
                : "Información de núcleos no disponible";
            TxtFeatCpuClock.Text = cpu.MaxClockMhz > 0
                ? $"Frecuencia máxima: {cpu.MaxClockMhz} MHz"
                : "Frecuencia no disponible";
        }

        ApplyTemperature();

        if (_ram is { } ram)
        {
            TxtRamValue.Text = $"{ram.FreeGb:N1} GB libres";
            TxtRamSub.Text = ram.TotalGb > 0 ? $"de {ram.TotalGb:N1} GB en total" : "Memoria total no disponible";

            TxtFeatRamSummary.Text = ram.TotalGb > 0 ? $"{ram.TotalGb:N1} GB instalados" : "Memoria no disponible";
            TxtFeatRamDetails.Text = $"{ram.UsedGb:N1} GB en uso · {ram.FreeGb:N1} GB libres";

            var modules = ram.Modules
                .Select((m, i) => new RamModuleItem
                {
                    Slot = $"Módulo {i + 1}",
                    Capacity = FormatBytes((long)m.CapacityBytes),
                    Speed = m.SpeedMhz > 0 ? $"{m.SpeedMhz} MHz" : "—"
                })
                .ToList();

            RamModulesList.ItemsSource = modules;
        }

        _gpuCards = _gpus
            .Select(g => new GpuCardItem
            {
                Name = g.Name,
                Processor = g.VideoProcessor,
                Driver = $"Controlador {g.DriverVersion}",
                Vram = g.VramBytes > 0 ? FormatBytes((long)g.VramBytes) : "No detectada"
            })
            .ToList();

        GpuList.ItemsSource = _gpuCards;
        UpdateGpuMetrics();

        DiskList.ItemsSource = _disks
            .Select(d => new DiskCardItem
            {
                Title = $"{d.Root}  {d.Label}",
                UsedPercent = d.UsedPercent,
                UsedText = $"{d.UsedPercent:N0}% usado",
                FreeText = $"{d.FreeGb:N1} GB libres de {d.TotalGb:N1} GB",
                Meta = $"{d.Format} · {d.DriveType}"
            })
            .ToList();

        var mainDisk = _disks.FirstOrDefault(d => d.Root.StartsWith("C", StringComparison.OrdinalIgnoreCase))
                       ?? _disks.FirstOrDefault();

        if (mainDisk is not null)
        {
            TxtStorage.Text = $"{mainDisk.FreeGb:N1} GB libres";
            TxtStorageSub.Text = $"de {mainDisk.TotalGb:N1} GB · unidad {mainDisk.Root}";
        }
        else
        {
            TxtStorage.Text = "No disponible";
            TxtStorageSub.Text = "Unidad no detectada";
        }

        PopulateSystemDetails();
        UpdateStatus();
        UpdateHealth();
        TxtLastUpdate.Text = "Actualizado " + DateTime.Now.ToString("HH:mm:ss");
    }

    private void PopulateSystemDetails()
    {
        var items = new List<SystemDetailItem>();
        var details = _systemDetails;

        if (details is not null)
        {
            items.Add(new SystemDetailItem("Placa base", details.Motherboard));
            items.Add(new SystemDetailItem("BIOS", details.Bios));
            items.Add(new SystemDetailItem("Windows", details.Windows));
            items.Add(new SystemDetailItem("Encendido", details.Uptime));

            string resolution = $"{SystemParameters.PrimaryScreenWidth:N0} × {SystemParameters.PrimaryScreenHeight:N0}";
            if (details.RefreshRate > 0) resolution += $" · {details.RefreshRate} Hz";
            items.Add(new SystemDetailItem("Pantalla", resolution));

            if (details.Networks.Count == 0)
            {
                items.Add(new SystemDetailItem("Red", "Sin adaptadores activos"));
            }
            else
            {
                int i = 1;
                foreach (var net in details.Networks)
                {
                    items.Add(new SystemDetailItem(
                        details.Networks.Count == 1 ? "Red" : $"Red {i++}",
                        $"{net.Name} · IP {net.Ip} · MAC {net.Mac}"));
                }
            }
        }

        SystemDetailsList.ItemsSource = items;
    }

    private void BtnExportReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = $"TurboPC-informe-{DateTime.Now:yyyyMMdd-HHmm}.txt",
                Filter = "Texto (*.txt)|*.txt|Todos los archivos (*.*)|*.*"
            };

            if (dialog.ShowDialog(this) != true) return;

            var text = new System.Text.StringBuilder();
            text.AppendLine("TurboPC · Informe del sistema");
            text.AppendLine("Generado: " + DateTime.Now.ToString("g"));
            text.AppendLine(new string('-', 48));

            if (_cpu is { } cpu)
            {
                text.AppendLine($"Procesador: {cpu.Name}");
                text.AppendLine($"Núcleos: {cpu.Cores} · Hilos: {cpu.Threads} · Máx: {cpu.MaxClockMhz} MHz");
            }

            if (_ram is { } ram)
            {
                text.AppendLine($"RAM: {ram.TotalGb:N1} GB · {ram.UsedGb:N1} GB en uso · {ram.FreeGb:N1} GB libres");
                foreach (var module in ram.Modules)
                {
                    text.AppendLine($"  Módulo: {module.Manufacturer} · {FormatBytes((long)module.CapacityBytes)} · {module.SpeedMhz} MHz");
                }
            }

            foreach (var gpu in _gpus)
            {
                text.AppendLine($"GPU: {gpu.Name} · {gpu.VideoProcessor} · VRAM {FormatBytes((long)gpu.VramBytes)} · driver {gpu.DriverVersion}");
            }

            foreach (var disk in _disks)
            {
                text.AppendLine($"Disco {disk.Root} {disk.Label}: {disk.FreeGb:N1} GB libres de {disk.TotalGb:N1} GB ({disk.UsedPercent:N0}% usado)");
            }

            if (_systemDetails is { } d)
            {
                text.AppendLine($"Placa base: {d.Motherboard}");
                text.AppendLine($"BIOS: {d.Bios}");
                text.AppendLine($"Sistema: {d.Windows}");
                text.AppendLine($"Encendido: {d.Uptime}");
                text.AppendLine($"Pantalla: {SystemParameters.PrimaryScreenWidth:N0} × {SystemParameters.PrimaryScreenHeight:N0} · {d.RefreshRate} Hz");
                foreach (var net in d.Networks)
                {
                    text.AppendLine($"Red: {net.Name} · IP {net.Ip} · MAC {net.Mac}");
                }
            }

            if (_temperatureReading is { Celsius: { } temp })
            {
                text.AppendLine($"Temperatura CPU: {temp:N0} °C ({_temperatureReading.Source})");
            }

            File.WriteAllText(dialog.FileName, text.ToString());
            MessageBox.Show(this, "Informe exportado correctamente.", "TurboPC",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "No se pudo exportar el informe: " + ex.Message, "TurboPC",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdateHealth()
    {
        double ram = _liveRamUsagePercent >= 0 ? _liveRamUsagePercent : _ram?.UsagePercent ?? 0;
        double? temp = _temperatureReading?.Celsius;

        var mainDisk = _disks.FirstOrDefault(d => d.Root.StartsWith("C", StringComparison.OrdinalIgnoreCase))
                       ?? _disks.FirstOrDefault();
        double diskUsed = mainDisk?.UsedPercent ?? 0;

        double ramScore = Math.Clamp(100 - Math.Max(0, ram - 50) * 1.6, 0, 100);
        double tempScore = temp is { } t ? Math.Clamp(100 - Math.Max(0, t - 60) * 2.2, 0, 100) : 75;
        double diskScore = mainDisk is null ? 75 : Math.Clamp(100 - Math.Max(0, diskUsed - 70) * 3, 0, 100);
        double score = ramScore * 0.35 + tempScore * 0.35 + diskScore * 0.30;

        TxtHealthScore.Text = $"{score:N0}";
        BarHealth.Value = score;

        var (status, brushKey) = score switch
        {
            >= 85 => ("Excelente", "GreenBrush"),
            >= 70 => ("Buena", "GreenBrush"),
            >= 50 => ("Aceptable", "YellowBrush"),
            _ => ("Necesita atención", "RedBrush")
        };

        TxtHealthStatus.Text = status;
        TxtHealthStatus.Foreground = (Brush)FindResource(brushKey);

        var alerts = new List<string>();
        if (ram > 85) alerts.Add("la memoria RAM está muy saturada.");
        if (temp is { } tempValue && tempValue > 85) alerts.Add("la temperatura de la CPU es alta.");
        if (mainDisk is not null && diskUsed > 90) alerts.Add("queda muy poco espacio libre en el disco principal.");
        if (temp is null) alerts.Add("no se pudo leer la temperatura real (instala el sensor).");

        TxtHealthAlerts.Text = alerts.Count == 0
            ? "Todo en orden. No se detectan problemas de rendimiento."
            : "Atención: " + string.Join(" ", alerts);

        if (_systemDetails is { } details)
        {
            TxtUptime.Text = "Encendido: " + details.Uptime;
        }
    }

    private async void BtnQuickOptimize_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button) return;
        button.IsEnabled = false;
        Log("Ejecutando optimización rápida...");

        try
        {
            await OptimizationService.FreeRamAsync();
            await OptimizationService.CleanTempAsync();
            await OptimizationService.FlushDnsAsync();
            Log("Optimización rápida completada: RAM liberada, temporales y DNS limpios.", true);
            UpdateLiveUsage();
        }
        catch (Exception ex)
        {
            Log("No se pudo completar la optimización rápida: " + ex.Message, false);
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async Task RefreshTemperatureAsync()
    {
        if (_readingTemperature) return;
        _readingTemperature = true;

        try
        {
            _temperatureReading = await Task.Run(() => _temperatureReader.Read());
            ApplyTemperature();
        }
        finally
        {
            _readingTemperature = false;
        }
    }

    private void UpdateGpuMetrics()
    {
        IReadOnlyList<GpuMetrics> gpus = _temperatureReading?.Gpus ?? Array.Empty<GpuMetrics>();

        foreach (var card in _gpuCards)
        {
            if (string.IsNullOrWhiteSpace(card.Name))
            {
                card.Temp = "—";
                continue;
            }

            var match = gpus.FirstOrDefault(g =>
                string.Equals(card.Name, g.Name, StringComparison.OrdinalIgnoreCase)
                || card.Name.Contains(g.Name, StringComparison.OrdinalIgnoreCase)
                || g.Name.Contains(card.Name, StringComparison.OrdinalIgnoreCase));

            card.Temp = match?.Celsius is { } temp ? $"{temp:N0} °C" : "—";
        }

        _gpuMetrics = gpus.FirstOrDefault(g => g.LoadPercent is not null || g.Celsius is not null)
                      ?? gpus.FirstOrDefault();

        ApplyGpuMetricsToPerformance();
    }

    private void ApplyGpuMetricsToPerformance()
    {
        var gpu = _gpuMetrics;

        TxtPerfGpuName.Text = gpu?.Name ?? "GPU no detectada";

        if (gpu?.LoadPercent is { } load)
        {
            TxtPerfGpuLoad.Text = $"{load:N0} %";
            BarPerfGpu.Value = Math.Clamp(load, 0, 100);
        }
        else
        {
            TxtPerfGpuLoad.Text = "—";
            BarPerfGpu.Value = 0;
        }

        TxtPerfGpuTemp.Text = gpu?.Celsius is { } temp ? $"{temp:N0} °C" : "—";
        TxtPerfGpuClock.Text = gpu?.CoreClockMhz is { } clock ? $"{clock:N0} MHz" : "—";

        if (gpu?.MemoryUsedMb is { } used)
        {
            TxtPerfGpuVram.Text = gpu.MemoryTotalMb is { } total
                ? $"{used:N0} / {total:N0} MB"
                : $"{used:N0} MB";
        }
        else
        {
            TxtPerfGpuVram.Text = "—";
        }

        BarPerfGpuVram.Value = gpu?.MemoryUsedMb is { } u && gpu.MemoryTotalMb is { } t && t > 0
            ? Math.Clamp(u / t * 100, 0, 100)
            : 0;
    }

    private void ApplyTemperature()
    {
        UpdateGpuMetrics();

        if (_temperatureReading is not { } reading)
        {
            TxtTemperature.Text = "—";
            TxtTemperatureNote.Text = "Detectando sensores...";
            BtnInstallSensors.Visibility = Visibility.Collapsed;
            return;
        }

        bool needsDriver = !reading.SensorAvailable && !SensorDriverInstaller.IsInstalled();
        BtnInstallSensors.Visibility = needsDriver ? Visibility.Visible : Visibility.Collapsed;

        if (reading.Celsius is { } temp)
        {
            TxtTemperature.Text = reading.IsApproximate ? $"{temp:N0} °C aprox." : $"{temp:N0} °C";

            if (reading.IsApproximate)
            {
                TxtTemperatureNote.Text = needsDriver
                    ? "Temperatura del ACPI (aprox.). Falta el driver de sensores."
                    : "ACPI aproximado · ejecuta como administrador para el sensor real";
            }
            else
            {
                TxtTemperatureNote.Text = reading.Source;
            }
            return;
        }

        TxtTemperature.Text = "—";
        TxtTemperatureNote.Text = needsDriver
            ? "Falta el driver de sensores para leer la temperatura real"
            : IsAdministrator()
                ? "Sensor no soportado · puede que 'Integridad de memoria' bloquee el driver"
                : "Ejecuta como administrador para leer los sensores";
    }

    private async void BtnInstallSensors_Click(object sender, RoutedEventArgs e)
    {
        BtnInstallSensors.IsEnabled = false;
        TxtTemperatureNote.Foreground = (Brush)FindResource("MutedBrush");
        TxtTemperatureNote.Text = "Descargando e instalando driver de sensores...";

        try
        {
            var result = await SensorDriverInstaller.InstallAsync();

            _log.Add(result.Message);
            TxtTemperatureNote.Text = result.Message;
            TxtTemperatureNote.Foreground =
                (Brush)FindResource(result.Success ? "GreenBrush" : "RedBrush");

            if (result.Success)
            {
                _temperatureReader.Reset();
                await RefreshTemperatureAsync();
                TxtTemperatureNote.Foreground = (Brush)FindResource("MutedBrush");
            }
        }
        finally
        {
            BtnInstallSensors.IsEnabled = true;
        }
    }

    private void UpdateStatus()
    {
        double pct = _liveRamUsagePercent >= 0 ? _liveRamUsagePercent : _ram?.UsagePercent ?? 0;
        if (_ram is null && _liveRamUsagePercent < 0) return;

        if (pct < 70)
        {
            TxtStatus.Text = "Excelente";
            TxtStatus.Foreground = (Brush)FindResource("GreenBrush");
        }
        else if (pct < 85)
        {
            TxtStatus.Text = "Aceptable";
            TxtStatus.Foreground = (Brush)FindResource("YellowBrush");
        }
        else
        {
            TxtStatus.Text = "Memoria alta";
            TxtStatus.Foreground = (Brush)FindResource("RedBrush");
        }
    }

    // ---------------------------------------------------------------
    //  Uso real en vivo (CPU, RAM y discos)
    // ---------------------------------------------------------------
    private void OnTick()
    {
        UpdateLiveUsage();

        if (!_isPaused)
        {
            RecordHistory();
            RedrawGraphs();
        }

        _ticks++;
        if (_ticks % 2 == 0)
        {
            _ = RefreshTemperatureAsync();
        }
        if (_ticks % 5 == 0)
        {
            RefreshProcesses();
        }
        if (_ticks % 10 == 0)
        {
            RefreshDisksLive();
        }

        PublishSnapshot();

        if (MobileView.Visibility == Visibility.Visible)
        {
            RefreshMobileStatus();
        }
    }

    private void RecordHistory()
    {
        _cpuHistory.Enqueue(_lastCpu);
        if (_cpuHistory.Count > MaxHistoryPoints) _cpuHistory.Dequeue();

        double ram = _liveRamUsagePercent >= 0 ? _liveRamUsagePercent : 0;
        _ramHistory.Enqueue(ram);
        if (_ramHistory.Count > MaxHistoryPoints) _ramHistory.Dequeue();

        double gpuLoad = _gpuMetrics?.LoadPercent ?? 0;
        _gpuHistory.Enqueue(gpuLoad);
        if (_gpuHistory.Count > MaxHistoryPoints) _gpuHistory.Dequeue();

        if (_temperatureReading is { Celsius: { } temp })
        {
            _tempHistory.Enqueue(temp);
            if (_tempHistory.Count > MaxHistoryPoints) _tempHistory.Dequeue();
        }

        TxtPerfCpu.Text = $"{_lastCpu:N0} %";
        TxtPerfRam.Text = $"{ram:N0} %";
        TxtPerfTemp.Text = _tempHistory.Count > 0 ? $"{_tempHistory.Last():N0} °C" : "—";
        TxtPerfCpuAvg.Text = _cpuHistory.Count > 0
            ? $"Promedio: {_cpuHistory.Average():N0} % · Máx: {_cpuHistory.Max():N0} %"
            : "Promedio: —";
        TxtPerfRamAvg.Text = _ramHistory.Count > 0
            ? $"Promedio: {_ramHistory.Average():N0} % · Máx: {_ramHistory.Max():N0} %"
            : "Promedio: —";
        TxtPerfGpuAvg.Text = _gpuHistory.Count > 0
            ? $"Promedio: {_gpuHistory.Average():N0} % · Máx: {_gpuHistory.Max():N0} %"
            : "Promedio: —";
        TxtPerfTempAvg.Text = _tempHistory.Count > 0
            ? $"Promedio: {_tempHistory.Average():N0} °C · Máx: {_tempHistory.Max():N0} °C"
            : "Promedio: —";

        if (_cpuHistory.Count >= 5)
        {
            double cpuAvg = _cpuHistory.Average();
            double ramAvg = _ramHistory.Average();
            double gpuAvg = _gpuHistory.Average();

            string hint = cpuAvg > 70 || ramAvg > 85
                ? "El equipo está bajo carga alta."
                : "El equipo se mantiene en un rango saludable.";

            if (gpuAvg > 70 && cpuAvg < 60) hint += " La GPU es el componente más exigido.";
            else if (cpuAvg > 70 && gpuAvg < 40) hint += " La CPU es el componente más exigido.";

            if (_tempHistory.Count > 0 && _tempHistory.Max() > 85)
            {
                hint += " Temperatura alta: revisa la ventilación.";
            }

            TxtPerfSummary.Text =
                $"En los últimos {_cpuHistory.Count} segundos la CPU promedió {cpuAvg:N0}%, " +
                $"la RAM un {ramAvg:N0}% y la GPU un {gpuAvg:N0}%. " + hint;
        }
    }

    private void BtnPausePerf_Click(object sender, RoutedEventArgs e)
    {
        _isPaused = !_isPaused;
        BtnPausePerf.Content = _isPaused ? "▶ Reanudar" : "⏸ Pausar";
        if (!_isPaused) RedrawGraphs();
    }

    private void BtnExportPerfCsv_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = $"TurboPC-rendimiento-{DateTime.Now:yyyyMMdd-HHmm}.csv",
                Filter = "CSV (*.csv)|*.csv|Todos los archivos (*.*)|*.*"
            };

            if (dialog.ShowDialog(this) != true) return;

            var cpu = _cpuHistory.ToArray();
            var ram = _ramHistory.ToArray();
            var gpu = _gpuHistory.ToArray();
            var temp = _tempHistory.ToArray();
            int rows = new[] { cpu.Length, ram.Length, gpu.Length, temp.Length }.Max();

            var text = new System.Text.StringBuilder();
            text.AppendLine("Segundo,CPU (%),RAM (%),GPU (%),Temperatura (C)");

            for (int i = 0; i < rows; i++)
            {
                text.AppendLine(string.Join(",",
                    (i + 1).ToString(),
                    ValueAt(cpu, rows, i),
                    ValueAt(ram, rows, i),
                    ValueAt(gpu, rows, i),
                    ValueAt(temp, rows, i)));
            }

            File.WriteAllText(dialog.FileName, text.ToString());
            MessageBox.Show(this, "Historial exportado correctamente.", "TurboPC",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "No se pudo exportar el historial: " + ex.Message, "TurboPC",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string ValueAt(double[] values, int rows, int row)
    {
        int offset = rows - values.Length;
        return row < offset ? string.Empty : values[row - offset].ToString("0");
    }

    private void Graph_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawGraphs();

    private void RedrawGraphs()
    {
        DrawGraph(CpuGraphCanvas, CpuGraphLine, _cpuHistory, "#22D3EE");
        DrawGraph(RamGraphCanvas, RamGraphLine, _ramHistory, "#34D399");
        DrawGraph(GpuGraphCanvas, GpuGraphLine, _gpuHistory, "#F59E0B");
        DrawGraph(TempGraphCanvas, TempGraphLine, _tempHistory, "#F87171");
    }

    private static void DrawGraph(System.Windows.Controls.Canvas canvas, System.Windows.Shapes.Polyline line,
                                  Queue<double> data, string color)
    {
        double width = canvas.ActualWidth;
        double height = canvas.ActualHeight;
        if (width <= 1 || height <= 1) return;

        var points = new PointCollection();
        var values = data.ToArray();
        int count = values.Length;

        for (int i = 0; i < count; i++)
        {
            double x = MaxHistoryPoints <= 1 ? 0 : i * (width / (MaxHistoryPoints - 1));
            double y = height - (Math.Clamp(values[i], 0, 100) / 100.0) * height;
            points.Add(new Point(x, Math.Clamp(y, 1, height - 1)));
        }

        line.Points = points;
        line.Stroke = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    }

    private void UpdateLiveUsage()
    {
        double cpu = _cpuReader.Read();
        _lastCpu = cpu;
        TxtCpuUsage.Text = $"{cpu:N0} %";
        BarCpuUsage.Value = cpu;
        TxtFeatCpuUsage.Text = $"{cpu:N0} %";
        BarFeatCpu.Value = cpu;

        var mem = NativeMethods.MEMORYSTATUSEX.Create();
        if (NativeMethods.GlobalMemoryStatusEx(ref mem))
        {
            double totalGb = mem.ullTotalPhys / 1024.0 / 1024.0 / 1024.0;
            double freeGb = mem.ullAvailPhys / 1024.0 / 1024.0 / 1024.0;
            double usedGb = totalGb - freeGb;
            double usedPct = mem.dwMemoryLoad;
            _liveRamUsagePercent = usedPct;

            TxtRamValue.Text = $"{freeGb:N1} GB libres";
            TxtRamSub.Text = totalGb > 0 ? $"de {totalGb:N1} GB en total" : "Memoria total no disponible";
            TxtRamUsage.Text = $"{usedPct:N0} %";
            BarRamUsage.Value = usedPct;

            TxtFeatRamSummary.Text = totalGb > 0 ? $"{totalGb:N1} GB instalados" : "Memoria no disponible";
            TxtFeatRamDetails.Text = $"{usedGb:N1} GB en uso · {freeGb:N1} GB libres";
            TxtFeatRamUsage.Text = $"{usedPct:N0} %";
            BarFeatRam.Value = usedPct;

            UpdateStatus();
            UpdateHealth();
        }
    }

    private void RefreshDisksLive()
    {
        var disks = SystemInfoProvider.ReadDisks();
        _disks = disks;

        DiskList.ItemsSource = disks
            .Select(d => new DiskCardItem
            {
                Title = $"{d.Root}  {d.Label}",
                UsedPercent = d.UsedPercent,
                UsedText = $"{d.UsedPercent:N0}% usado",
                FreeText = $"{d.FreeGb:N1} GB libres de {d.TotalGb:N1} GB",
                Meta = $"{d.Format} · {d.DriveType}"
            })
            .ToList();

        var mainDisk = disks.FirstOrDefault(d => d.Root.StartsWith("C", StringComparison.OrdinalIgnoreCase))
                       ?? disks.FirstOrDefault();

        if (mainDisk is not null)
        {
            TxtStorage.Text = $"{mainDisk.FreeGb:N1} GB libres";
            TxtStorageSub.Text = $"de {mainDisk.TotalGb:N1} GB · unidad {mainDisk.Root}";
        }
    }

    // ---------------------------------------------------------------
    //  Procesos con más RAM
    // ---------------------------------------------------------------
    private void RefreshProcesses()
    {
        var items = new List<ProcessMemoryItem>();
        var procSnapshot = new List<PcProc>();
        Process[] processes = Array.Empty<Process>();

        try
        {
            processes = Process.GetProcesses();

            var top = processes
                .Select(p =>
                {
                    string name;
                    long memory;
                    try { name = p.ProcessName; } catch { name = "desconocido"; }
                    try { memory = p.WorkingSet64; } catch { memory = 0; }
                    return new { name, memory };
                })
                .GroupBy(x => x.name)
                .Select(g => new { Name = g.Key, Memory = g.Sum(x => x.memory) })
                .OrderByDescending(x => x.Memory)
                .Take(5)
                .ToList();

            long max = top.Count > 0 ? Math.Max(1, top.Max(x => x.Memory)) : 1;
            int rank = 1;

            foreach (var entry in top)
            {
                items.Add(new ProcessMemoryItem
                {
                    Rank = rank++,
                    Name = entry.Name,
                    MemoryText = FormatBytes(entry.Memory),
                    Percent = Math.Min(100.0, entry.Memory * 100.0 / max)
                });

                procSnapshot.Add(new PcProc
                {
                    Name = entry.Name,
                    MemoryBytes = entry.Memory
                });
            }
        }
        catch
        {
            // Lista vacía si falla la enumeración.
        }
        finally
        {
            foreach (var p in processes)
            {
                p.Dispose();
            }
        }

        _lastProcesses = procSnapshot;
        ProcessList.ItemsSource = items;
    }

    // ---------------------------------------------------------------
    //  Servidor para la app movil (panel + segunda pantalla)
    // ---------------------------------------------------------------
    private PcSnapshot BuildPcSnapshot()
    {
        var snapshot = new PcSnapshot
        {
            Time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Host = Environment.MachineName
        };

        if (_cpu is { } cpu)
        {
            double usage = _lastCpu;
            if (!double.IsFinite(usage)) usage = 0;

            snapshot.Cpu = new PcCpu
            {
                Name = cpu.Name,
                Cores = cpu.Cores,
                Threads = cpu.Threads,
                Usage = Math.Round(usage, 1)
            };
        }

        if (_ram is { } ram)
        {
            double percent = _liveRamUsagePercent >= 0 ? _liveRamUsagePercent : ram.UsagePercent;
            if (!double.IsFinite(percent)) percent = 0;

            snapshot.Ram = new PcRam
            {
                TotalGb = Math.Round(ram.TotalGb, 1),
                UsedGb = Math.Round(ram.UsedGb, 1),
                Percent = Math.Round(percent, 1)
            };
        }

        if (_temperatureReading is { } reading)
        {
            snapshot.Temp = new PcTemp
            {
                Celsius = RoundValue(reading.Celsius, 1),
                Source = reading.Source ?? "",
                Approximate = reading.IsApproximate
            };

            if (reading.Gpus is { } gpuList)
            {
                foreach (var gpu in gpuList)
                {
                    snapshot.Gpus.Add(new PcGpu
                    {
                        Name = gpu.Name ?? "",
                        Load = RoundValue(gpu.LoadPercent, 1),
                        Temp = RoundValue(gpu.Celsius, 1),
                        ClockMhz = RoundValue(gpu.CoreClockMhz, 0),
                        MemoryUsedMb = RoundValue(gpu.MemoryUsedMb, 0),
                        MemoryTotalMb = RoundValue(gpu.MemoryTotalMb, 0)
                    });
                }
            }
        }

        if (_gpuMetrics is { } primary)
        {
            snapshot.Gpu = new PcGpu
            {
                Name = primary.Name ?? "",
                Load = RoundValue(primary.LoadPercent, 1),
                Temp = RoundValue(primary.Celsius, 1),
                ClockMhz = RoundValue(primary.CoreClockMhz, 0),
                MemoryUsedMb = RoundValue(primary.MemoryUsedMb, 0),
                MemoryTotalMb = RoundValue(primary.MemoryTotalMb, 0)
            };
        }
        else if (snapshot.Gpus.Count > 0)
        {
            snapshot.Gpu = snapshot.Gpus[0];
        }

        foreach (var disk in _disks)
        {
            double percent = disk.UsedPercent;
            if (!double.IsFinite(percent)) percent = 0;

            snapshot.Disks.Add(new PcDisk
            {
                Root = disk.Root,
                Label = disk.Label,
                TotalGb = Math.Round(disk.TotalGb, 1),
                FreeGb = Math.Round(disk.FreeGb, 1),
                Percent = Math.Round(percent, 1),
                Format = disk.Format,
                DriveType = disk.DriveType
            });
        }

        foreach (var proc in _lastProcesses.Take(8))
        {
            snapshot.Processes.Add(proc);
        }

        if (_systemDetails is { } details)
        {
            snapshot.Sys = new PcSys
            {
                Windows = details.Windows,
                Uptime = details.Uptime,
                Board = details.Motherboard,
                Bios = details.Bios,
                RefreshRate = details.RefreshRate
            };

            foreach (var net in details.Networks)
            {
                snapshot.Network.Add(new PcNet
                {
                    Name = net.Name,
                    Ip = net.Ip,
                    Mac = net.Mac
                });
            }
        }

        return snapshot;
    }

    private static double? RoundValue(double? value, int digits)
    {
        if (value is not { } number || double.IsNaN(number) || double.IsInfinity(number))
        {
            return null;
        }

        return Math.Round(number, digits);
    }

    private void PublishSnapshot()
    {
        try
        {
            _monitorServer?.UpdateSnapshot(BuildPcSnapshot());
        }
        catch
        {
            // El panel sigue funcionando aunque falle una lectura puntual.
        }
    }

    // ---------------------------------------------------------------
    //  Programas de inicio
    // ---------------------------------------------------------------
    private void LoadStartupItems()
    {
        try
        {
            var entries = StartupManager.Enumerate();
            _startupItems = entries.Select(e =>
            {
                var (impact, color) = EstimateStartupImpact(e.Name);
                return new StartupItemView
                {
                    Name = e.Name,
                    Source = e.Source,
                    Command = e.Command,
                    StatusText = e.Enabled ? "Activo" : "Desactivado",
                    ActionText = e.Enabled ? "Deshabilitar" : "Habilitar",
                    ImpactText = impact,
                    ImpactColor = color,
                    Entry = e
                };
            }).ToList();

            ApplyStartupFilter();

            int active = entries.Count(e => e.Enabled);
            TxtStartupSummary.Text = entries.Count == 0
                ? "No se encontraron programas de inicio."
                : $"{entries.Count} programas encontrados · {active} activos · {entries.Count - active} desactivados.";
        }
        catch (Exception ex)
        {
            TxtStartupSummary.Text = "No se pudieron leer los programas de inicio: " + ex.Message;
        }
    }

    private void ApplyStartupFilter()
    {
        string query = TxtStartupSearch?.Text?.Trim() ?? string.Empty;

        StartupList.ItemsSource = string.IsNullOrWhiteSpace(query)
            ? _startupItems
            : _startupItems.Where(i =>
                i.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || i.Command.Contains(query, StringComparison.OrdinalIgnoreCase)
                || i.Source.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void TxtStartupSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyStartupFilter();

    private static (string Text, string Color) EstimateStartupImpact(string name)
    {
        string value = name.ToLowerInvariant();

        string[] high =
        {
            "steam", "discord", "skype", "teams", "spotify", "onedrive", "dropbox", "zoom",
            "java", "adobe", "chrome", "firefox", "edge", "razer", "corsair", "icue",
            "logitech", "obs", "telegram", "whatsapp", "slack", "epic", "battle.net",
            "riot", "origin", "nvidia", "geforce", "overwolf"
        };

        string[] low =
        {
            "update", "updater", "helper", "scheduler", "crash", "report", "telemetry",
            "jusched", "securityhealth", "ctfmon", "volume", "realtek", "audio",
            "synaptics", "touchpad", "supportassist", "dell", "hp", "lenovo"
        };

        if (high.Any(h => value.Contains(h))) return ("Impacto alto", "#F87171");
        if (low.Any(l => value.Contains(l))) return ("Impacto bajo", "#34D399");
        return ("Impacto medio", "#F59E0B");
    }

    private void StartupOpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button ||
            button.DataContext is not StartupItemView item)
        {
            return;
        }

        try
        {
            string path = item.Entry.FilePath;
            if (string.IsNullOrWhiteSpace(path)) path = ExtractExecutable(item.Command);

            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
                {
                    UseShellExecute = true
                });
                return;
            }

            string? folder = string.IsNullOrWhiteSpace(path) ? null : Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"")
                {
                    UseShellExecute = true
                });
                return;
            }

            Log($"No se encontró la ubicación de {item.Name}.", false);
        }
        catch (Exception ex)
        {
            Log("No se pudo abrir la ubicación: " + ex.Message, false);
        }
    }

    private static string ExtractExecutable(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return string.Empty;

        string cmd = command.Trim();

        if (cmd.StartsWith("\""))
        {
            int end = cmd.IndexOf('"', 1);
            if (end > 1) return Environment.ExpandEnvironmentVariables(cmd.Substring(1, end - 1));
        }

        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe >= 0)
        {
            return Environment.ExpandEnvironmentVariables(cmd.Substring(0, exe + 4).Trim());
        }

        int space = cmd.IndexOf(' ');
        string first = space > 0 ? cmd.Substring(0, space) : cmd;
        return Environment.ExpandEnvironmentVariables(first.Trim('"'));
    }

    private void BtnRefreshStartup_Click(object sender, RoutedEventArgs e) => LoadStartupItems();

    private async void BtnAddStartup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Selecciona un programa para iniciar con Windows",
            Filter = "Programas (*.exe)|*.exe|Accesos directos (*.lnk)|*.lnk|Todos los archivos (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) != true) return;

        string name = Path.GetFileNameWithoutExtension(dialog.FileName);
        string command = $"\"{dialog.FileName}\"";
        var (success, message) = await Task.Run(() => StartupManager.AddUserStartup(name, command));
        Log($"{name}: {message}", success);
        LoadStartupItems();
    }

    private async void StartupToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button ||
            button.DataContext is not StartupItemView item)
        {
            return;
        }

        button.IsEnabled = false;
        string action = item.Entry.Enabled ? "Deshabilitando" : "Habilitando";
        Log($"{action} {item.Name}...");

        try
        {
            var (success, message) = await Task.Run(() => StartupManager.Toggle(item.Entry));
            Log($"{item.Name}: {message}", success);
        }
        catch (Exception ex)
        {
            Log("No se pudo cambiar el programa de inicio: " + ex.Message, false);
        }
        finally
        {
            LoadStartupItems();
        }
    }

    // ---------------------------------------------------------------
    //  Permisos de administrador
    // ---------------------------------------------------------------
    private void SetupElevation()
    {
        if (IsAdministrator())
        {
            BtnElevate.Content = "Ya eres administrador";
            BtnElevate.IsEnabled = false;
            TxtElevateNote.Text = "TurboPC se está ejecutando con permisos de administrador. Todas las optimizaciones están disponibles.";
        }
    }

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private void BtnElevate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                exe = Process.GetCurrentProcess().MainModule?.FileName;
            }

            if (string.IsNullOrEmpty(exe))
            {
                Log("No se pudo localizar el ejecutable de TurboPC.", false);
                return;
            }

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas"
            };

            Process.Start(psi);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Log("No se pudo reiniciar como administrador: " + ex.Message, false);
        }
    }

    // ---------------------------------------------------------------
    //  Tarjetas de optimización adicionales
    // ---------------------------------------------------------------
    private sealed record OptimizationCard(
        string Title,
        string Description,
        string ButtonText,
        string StartMessage,
        Func<Task<OptimizationResult>> Action,
        string? ConfirmMessage = null,
        Action? After = null);

    private void BuildExtraOptimizations()
    {
        AddOptimizationSection("Limpieza profunda",
            new OptimizationCard("🧾  Reportes de errores", "Borra reportes de Windows Error Reporting, minivolcados y volcados de fallos.",
                "Limpiar reportes", "Limpiando reportes de errores...", OptimizationService.CleanErrorReportsAsync),
            new OptimizationCard("🖨️  Cola de impresión", "Vacía los trabajos de impresión atascados y libera espacio del spooler.",
                "Limpiar impresión", "Limpiando la cola de impresión...", OptimizationService.CleanPrintQueueAsync),
            new OptimizationCard("🖼️  Caché de miniaturas", "Elimina las miniaturas e iconos cacheados del Explorador de Windows.",
                "Limpiar miniaturas", "Limpiando la caché de miniaturas...", OptimizationService.CleanThumbnailCacheAsync),
            new OptimizationCard("🏪  Caché de Microsoft Store", "Limpia la caché local de la Tienda para corregir fallos y liberar espacio.",
                "Limpiar Store", "Limpiando la caché de Microsoft Store...", OptimizationService.CleanStoreCacheAsync),
            new OptimizationCard("📦  Delivery Optimization", "Borra los archivos temporales de distribución de actualizaciones.",
                "Limpiar Delivery", "Limpiando Delivery Optimization...", OptimizationService.CleanDeliveryOptimizationAsync),
            new OptimizationCard("🌐  Cachés de aplicaciones", "Limpia la caché de Chrome, Edge, Firefox, Discord, Teams y Spotify.",
                "Limpiar cachés", "Limpiando cachés de aplicaciones...", OptimizationService.CleanAppCachesAsync,
                "Se borrarán cachés de navegadores y apps (no se cierran sesiones ni contraseñas). ¿Continuar?"));

        AddOptimizationSection("Red",
            new OptimizationCard("☁️  DNS Cloudflare", "Configura el DNS 1.1.1.1 / 1.0.0.1 para una navegación más rápida y privada.",
                "Usar Cloudflare", "Configurando DNS de Cloudflare...", () => OptimizationService.SetDnsAsync("1.1.1.1", "1.0.0.1")),
            new OptimizationCard("🔍  DNS Google", "Configura el DNS 8.8.8.8 / 8.8.4.4 como alternativa global.",
                "Usar Google", "Configurando DNS de Google...", () => OptimizationService.SetDnsAsync("8.8.8.8", "8.8.4.4")),
            new OptimizationCard("📡  Renovar IP y ARP", "Vacia la tabla ARP y solicita una nueva dirección IP al router.",
                "Renovar IP", "Renovando la dirección IP...", OptimizationService.FlushArpRenewAsync),
            new OptimizationCard("🔌  Restablecer pila de red", "Restablece Winsock y TCP/IP. Requiere reiniciar el equipo.",
                "Restablecer red", "Restableciendo la pila de red...", OptimizationService.ResetNetworkStackAsync,
                "Se restablecerá la pila de red (Winsock/TCP-IP) y deberás reiniciar el equipo. ¿Continuar?"));

        AddOptimizationSection("Rendimiento y energía",
            new OptimizationCard("🚀  Rendimiento máximo", "Activa el plan Ultimate Performance, el más agresivo de Windows.",
                "Activar máximo", "Activando el plan de rendimiento máximo...", OptimizationService.SetUltimatePerformanceAsync),
            new OptimizationCard("🎨  Efectos visuales rápidos", "Desactiva animaciones y transparencias para dar prioridad al rendimiento.",
                "Ajustar efectos", "Ajustando los efectos visuales...", OptimizationService.SetVisualEffectsPerformanceAsync,
                "Se desactivarán animaciones y efectos visuales para priorizar el rendimiento. ¿Continuar?"),
            new OptimizationCard("🕵️  Desactivar telemetría", "Reduce el envío de datos de diagnóstico y detiene servicios de seguimiento.",
                "Desactivar telemetría", "Desactivando la telemetría...", OptimizationService.DisableTelemetryAsync,
                "Se desactivará la telemetría y se detendrán servicios de diagnóstico. ¿Continuar?"));

        AddOptimizationSection("Perfiles de energía",
            new OptimizationCard("🎮  Perfil gaming", "Alto rendimiento, RAM liberada, DNS limpio y Modo juego activado.",
                "Activar gaming", "Activando el perfil gaming...", OptimizationService.ActivateGamingModeAsync),
            new OptimizationCard("💼  Perfil trabajo", "Plan equilibrado y caché DNS limpia para un uso diario estable.",
                "Activar trabajo", "Activando el perfil trabajo...", OptimizationService.ActivateWorkModeAsync),
            new OptimizationCard("🔋  Perfil batería", "Plan de ahorro de energía y memoria RAM liberada para durar más.",
                "Activar batería", "Activando el perfil batería...", OptimizationService.ActivateBatteryModeAsync));

        AddOptimizationSection("Mantenimiento",
            new OptimizationCard("🔄  Reiniciar Explorador", "Reinicia explorer.exe para refrescar el escritorio, la barra de tareas y los iconos.",
                "Reiniciar Explorador", "Reiniciando el Explorador...", OptimizationService.RestartExplorerAsync,
                "El escritorio y la barra de tareas se reiniciarán durante unos segundos. ¿Continuar?"),
            new OptimizationCard("🛠️  Reparar sistema (SFC/DISM)", "Comprueba y repara archivos dañados de Windows. Puede tardar 10-30 minutos.",
                "Reparar Windows", "Reparando archivos del sistema (puede tardar)...", OptimizationService.RepairSystemFilesAsync,
                "SFC y DISM pueden tardar entre 10 y 30 minutos. No cierres TurboPC. ¿Continuar?"),
            new OptimizationCard("🗓️  Limpieza semanal", "Programa una tarea que limpie temporales cada domingo a las 3:00.",
                "Programar limpieza", "Programando la limpieza semanal...", OptimizationService.ScheduleWeeklyCleanupAsync,
                "Se creará una tarea programada que limpiará temporales cada domingo a las 3:00. ¿Continuar?"));

        AddOptimizationSection("Seguridad y respaldo",
            new OptimizationCard("🛡️  Punto de restauración", "Crea un punto de restauración del sistema antes de hacer cambios importantes.",
                "Crear punto", "Creando un punto de restauración...", OptimizationService.CreateRestorePointAsync,
                "Se creará un punto de restauración del sistema (requiere Protección del sistema activa en C:). ¿Continuar?"),
            new OptimizationCard("🧾  Vaciar registros de eventos", "Limpia los registros de Aplicación y Sistema de Windows.",
                "Vaciar registros", "Vaciando registros de eventos...", OptimizationService.CleanEventLogsAsync,
                "Se borrarán los registros de eventos de Aplicación y Sistema. ¿Continuar?"));

        AddOptimizationSection("Avanzado (bajo tu responsabilidad)",
            new OptimizationCard("⚙️  Desactivar servicios", "Desactiva DiagTrack, MapsBroker, Fax y otros servicios poco necesarios.",
                "Desactivar servicios", "Desactivando servicios innecesarios...", OptimizationService.DisableUnnecessaryServicesAsync,
                "Se desactivarán varios servicios del sistema (telemetría, mapas, fax, registro remoto). Puede afectar funciones de Windows. ¿Continuar?"),
            new OptimizationCard("🗂️  Limpiar Prefetch", "Borra la caché de precarga. Windows la regenerará con el uso.",
                "Limpiar Prefetch", "Limpiando Prefetch...", OptimizationService.CleanPrefetchAsync,
                "Se borrará la caché de Prefetch; las primeras aperturas de apps serán algo más lentas. ¿Continuar?"),
            new OptimizationCard("🔥  Cerrar apps con más CPU", "Termina las 5 aplicaciones con mayor uso de CPU en este momento.",
                "Cerrar apps", "Midiendo y cerrando apps con más CPU...", OptimizationService.CloseTopCpuAppsAsync,
                "Se cerrarán las 5 aplicaciones con mayor uso de CPU y se perderá el trabajo sin guardar. ¿Continuar?"));

        AddRiskSection(
            "🔴 No seguras — solo para expertos",
            "Estas acciones desactivan servicios y ajustes internos de Windows. Pueden reducir la seguridad, comodidad o estabilidad del equipo, y algunas necesitan reinicio. Úsalas solo si asumes la responsabilidad. Si algo va mal, usa 'Restaurar valores recomendados'.",
            new OptimizationCard("♻️  Restaurar valores recomendados",
                "Vuelve a activar SysMain, la búsqueda, la hibernación, la compresión de memoria y los ajustes de red.",
                "Restaurar", "Restaurando los valores recomendados...", OptimizationService.RestoreRecommendedAsync,
                "Se restaurarán los servicios y ajustes recomendados de Windows. ¿Continuar?"),
            new OptimizationCard("⚙️  Desactivar SysMain", "Detiene Superfetch. Ideal en SSD; en HDD puede ralentizar la carga de apps.",
                "Desactivar SysMain", "Desactivando SysMain...", OptimizationService.DisableSysMainAsync),
            new OptimizationCard("🔎  Desactivar búsqueda", "Detiene la indexación de Windows. La búsqueda del menú Inicio será más lenta.",
                "Desactivar búsqueda", "Desactivando la indexación...", OptimizationService.DisableWindowsSearchAsync),
            new OptimizationCard("🎥  Desactivar Game DVR", "Apaga la grabación en segundo plano de la Xbox Game Bar.",
                "Desactivar Game DVR", "Desactivando Game DVR...", OptimizationService.DisableGameDvrAsync),
            new OptimizationCard("🔋  Quitar Power Throttling", "Evita que Windows limite la CPU en segundo plano. Puede subir temperatura y consumo.",
                "Quitar limitación", "Desactivando Power Throttling...", OptimizationService.DisablePowerThrottlingAsync),
            new OptimizationCard("🧠  Sin compresión de memoria", "Desactiva la compresión de memoria RAM. Puede aumentar el uso de memoria.",
                "Desactivar compresión", "Desactivando la compresión de memoria...", OptimizationService.DisableMemoryCompressionAsync),
            new OptimizationCard("💤  Desactivar hibernación", "Libera el archivo hiberfil.sys, pero pierdes hibernación y arranque rápido.",
                "Desactivar hibernación", "Desactivando la hibernación...", OptimizationService.DisableHibernationAsync),
            new OptimizationCard("🎮  Desactivar Nagle", "Reduce la latencia en juegos online. Reinicia para aplicarlo.",
                "Desactivar Nagle", "Desactivando el algoritmo de Nagle...", OptimizationService.DisableNagleAsync),
            new OptimizationCard("🧹  Ocultar Cortana/Widgets", "Oculta Cortana, Widgets, Copilot y el cuadro de búsqueda de la barra de tareas.",
                "Ocultar extras", "Ocultando extras de Windows...", OptimizationService.ReduceWindowsExtrasAsync),
            new OptimizationCard("📴  Tareas de telemetría", "Desactiva tareas programadas de telemetría y comentarios de Windows.",
                "Desactivar tareas", "Desactivando tareas de telemetría...", OptimizationService.DisableTelemetryTasksAsync),
            new OptimizationCard("🌐  Desactivar IPv6", "Desactiva IPv6 por completo. Requiere reinicio y puede afectar a algunas redes.",
                "Desactivar IPv6", "Desactivando IPv6...", OptimizationService.DisableIpv6Async,
                "Se desactivará IPv6 en todo el sistema y deberás reiniciar. ¿Continuar?"),
            new OptimizationCard("🧩  Desactivar más servicios", "Desactiva servicios extra como RemoteRegistry, WerSvc, PcaSvc y WMPNetworkSvc.",
                "Desactivar servicios", "Desactivando servicios adicionales...", OptimizationService.DisableExtraServicesAsync,
                "Se desactivarán varios servicios adicionales de Windows. ¿Continuar?"),
            new OptimizationCard("↩️  Reactivar IPv6", "Vuelve a habilitar IPv6 si alguna red lo necesita.",
                "Reactivar IPv6", "Restaurando IPv6...", OptimizationService.EnableIpv6Async,
                "Se volverá a habilitar IPv6 y deberás reiniciar. ¿Continuar?"));
    }

    private void AddOptimizationSection(string title, params OptimizationCard[] cards)
    {
        AddSectionHeader(title);

        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 10, 0, 0) };

        foreach (var card in cards)
        {
            var (border, _) = CreateOptimizationCard(card);
            grid.Children.Add(border);
        }

        ExtraOptimizationsPanel.Children.Add(grid);
    }

    private void AddRiskSection(string title, string disclaimer, OptimizationCard restoreCard,
        params OptimizationCard[] cards)
    {
        AddSectionHeader(title);

        var warning = new StackPanel();
        warning.Children.Add(new TextBlock
        {
            Text = "⚠️  Aviso de responsabilidad",
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("RedBrush")
        });
        warning.Children.Add(new TextBlock
        {
            Text = disclaimer,
            Style = (Style)FindResource("StatSub"),
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });

        var accept = new CheckBox
        {
            Content = "Entiendo los riesgos y acepto la responsabilidad",
            Foreground = (Brush)FindResource("TextBrush"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 12, 0, 0)
        };
        warning.Children.Add(accept);

        ExtraOptimizationsPanel.Children.Add(new Border
        {
            Style = (Style)FindResource("Card"),
            BorderBrush = (Brush)FindResource("RedBrush"),
            BorderThickness = new Thickness(1),
            Child = warning,
            Margin = new Thickness(0, 10, 0, 0)
        });

        // El botón de restaurar siempre está disponible, por seguridad.
        var restoreGrid = new UniformGrid { Columns = 1, Margin = new Thickness(0, 10, 0, 0) };
        var (restoreBorder, _) = CreateOptimizationCard(restoreCard);
        restoreGrid.Children.Add(restoreBorder);
        ExtraOptimizationsPanel.Children.Add(restoreGrid);

        var gatedButtons = new List<Button>();
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 10, 0, 0) };

        foreach (var card in cards)
        {
            var (border, button) = CreateOptimizationCard(card);
            button.IsEnabled = false;
            gatedButtons.Add(button);
            grid.Children.Add(border);
        }

        accept.Checked += (_, _) =>
        {
            foreach (var button in gatedButtons) button.IsEnabled = true;
        };
        accept.Unchecked += (_, _) =>
        {
            foreach (var button in gatedButtons) button.IsEnabled = false;
        };

        ExtraOptimizationsPanel.Children.Add(grid);
    }

    private void AddSectionHeader(string title)
    {
        ExtraOptimizationsPanel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 17,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 22, 0, 0)
        });
    }

    private (Border Border, Button Button) CreateOptimizationCard(OptimizationCard card)
    {
        var button = new Button
        {
            Content = card.ButtonText,
            Style = (Style)FindResource("ActionButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 16, 0, 0)
        };

        button.Click += async (_, _) =>
        {
            if (card.ConfirmMessage is not null && !Confirm(card.ConfirmMessage)) return;

            await RunActionAsync(button, card.StartMessage, card.Action);
            card.After?.Invoke();
        };

        var text = new StackPanel();
        text.Children.Add(new TextBlock
        {
            Text = card.Title,
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap
        });
        text.Children.Add(new TextBlock
        {
            Text = card.Description,
            Style = (Style)FindResource("StatSub"),
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(text, 0);
        Grid.SetRow(button, 1);
        content.Children.Add(text);
        content.Children.Add(button);

        return (new Border
        {
            Style = (Style)FindResource("Card"),
            Child = content
        }, button);
    }

    private bool Confirm(string message) =>
        MessageBox.Show(this, message, "TurboPC", MessageBoxButton.YesNo, MessageBoxImage.Warning)
        == MessageBoxResult.Yes;

    // ---------------------------------------------------------------
    //  Optimizaciones
    // ---------------------------------------------------------------
    private async void BtnFreeRam_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(BtnFreeRam, "Optimizando memoria RAM...", OptimizationService.FreeRamAsync);
        UpdateLiveUsage();
    }

    private async void BtnCleanTemp_Click(object sender, RoutedEventArgs e)
    {
        BtnCleanTemp.IsEnabled = false;
        BtnCleanTempOptimize.IsEnabled = false;
        TxtCleanResult.Foreground = (Brush)FindResource("YellowBrush");
        TxtCleanResult.Text = "Limpiando archivos temporales...";
        Log("Limpiando archivos temporales...");

        try
        {
            var result = await OptimizationService.CleanTempAsync();
            TxtCleanResult.Foreground = (Brush)FindResource(result.Success ? "GreenBrush" : "RedBrush");
            TxtCleanResult.Text = result.Message;
            Log(result.Message, result.Success);

            RefreshDisksLive();
            UpdateLiveUsage();
        }
        finally
        {
            BtnCleanTemp.IsEnabled = true;
            BtnCleanTempOptimize.IsEnabled = true;
        }
    }

    private async void BtnRecycleBin_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(BtnRecycleBin, "Vaciando la papelera de reciclaje...", OptimizationService.EmptyRecycleBinAsync);
        RefreshDisksLive();
    }

    private async void BtnFlushDns_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(BtnFlushDns, "Vaciando la caché DNS...", OptimizationService.FlushDnsAsync);
    }

    private async void BtnHighPerformance_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(BtnHighPerformance, "Activando el plan de alto rendimiento...", OptimizationService.SetHighPerformanceAsync);
    }

    private async void BtnOptimizeDisk_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(BtnOptimizeDisk, "Optimizando la unidad C: (puede tardar)...", () => OptimizationService.OptimizeDiskAsync("C"));
        RefreshDisksLive();
    }

    private async void BtnCleanWindowsUpdate_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(BtnCleanWindowsUpdate, "Limpiando la caché de Windows Update...", OptimizationService.CleanWindowsUpdateAsync);
        RefreshDisksLive();
    }

    private async void BtnGamingMode_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(BtnGamingMode, "Activando el modo gaming...", OptimizationService.ActivateGamingModeAsync);
        UpdateLiveUsage();
    }

    private async Task RunActionAsync(System.Windows.Controls.Button button, string startMessage, Func<Task<OptimizationResult>> action)
    {
        button.IsEnabled = false;
        Log(startMessage);

        try
        {
            var result = await action();
            Log(result.Message, result.Success);
        }
        catch (Exception ex)
        {
            Log("No se pudo completar la acción: " + ex.Message, false);
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private void Log(string message, bool success = true)
    {
        _log.Add($"[{DateTime.Now:HH:mm:ss}] {message}");
        if (_log.Count > 8)
        {
            _log.RemoveAt(0);
        }

        TxtOptimizeLog.Text = string.Join(Environment.NewLine, _log);
        TxtOptimizeLog.Foreground = (Brush)FindResource(success ? "TextBrush" : "RedBrush");
    }

    // ---------------------------------------------------------------
    //  Utilidades
    // ---------------------------------------------------------------
    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 MB";
        double mb = bytes / 1024.0 / 1024.0;
        return mb >= 1024 ? $"{mb / 1024.0:N1} GB" : $"{mb:N0} MB";
    }
}

public class ProcessMemoryItem
{
    public int Rank { get; set; }
    public string Name { get; set; } = string.Empty;
    public string MemoryText { get; set; } = string.Empty;
    public double Percent { get; set; }
}

public class GpuCardItem : INotifyPropertyChanged
{
    private string _temp = "—";

    public string Name { get; set; } = string.Empty;
    public string Processor { get; set; } = string.Empty;
    public string Driver { get; set; } = string.Empty;
    public string Vram { get; set; } = string.Empty;

    public string Temp
    {
        get => _temp;
        set
        {
            if (_temp == value) return;
            _temp = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Temp)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public class RamModuleItem
{
    public string Slot { get; set; } = string.Empty;
    public string Capacity { get; set; } = string.Empty;
    public string Speed { get; set; } = string.Empty;
}

public class DiskCardItem
{
    public string Title { get; set; } = string.Empty;
    public double UsedPercent { get; set; }
    public string UsedText { get; set; } = string.Empty;
    public string FreeText { get; set; } = string.Empty;
    public string Meta { get; set; } = string.Empty;
}

public class SystemDetailItem
{
    public SystemDetailItem(string label, string value)
    {
        Label = label;
        Value = value;
    }

    public string Label { get; }
    public string Value { get; }
}
