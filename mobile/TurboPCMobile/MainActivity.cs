using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Provider;
using Android.Views;
using Android.Widget;
using Color = Android.Graphics.Color;
using Orientation = Android.Widget.Orientation;

namespace TurboPCMobile;

[Activity(Label = "@string/app_name", MainLauncher = true, Theme = "@android:style/Theme.Material.NoActionBar")]
public class MainActivity : Activity
{
    private const string BgColor = "#0F1115";
    private const string CardColor = "#171A21";
    private const string BorderColor = "#242A36";
    private const string TextColor = "#E5E7EB";
    private const string MutedColor = "#9CA3AF";
    private const string AccentColor = "#3B82F6";
    private const string GoodColor = "#34D399";
    private const string WarnColor = "#F59E0B";
    private const string BadColor = "#F87171";
    private const int NotificationPermissionRequest = 7401;

    private static readonly string[] TabNames = { "Inicio", "CPU", "Sensores", "Batería", "Almacenamiento", "Sistema", "PC" };

    private LinearLayout _content = null!;
    private LinearLayout _tabBar = null!;
    private TextView _rootChip = null!;
    private TextView _updatedText = null!;
    private DeviceProbe _probe = null!;
    private Handler _handler = null!;
    private Action? _tickAction;
    private bool _timerRunning;
    private bool _refreshing;
    private bool _alive = true;
    private bool _pendingMonitorStart;
    private int _selectedTab;
    private MobileSnapshot? _snapshot;
    private Button? _monitorButton;

    private readonly PcClient _pcClient = new PcClient();
    private PcStats? _pcStats;
    private string _pcError = "";
    private string _pcWifiUrl = "http://192.168.101.83:8138";
    private string _pcMode = "wifi";
    private string _pcUrl = "http://192.168.101.83:8138";
    private bool _pcFetching;
    private bool _pcRunning;
    private Handler? _pcHandler;
    private Action? _pcLoop;
    private LinearLayout? _pcStatsWrap;
    private TextView? _pcStatusText;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        _handler = new Handler(Looper.MainLooper!);
        _probe = new DeviceProbe(this, new RootShell());

        try
        {
            var prefs = GetSharedPreferences("turbopc", FileCreationMode.Private);
            _pcWifiUrl = _pcClient.Normalize(prefs?.GetString("pc_url", _pcWifiUrl));
            _pcMode = prefs?.GetString("pc_mode", _pcMode) == "usb" ? "usb" : "wifi";
            ApplyPcModeUrl();
        }
        catch
        {
            ApplyPcModeUrl();
        }

        Window?.SetStatusBarColor(Col(BgColor));
        Window?.SetNavigationBarColor(Col(BgColor));

        var outer = new LinearLayout(this) { Orientation = Orientation.Vertical };
        outer.SetBackgroundColor(Col(BgColor));
        outer.SetPadding(Dp(16), Dp(14), Dp(16), 0);
        SetContentView(outer);

        outer.AddView(BuildHeader());
        outer.AddView(BuildTabs());

        var scroll = new ScrollView(this) { FillViewport = true };
        scroll.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            0,
            1f);

        _content = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _content.SetPadding(0, Dp(12), 0, Dp(28));
        scroll.AddView(_content, new ViewGroup.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));
        outer.AddView(scroll);

        RenderLoading("Recopilando datos del teléfono…");
    }

    protected override void OnResume()
    {
        base.OnResume();
        _alive = true;

        if (_snapshot is null)
        {
            _ = RefreshAsync(true);
        }
        else
        {
            _ = RefreshAsync(false);
        }

        StartTimer();
        UpdateMonitorButton();

        if (_selectedTab == 6)
        {
            StartPcPolling();
        }
    }

    protected override void OnPause()
    {
        StopTimer();
        StopPcPolling();
        base.OnPause();
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);

        if (requestCode != NotificationPermissionRequest)
        {
            return;
        }

        bool granted = grantResults.Length > 0 && grantResults[0] == Permission.Granted;
        if (granted && _pendingMonitorStart)
        {
            _pendingMonitorStart = false;
            StartMonitorService();
        }
        else
        {
            _pendingMonitorStart = false;
            Toast.MakeText(this, "Activa las notificaciones para usar el monitor.", ToastLength.Long)?.Show();
        }
    }

    protected override void OnDestroy()
    {
        _alive = false;
        StopTimer();
        StopPcPolling();
        base.OnDestroy();
    }

    private View BuildHeader()
    {
        var wrap = new LinearLayout(this) { Orientation = Orientation.Vertical };

        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Dp(10)
        };

        var titles = new LinearLayout(this) { Orientation = Orientation.Vertical };
        titles.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
        titles.AddView(Txt("Turbo Android", 26f, TextColor, true));
        titles.AddView(Txt("Salud, CPU y sensores en tiempo real", 12f, MutedColor));

        var monitor = SmallButton("Monitor");
        _monitorButton = monitor;
        monitor.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            RightMargin = Dp(8)
        };
        monitor.Click += (_, _) => ToggleMonitor();

        var refresh = SmallButton("Actualizar");
        refresh.Click += (_, _) => _ = RefreshAsync(false);

        row.AddView(titles);
        row.AddView(monitor);
        row.AddView(refresh);
        wrap.AddView(row);

        var meta = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        meta.SetGravity(GravityFlags.CenterVertical);

        _rootChip = Chip("ROOT ?", MutedColor, CardColor);
        _updatedText = Txt("Esperando datos", 11f, MutedColor);

        var updatedParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = Dp(8)
        };

        meta.AddView(_rootChip);
        meta.AddView(_updatedText, updatedParams);
        wrap.AddView(meta);

        return wrap;
    }

    private void ToggleMonitor()
    {
        if (TempMonitorService.IsRunning)
        {
            var stop = new Intent(this, typeof(TempMonitorService));
            stop.SetAction(TempMonitorService.ActionStop);
            StartService(stop);
            SetMonitorButton(false);
            return;
        }

        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu
            && CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
        {
            _pendingMonitorStart = true;
            RequestPermissions(new[] { Manifest.Permission.PostNotifications }, NotificationPermissionRequest);
            return;
        }

        StartMonitorService();
    }

    private void StartMonitorService()
    {
        var intent = new Intent(this, typeof(TempMonitorService));
        intent.SetAction(TempMonitorService.ActionStart);
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
        {
            StartForegroundService(intent);
        }
        else
        {
            StartService(intent);
        }
        SetMonitorButton(true);
    }

    private void UpdateMonitorButton()
    {
        SetMonitorButton(TempMonitorService.IsRunning);
    }

    private void SetMonitorButton(bool running)
    {
        if (_monitorButton is null)
        {
            return;
        }

        _monitorButton.Text = running ? "Monitor ON" : "Monitor";
        _monitorButton.SetTextColor(Col(running ? GoodColor : TextColor));
    }

    private View BuildTabs()
    {
        var scroll = new HorizontalScrollView(this) { HorizontalScrollBarEnabled = false };
        scroll.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Dp(4)
        };

        _tabBar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        scroll.AddView(_tabBar, new ViewGroup.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent));

        RebuildTabs();
        return scroll;
    }

    private void RebuildTabs()
    {
        _tabBar.RemoveAllViews();

        for (int index = 0; index < TabNames.Length; index++)
        {
            bool selected = index == _selectedTab;
            var button = new Button(this) { Text = TabNames[index] };
            button.SetAllCaps(false);
            button.TextSize = 12f;
            button.SetTextColor(Col(selected ? TextColor : MutedColor));
            button.SetPadding(Dp(14), Dp(8), Dp(14), Dp(8));
            button.Background = Bg(selected ? "#172554" : CardColor, 14, selected ? AccentColor : BorderColor);
            button.LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                RightMargin = Dp(8)
            };

            int tabIndex = index;
            button.Click += (_, _) =>
            {
                if (_selectedTab == tabIndex)
                {
                    return;
                }

                _selectedTab = tabIndex;
                _pcStatsWrap = null;
                _pcStatusText = null;
                if (tabIndex == 6)
                {
                    StartPcPolling();
                }
                else
                {
                    StopPcPolling();
                }
                RebuildTabs();
                Render();
            };

            _tabBar.AddView(button);
        }
    }

    private async Task RefreshAsync(bool allowRoot)
    {
        if (_refreshing || !_alive)
        {
            return;
        }

        _refreshing = true;
        RunOnUiThread(() =>
        {
            if (_snapshot is null)
            {
                _updatedText.Text = "Recopilando…";
                RenderLoading("Leyendo el sistema…");
            }
            else if (allowRoot)
            {
                _updatedText.Text = "Solicitando root…";
            }
        });

        try
        {
            var snapshot = await _probe.CollectAsync(allowRoot).ConfigureAwait(false);
            if (!_alive)
            {
                return;
            }

            RunOnUiThread(() =>
            {
                _snapshot = snapshot;
                UpdateHeader(snapshot);
                Render();
            });
        }
        catch (Exception ex)
        {
            if (_alive)
            {
                RunOnUiThread(() => ShowError(ex.Message));
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void UpdateHeader(MobileSnapshot snapshot)
    {
        _updatedText.Text = $"Actualizado {snapshot.UpdatedAt.ToLocalTime():HH:mm:ss}";

        if (snapshot.Root.Available)
        {
            _rootChip.Text = "ROOT";
            _rootChip.SetTextColor(Col(GoodColor));
            _rootChip.Background = Bg("#11251D", 99, GoodColor);
        }
        else if (snapshot.Root.Checked)
        {
            _rootChip.Text = "SIN ROOT";
            _rootChip.SetTextColor(Col(WarnColor));
            _rootChip.Background = Bg("#2A2112", 99, WarnColor);
        }
        else
        {
            _rootChip.Text = "ROOT ?";
            _rootChip.SetTextColor(Col(MutedColor));
            _rootChip.Background = Bg(CardColor, 99, BorderColor);
        }
    }

    private void StartTimer()
    {
        if (_timerRunning)
        {
            return;
        }

        _timerRunning = true;
        _tickAction ??= () =>
        {
            if (!_timerRunning || !_alive)
            {
                return;
            }

            _ = RefreshAsync(false);
            _handler.PostDelayed(_tickAction!, 5000);
        };

        _handler.PostDelayed(_tickAction, 2500);
    }

    private void StopTimer()
    {
        _timerRunning = false;
        if (_tickAction is not null)
        {
            _handler.RemoveCallbacks(_tickAction);
        }
    }

    private void Render()
    {
        if (!_alive)
        {
            return;
        }

        if (_selectedTab == 6)
        {
            if (_pcStatsWrap is null)
            {
                RenderPcTab();
            }
            return;
        }

        _content.RemoveAllViews();
        if (_snapshot is null)
        {
            AddCard(MessageCard("Esperando datos del teléfono…"));
            return;
        }

        switch (_selectedTab)
        {
            case 0: RenderHome(); break;
            case 1: RenderCpu(); break;
            case 2: RenderSensors(); break;
            case 3: RenderBattery(); break;
            case 4: RenderStorage(); break;
            case 5: RenderSystem(); break;
        }

        AddFooter();
    }

    private void RenderLoading(string message)
    {
        _content.RemoveAllViews();
        AddCard(MessageCard(message));
    }

    private void ShowError(string message)
    {
        _content.RemoveAllViews();

        var card = Card();
        card.AddView(Label("ERROR DE LECTURA"));
        card.AddView(Txt("No se pudo actualizar Turbo Android", 18f, BadColor, true));
        card.AddView(Txt(message, 12f, MutedColor));
        card.AddView(BigButton("Reintentar", (_, _) => _ = RefreshAsync(false)));
        AddCard(card);
        AddFooter();
    }

    private void RenderHome()
    {
        var snapshot = _snapshot!;

        var health = Card();
        health.AddView(Label("SALUD DEL TELÉFONO"));

        var scoreRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        scoreRow.SetGravity(GravityFlags.CenterVertical);

        var score = Txt(snapshot.Health.Score.ToString(), 48f, snapshot.Health.ColorHex, true);
        score.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            RightMargin = Dp(14)
        };

        var status = new LinearLayout(this) { Orientation = Orientation.Vertical };
        status.AddView(Txt(snapshot.Health.Status, 17f, snapshot.Health.ColorHex, true));
        status.AddView(Txt("Puntuación general", 11f, MutedColor));

        scoreRow.AddView(score);
        scoreRow.AddView(status);
        health.AddView(scoreRow);
        health.AddView(NewBar(snapshot.Health.Score, snapshot.Health.ColorHex));
        health.AddView(Txt(snapshot.Health.Summary, 12f, MutedColor));
        AddCard(health);

        if (!snapshot.Root.Available)
        {
            AddRootNotice(snapshot);
        }

        var firstRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        firstRow.AddView(QuickCard(
            "BATERÍA",
            $"{snapshot.Battery.Percent}%",
            snapshot.Battery.TempC is double batteryTemp ? $"{batteryTemp:0.0} °C" : snapshot.Battery.Status,
            BatteryColor(snapshot.Battery.Percent, snapshot.Battery.Charging),
            true));
        firstRow.AddView(QuickCard(
            "RAM",
            $"{snapshot.Memory.Percent:0}%",
            $"{FmtBytes(snapshot.Memory.UsedBytes)} de {FmtBytes(snapshot.Memory.TotalBytes)}",
            PercentColor(snapshot.Memory.Percent),
            false));
        _content.AddView(firstRow);

        var secondRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        secondRow.AddView(QuickCard(
            "ALMACENAMIENTO",
            $"{snapshot.Storage.Percent:0}%",
            $"{FmtBytes(snapshot.Storage.UsedBytes)} de {FmtBytes(snapshot.Storage.TotalBytes)}",
            PercentColor(snapshot.Storage.Percent),
            true));
        secondRow.AddView(QuickCard(
            "CPU",
            snapshot.Cpu.HasUsage ? $"{snapshot.Cpu.AverageUsage:0}%" : "—",
            snapshot.Cpu.Cores > 0 ? $"{snapshot.Cpu.Cores} núcleos" : "Leyendo…",
            AccentColor,
            false));
        _content.AddView(secondRow);

        var thermal = Card();
        thermal.AddView(Label("TEMPERATURAS"));
        if (snapshot.Thermal.Count == 0)
        {
            thermal.AddView(Txt("Sin sensores térmicos disponibles.", 13f, TextColor));
            thermal.AddView(Txt("El teléfono no expone zonas térmicas a apps sin root.", 11f, MutedColor));
        }
        else
        {
            foreach (var sensor in snapshot.Thermal.Take(4))
            {
                AddSensorRow(thermal, sensor);
            }
            if (snapshot.Thermal.Count > 4)
            {
                thermal.AddView(Txt($"Y {snapshot.Thermal.Count - 4} sensores más en la pestaña Sensores.", 11f, MutedColor));
            }
        }
        AddCard(thermal);

        if (snapshot.Alerts.Count > 0)
        {
            var alerts = Card();
            alerts.AddView(Label("AVISOS"));
            foreach (string alert in snapshot.Alerts)
            {
                var line = Txt($"• {alert}", 13f, WarnColor);
                line.SetPadding(0, Dp(2), 0, 0);
                alerts.AddView(line);
            }
            AddCard(alerts);
        }
    }

    // ---------------------------------------------------------------
    //  Pestaña PC (monitor y segunda pantalla del escritorio)
    // ---------------------------------------------------------------
    private void RenderPcTab()
    {
        _content.RemoveAllViews();
        _pcStatsWrap = null;
        _pcStatusText = null;

        var connection = Card();
        connection.AddView(Label("CONEXIÓN AL PC"));

        var modeRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        modeRow.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Dp(6)
        };

        var wifiMode = ModeButton("WiFi", _pcMode != "usb", (_, _) => SetPcMode("wifi"));
        wifiMode.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            RightMargin = Dp(8)
        };

        var usbMode = ModeButton("USB (cable)", _pcMode == "usb", (_, _) => SetPcMode("usb"));
        usbMode.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);

        modeRow.AddView(wifiMode);
        modeRow.AddView(usbMode);
        connection.AddView(modeRow);

        connection.AddView(Txt(_pcMode == "usb" ? "USB · 127.0.0.1:8138" : _pcWifiUrl, 13f, AccentColor, true));

        _pcStatusText = Txt("", 12f, MutedColor);
        connection.AddView(_pcStatusText);

        if (_pcMode == "usb")
        {
            connection.AddView(Txt("Conecta el cable USB, activa Depuración USB y abre TurboPC en la PC.", 11f, MutedColor));
        }

        var buttons = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        buttons.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Dp(8)
        };

        var connect = BigButton("Conectar", (_, _) => _ = FetchPcAsync());
        connect.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);

        buttons.AddView(connect);

        if (_pcMode != "usb")
        {
            connect.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
            {
                RightMargin = Dp(8)
            };

            var change = BigButton("Cambiar IP", (_, _) => ShowPcServerDialog());
            change.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
            buttons.AddView(change);
        }

        connection.AddView(buttons);
        AddCard(connection);

        _pcStatsWrap = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _content.AddView(_pcStatsWrap);

        FillPcStats();

        var mirror = Card();
        mirror.AddView(Label("SEGUNDA PANTALLA"));
        mirror.AddView(Txt("Mira la pantalla del PC en tiempo real.", 12f, MutedColor));
        var open = BigButton("Abrir pantalla del PC ⧉", (_, _) => OpenMirror());
        open.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Dp(8)
        };
        mirror.AddView(open);
        AddCard(mirror);

        AddFooter();
    }

    private void FillPcStats()
    {
        if (_pcStatsWrap is null)
        {
            return;
        }

        _pcStatsWrap.RemoveAllViews();
        var pc = _pcStats;
        UpdatePcStatusText();

        if (pc is null)
        {
            _pcStatsWrap.AddView(MessageCard(
                "Sin datos. Abre TurboPC en el PC y pulsa Conectar."));
            return;
        }

        double cpuUsage = pc.Cpu?.Usage ?? 0;
        double gpuLoad = pc.Gpu?.Load ?? 0;

        var quick1 = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        quick1.AddView(QuickCard(
            "CPU PC",
            pc.Cpu is null ? "—" : $"{cpuUsage:0}%",
            pc.Cpu is null ? "" : $"{pc.Cpu.Cores} núcleos / {pc.Cpu.Threads} hilos",
            PercentColor(cpuUsage),
            true));
        quick1.AddView(QuickCard(
            "GPU PC",
            pc.Gpu?.Load is null ? "—" : $"{gpuLoad:0}%",
            pc.Gpu?.Temp is double gpuTemp ? $"{gpuTemp:0} °C" : "",
            AccentColor,
            false));
        _pcStatsWrap.AddView(quick1);

        var quick2 = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        double? cpuTemp = pc.Temp?.Celsius;
        quick2.AddView(QuickCard(
            "TEMP CPU",
            cpuTemp is null ? "—" : $"{cpuTemp:0.0} °C",
            pc.Temp?.Approximate == true ? "aprox." : "",
            cpuTemp is null ? MutedColor : TempColor(cpuTemp.Value),
            true));
        double ramPercent = pc.Ram?.Percent ?? 0;
        quick2.AddView(QuickCard(
            "RAM PC",
            pc.Ram is null ? "—" : $"{ramPercent:0}%",
            pc.Ram is null ? "" : $"{pc.Ram.UsedGb:0.0} / {pc.Ram.TotalGb:0.0} GB",
            PercentColor(ramPercent),
            false));
        _pcStatsWrap.AddView(quick2);

        if (pc.Cpu is not null)
        {
            var cpuCard = Card();
            cpuCard.AddView(Label("PROCESADOR PC"));
            cpuCard.AddView(Txt(pc.Cpu.Name, 16f, TextColor, true));
            AddRow(cpuCard, "Uso", $"{cpuUsage:0}%");
            AddRow(cpuCard, "Núcleos", $"{pc.Cpu.Cores} / {pc.Cpu.Threads} hilos");
            cpuCard.AddView(NewBar((int)Math.Round(cpuUsage), PercentColor(cpuUsage)));
            _pcStatsWrap.AddView(cpuCard);
        }

        if (pc.Gpu is not null)
        {
            var gpuCard = Card();
            gpuCard.AddView(Label("GRÁFICA PC"));
            gpuCard.AddView(Txt(pc.Gpu.Name, 16f, TextColor, true));

            if (pc.Gpu.Load is double load)
            {
                AddRow(gpuCard, "Uso", $"{load:0}%");
                gpuCard.AddView(NewBar((int)Math.Round(load), AccentColor));
            }

            if (pc.Gpu.Temp is double temp)
            {
                AddRow(gpuCard, "Temperatura", $"{temp:0} °C");
            }

            if (pc.Gpu.ClockMhz is double clock)
            {
                AddRow(gpuCard, "Reloj", $"{clock:0} MHz");
            }

            if (pc.Gpu.MemoryUsedMb is double used)
            {
                AddRow(gpuCard, "VRAM",
                    pc.Gpu.MemoryTotalMb is double total
                        ? $"{used:0} / {total:0} MB"
                        : $"{used:0} MB");
            }

            _pcStatsWrap.AddView(gpuCard);
        }

        if (pc.Disks.Count > 0)
        {
            var diskCard = Card();
            diskCard.AddView(Label("DISCOS PC"));
            foreach (var disk in pc.Disks.Take(4))
            {
                AddRow(diskCard, $"{disk.Root} {disk.Label}".Trim(), $"{disk.Percent:0}%");
                diskCard.AddView(NewBar((int)Math.Round(disk.Percent), PercentColor(disk.Percent)));
                diskCard.AddView(Txt(
                    $"{disk.FreeGb:0.0} GB libres de {disk.TotalGb:0.0} GB · {disk.Format} · {disk.DriveType}",
                    10f, MutedColor));
            }
            _pcStatsWrap.AddView(diskCard);
        }

        if (pc.Processes.Count > 0)
        {
            var procCard = Card();
            procCard.AddView(Label("PROCESOS CON MÁS RAM"));
            foreach (var proc in pc.Processes.Take(6))
            {
                AddRow(procCard, proc.Name, FmtBytes(proc.MemoryBytes));
            }
            _pcStatsWrap.AddView(procCard);
        }

        if (pc.Sys is not null)
        {
            var sysCard = Card();
            sysCard.AddView(Label("SISTEMA PC"));
            AddRow(sysCard, "Windows", pc.Sys.Windows);
            AddRow(sysCard, "Placa", pc.Sys.Board);
            AddRow(sysCard, "BIOS", pc.Sys.Bios);
            AddRow(sysCard, "Encendido", pc.Sys.Uptime);
            if (pc.Sys.RefreshRate > 0)
            {
                AddRow(sysCard, "Refresco", $"{pc.Sys.RefreshRate} Hz");
            }
            _pcStatsWrap.AddView(sysCard);
        }

        if (pc.Network.Count > 0)
        {
            var netCard = Card();
            netCard.AddView(Label("RED PC"));
            foreach (var net in pc.Network.Take(3))
            {
                AddRow(netCard, net.Name, net.Ip);
            }
            _pcStatsWrap.AddView(netCard);
        }
    }

    private void UpdatePcStatusText()
    {
        if (_pcStatusText is null)
        {
            return;
        }

        if (!string.IsNullOrEmpty(_pcError))
        {
            _pcStatusText.Text = _pcMode == "usb"
                ? "Sin conexión USB · revisa el cable y la depuración"
                : "Sin conexión · " + _pcError;
            _pcStatusText.SetTextColor(Col(BadColor));
        }
        else if (_pcStats is null)
        {
            _pcStatusText.Text = "Sin conexión. Pulsa Conectar.";
            _pcStatusText.SetTextColor(Col(MutedColor));
        }
        else
        {
            _pcStatusText.Text = $"Conectado · {DateTime.Now:HH:mm:ss}";
            _pcStatusText.SetTextColor(Col(GoodColor));
        }
    }

    private void StartPcPolling()
    {
        if (_pcRunning)
        {
            return;
        }

        _pcRunning = true;
        _pcHandler ??= new Handler(Looper.MainLooper!);

        _pcLoop ??= () =>
        {
            if (!_pcRunning || !_alive || _selectedTab != 6)
            {
                return;
            }

            _ = FetchPcAsync();
            _pcHandler!.PostDelayed(_pcLoop!, 1500);
        };

        _pcHandler!.Post(_pcLoop);
    }

    private void StopPcPolling()
    {
        _pcRunning = false;
        if (_pcLoop is not null && _pcHandler is not null)
        {
            _pcHandler.RemoveCallbacks(_pcLoop);
        }
    }

    private async Task FetchPcAsync()
    {
        if (_pcFetching)
        {
            return;
        }

        _pcFetching = true;

        try
        {
            var stats = await _pcClient.GetStatsAsync(_pcUrl).ConfigureAwait(false);
            if (!_alive)
            {
                return;
            }

            RunOnUiThread(() =>
            {
                _pcStats = stats;
                _pcError = "";
                if (_selectedTab == 6)
                {
                    FillPcStats();
                }
            });
        }
        catch (Exception ex)
        {
            if (!_alive)
            {
                return;
            }

            RunOnUiThread(() =>
            {
                _pcError = ex.Message;
                if (_selectedTab == 6)
                {
                    FillPcStats();
                }
            });
        }
        finally
        {
            _pcFetching = false;
        }
    }

    private void ShowPcServerDialog()
    {
        var input = new EditText(this) { Text = _pcWifiUrl };
        input.SetSingleLine(true);
        input.SetTextColor(Col(TextColor));
        input.SetHintTextColor(Col(MutedColor));
        input.Hint = "192.168.101.83:8138";

        var container = new LinearLayout(this) { Orientation = Orientation.Vertical };
        container.SetPadding(Dp(20), Dp(8), Dp(20), 0);
        container.AddView(input);

        new AlertDialog.Builder(this)
            .SetTitle("PC por WiFi")
            .SetMessage("IP y puerto del PC con TurboPC abierto. Solo aplica al modo WiFi; el modo USB usa 127.0.0.1.")
            .SetView(container)
            .SetPositiveButton("Guardar", (_, _) =>
            {
                _pcWifiUrl = _pcClient.Normalize(input.Text);
                ApplyPcModeUrl();
                try
                {
                    var prefs = GetSharedPreferences("turbopc", FileCreationMode.Private);
                    prefs?.Edit()?.PutString("pc_url", _pcWifiUrl)?.Apply();
                }
                catch
                {
                }

                _pcStats = null;
                _pcError = "";
                _pcStatsWrap = null;
                Render();
                _ = FetchPcAsync();
            })
            .SetNegativeButton("Cancelar", (_, _) => { })
            .Show();
    }

    private void OpenMirror()
    {
        var intent = new Intent(this, typeof(MirrorActivity));
        intent.PutExtra("pc_url", _pcUrl);
        StartActivity(intent);
    }

    private void SetPcMode(string mode)
    {
        mode = mode == "usb" ? "usb" : "wifi";
        if (_pcMode == mode)
        {
            return;
        }

        _pcMode = mode;
        ApplyPcModeUrl();

        try
        {
            var prefs = GetSharedPreferences("turbopc", FileCreationMode.Private);
            prefs?.Edit()?.PutString("pc_mode", _pcMode)?.Apply();
        }
        catch
        {
        }

        _pcStats = null;
        _pcError = "";
        _pcStatsWrap = null;
        _pcStatusText = null;
        Render();
        _ = FetchPcAsync();
    }

    private void ApplyPcModeUrl()
    {
        _pcUrl = _pcMode == "usb" ? "http://127.0.0.1:8138" : _pcWifiUrl;
    }

    private Button ModeButton(string text, bool selected, EventHandler click)
    {
        var button = new Button(this) { Text = text };
        button.SetAllCaps(false);
        button.TextSize = 12f;
        button.SetTextColor(Col(selected ? TextColor : MutedColor));
        button.SetPadding(Dp(10), Dp(8), Dp(10), Dp(8));
        button.Background = Bg(selected ? "#172554" : "#1F2430", 12, selected ? AccentColor : BorderColor);
        button.Click += click;
        return button;
    }

    private void RenderCpu()
    {
        var snapshot = _snapshot!;
        var cpu = snapshot.Cpu;

        var summary = Card();
        summary.AddView(Label("PROCESADOR"));
        summary.AddView(Txt(
            !string.IsNullOrWhiteSpace(cpu.Model) ? cpu.Model : !string.IsNullOrWhiteSpace(snapshot.Device.Soc) ? snapshot.Device.Soc : "—",
            21f,
            TextColor,
            true));

        AddRow(summary, "SoC", string.IsNullOrWhiteSpace(snapshot.Device.Soc) ? "—" : snapshot.Device.Soc);
        AddRow(summary, "Hardware", string.IsNullOrWhiteSpace(snapshot.Device.Hardware) ? "—" : snapshot.Device.Hardware);
        AddRow(summary, "Arquitectura", string.IsNullOrWhiteSpace(cpu.Architecture) ? "—" : cpu.Architecture);
        AddRow(summary, "Núcleos", cpu.Cores > 0 ? cpu.Cores.ToString() : "—");
        AddRow(summary, "ABIs", string.IsNullOrWhiteSpace(snapshot.Device.Abi) ? "—" : snapshot.Device.Abi);
        AddCard(summary);

        var load = Card();
        load.AddView(Label("CARGA DE CPU"));
        var loadValue = cpu.HasUsage ? $"{cpu.AverageUsage:0}%" : "—";
        load.AddView(Txt(loadValue, 34f, AccentColor, true));
        load.AddView(NewBar((int)Math.Round(cpu.AverageUsage), AccentColor));
        load.AddView(Txt(
            cpu.HasUsage
                ? "Porcentaje medio de los núcleos desde la última lectura."
                : snapshot.Root.Available
                    ? "La carga aparecerá en la próxima actualización."
                    : "Android restringe la carga de CPU a las apps sin root.",
            11f,
            MutedColor));
        AddCard(load);

        var cores = Card();
        cores.AddView(Label("NÚCLEOS Y FRECUENCIAS"));
        foreach (var core in cpu.CoreList.OrderBy(core => core.Index))
        {
            AddCoreRow(cores, core);
        }

        if (cpu.CoreList.All(core => core.CurrentKhz <= 0))
        {
            cores.AddView(Txt("Este dispositivo no expone frecuencias cpufreq a la app. La carga y los núcleos siguen disponibles.", 11f, MutedColor));
        }
        AddCard(cores);

        var gpu = Card();
        gpu.AddView(Label("GPU"));
        var gpuStats = snapshot.Gpu;
        if (string.IsNullOrWhiteSpace(gpuStats.Model) && gpuStats.MaxKhz <= 0)
        {
            gpu.AddView(Txt("Sin datos de GPU disponibles.", 13f, TextColor));
            gpu.AddView(Txt("Este dispositivo no expone datos de GPU a la app.", 11f, MutedColor));
        }
        else
        {
            gpu.AddView(Txt(string.IsNullOrWhiteSpace(gpuStats.Model) ? "GPU" : gpuStats.Model, 18f, TextColor, true));
            AddRow(gpu, "Frecuencia", gpuStats.CurrentKhz > 0 ? FmtMhz(gpuStats.CurrentKhz) : "Inactiva");
            if (gpuStats.MaxKhz > 0)
            {
                AddRow(gpu, "Rango", $"{FmtMhz(gpuStats.MinKhz)} – {FmtMhz(gpuStats.MaxKhz)}");
            }
            if (!string.IsNullOrWhiteSpace(gpuStats.Governor))
            {
                AddRow(gpu, "Gobernador", gpuStats.Governor);
            }
            AddRow(gpu, "Carga", gpuStats.HasLoad ? $"{gpuStats.LoadPct:0}%" : "—");
            if (gpuStats.HasLoad)
            {
                gpu.AddView(NewBar((int)Math.Round(gpuStats.LoadPct), AccentColor));
            }
            if (gpuStats.TempC is double gpuTemp)
            {
                AddRow(gpu, "Temperatura", $"{gpuTemp:0.0} °C");
            }
        }
        AddCard(gpu);

        var devfreq = Card();
        devfreq.AddView(Label("FRECUENCIAS DE SISTEMA"));
        if (snapshot.GpuFrequencies.Count == 0)
        {
            devfreq.AddView(Txt("Sin datos de devfreq disponibles.", 13f, TextColor));
            devfreq.AddView(Txt("Este dispositivo no expone frecuencias de sistema a la app.", 11f, MutedColor));
        }
        else
        {
            foreach (var frequency in snapshot.GpuFrequencies.Take(10))
            {
                AddRow(devfreq, frequency.Name, frequency.CurrentHz > 0 ? FmtHz(frequency.CurrentHz) : "—");
                if (frequency.MaxHz > 0)
                {
                    var detail = Txt(
                        $"Rango {FmtHz(frequency.MinHz)} – {FmtHz(frequency.MaxHz)}" +
                        (string.IsNullOrWhiteSpace(frequency.Governor) ? "" : $" · {frequency.Governor}"),
                        10f,
                        MutedColor);
                    detail.SetPadding(0, 0, 0, Dp(4));
                    devfreq.AddView(detail);
                }
            }
        }
        AddCard(devfreq);
    }

    private void RenderSensors()
    {
        var snapshot = _snapshot!;

        foreach (var sensor in snapshot.Thermal)
        {
            var card = Card();
            var top = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            top.SetGravity(GravityFlags.CenterVertical);

            var name = Txt(sensor.Name, 14f, TextColor, true);
            name.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);

            string color = TempColor(sensor.TempC);
            var temperature = Txt($"{sensor.TempC:0.0} °C", 20f, color, true);

            top.AddView(name);
            top.AddView(temperature);
            card.AddView(top);
            card.AddView(NewBar((int)Math.Round(Math.Clamp(sensor.TempC, 0, 100)), color));
            card.AddView(Txt(
                $"{sensor.Zone} · lectura bruta {sensor.Raw}" + (sensor.Count > 1 ? $" · {sensor.Count} zonas agrupadas" : ""),
                10f,
                MutedColor));
            AddCard(card);
        }

        if (snapshot.Battery.TempC is double batteryTemp)
        {
            var battery = Card();
            battery.AddView(Label("TEMPERATURA DE BATERÍA"));
            battery.AddView(Txt($"{batteryTemp:0.0} °C", 30f, TempColor(batteryTemp), true));
            battery.AddView(NewBar((int)Math.Round(Math.Clamp(batteryTemp, 0, 100)), TempColor(batteryTemp)));
            AddCard(battery);
        }

        if (snapshot.Thermal.Count == 0)
        {
            AddRootNotice(snapshot);
        }

        var note = Card();
        note.AddView(Label("SOBRE LOS SENSORES"));
        note.AddView(Txt(
            "Los nombres y la cantidad de zonas térmicas dependen del kernel y del ROM. " +
            "Turbo Android agrupa zonas con el mismo nombre y muestra la lectura más alta.",
            11f,
            MutedColor));
        AddCard(note);
    }

    private void RenderBattery()
    {
        var snapshot = _snapshot!;
        var battery = snapshot.Battery;
        string color = BatteryColor(battery.Percent, battery.Charging);

        var hero = Card();
        hero.AddView(Label("BATERÍA"));
        hero.AddView(Txt($"{battery.Percent}%", 44f, color, true));
        hero.AddView(Txt(battery.Status, 14f, TextColor));
        hero.AddView(NewBar(battery.Percent, color));
        hero.AddView(Txt(PluggedText(battery), 11f, MutedColor));
        AddCard(hero);

        var details = Card();
        details.AddView(Label("DATOS ELÉCTRICOS"));
        AddRow(details, "Estado", string.IsNullOrWhiteSpace(battery.Status) ? "—" : battery.Status);
        AddRow(details, "Temperatura", battery.TempC is double temp ? $"{temp:0.0} °C" : "—");
        AddRow(details, "Voltaje", battery.VoltageMv is int voltage ? $"{voltage} mV" : "—");
        AddRow(details, "Corriente", battery.CurrentMa is double current ? $"{current:0} mA" : "—");
        AddRow(details, "Potencia", battery.PowerW is double power ? $"{power:0.00} W" : "—");
        AddRow(details, "Salud", string.IsNullOrWhiteSpace(battery.Health) ? "—" : battery.Health);
        AddRow(details, "Tecnología", string.IsNullOrWhiteSpace(battery.Technology) ? "—" : battery.Technology);
        AddRow(details, "Ciclos", battery.CycleCount is int cycles ? cycles.ToString() : "—");
        AddRow(details, "Carga actual", battery.ChargeCounterUah is long counter ? $"{counter / 1000.0:0} mAh" : "—");
        AddRow(details, "Carga máxima", battery.ChargeFullUah is long full ? $"{full / 1000.0:0} mAh" : "—");
        AddCard(details);

        var actions = Card();
        actions.AddView(Label("ACCIONES"));
        actions.AddView(BigButton("Ahorro de batería", (_, _) =>
            OpenSettings("android.settings.BATTERY_OPTIMIZATION_SETTINGS", 23)));
        AddCard(actions);
    }

    private void RenderStorage()
    {
        var snapshot = _snapshot!;
        var storage = snapshot.Storage;
        string color = PercentColor(storage.Percent);

        var hero = Card();
        hero.AddView(Label("ALMACENAMIENTO INTERNO"));
        hero.AddView(Txt($"{storage.Percent:0}%", 38f, color, true));
        hero.AddView(NewBar((int)Math.Round(storage.Percent), color));
        hero.AddView(Txt($"{FmtBytes(storage.UsedBytes)} usados de {FmtBytes(storage.TotalBytes)}", 13f, TextColor));
        hero.AddView(Txt($"Libre: {FmtBytes(storage.AvailableBytes)}", 12f, MutedColor));
        AddCard(hero);

        if (snapshot.Mounts.Count > 0)
        {
            var mounts = Card();
            mounts.AddView(Label("PARTICIONES"));
            foreach (var mount in snapshot.Mounts.Take(10))
            {
                var row = new LinearLayout(this) { Orientation = Orientation.Vertical };
                row.SetPadding(0, Dp(6), 0, Dp(2));

                var top = new LinearLayout(this) { Orientation = Orientation.Horizontal };
                var mountName = Txt(mount.MountPoint, 13f, TextColor, true);
                mountName.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
                top.AddView(mountName);
                top.AddView(Txt($"{mount.Percent:0}%", 13f, PercentColor(mount.Percent), true));
                row.AddView(top);

                row.AddView(Txt(
                    $"{FmtBytes(mount.UsedBytes)} de {FmtBytes(mount.TotalBytes)} · {mount.FileSystem}",
                    10f,
                    MutedColor));
                mounts.AddView(row);
            }
            AddCard(mounts);
        }

        var actions = Card();
        actions.AddView(Label("ACCIONES"));
        actions.AddView(BigButton($"Limpiar caché de Turbo Android ({FmtBytes(storage.CacheBytes)})", OnClearCache));
        actions.AddView(BigButton("Ajustes de almacenamiento", (_, _) =>
            OpenSettings(Settings.ActionInternalStorageSettings, 11)));
        AddCard(actions);

        var note = Card();
        note.AddView(Txt(
            "Android no permite borrar la caché de otras aplicaciones sin privilegios especiales. " +
            "Turbo Android solo limpia su propia caché.",
            11f,
            MutedColor));
        AddCard(note);
    }

    private void RenderSystem()
    {
        var snapshot = _snapshot!;
        var device = snapshot.Device;

        var deviceCard = Card();
        deviceCard.AddView(Label("DISPOSITIVO"));
        AddRow(deviceCard, "Fabricante", device.Manufacturer);
        AddRow(deviceCard, "Marca", device.Brand);
        AddRow(deviceCard, "Modelo", device.Model);
        AddRow(deviceCard, "Dispositivo", device.Device);
        AddRow(deviceCard, "Producto", device.Product);
        AddRow(deviceCard, "Placa", device.Board);
        AddRow(deviceCard, "Hardware", device.Hardware);
        AddRow(deviceCard, "SoC", string.IsNullOrWhiteSpace(device.Soc) ? "—" : device.Soc);
        AddRow(deviceCard, "ABIs", device.Abi);
        AddCard(deviceCard);

        var system = Card();
        system.AddView(Label("SISTEMA"));
        AddRow(system, "Android", device.AndroidRelease);
        AddRow(system, "API", device.Api > 0 ? device.Api.ToString() : "—");
        AddRow(system, "Kernel", string.IsNullOrWhiteSpace(device.Kernel) ? "—" : device.Kernel);
        AddRow(system, "Build", device.BuildId);
        AddRow(system, "Parche de seguridad", string.IsNullOrWhiteSpace(device.SecurityPatch) ? "—" : device.SecurityPatch);
        AddRow(system, "SELinux", string.IsNullOrWhiteSpace(device.Selinux) ? "—" : device.Selinux);
        AddRow(system, "Encendido", FmtUptime(device.UptimeMs));
        AddRow(system, "Red", snapshot.Network.Type);
        AddRow(system, "IP local", snapshot.Network.IpAddress);
        AddCard(system);

        var root = Card();
        root.AddView(Label("ROOT"));
        root.AddView(Txt(
            snapshot.Root.Available ? "Root activo" : snapshot.Root.Message,
            16f,
            snapshot.Root.Available ? GoodColor : WarnColor,
            true));
        root.AddView(Txt(
            snapshot.Root.Available
                ? "Turbo Android puede leer sensores, frecuencias y particiones del kernel."
                : "Sin root se muestran los datos públicos de Android y la app sigue funcionando.",
            11f,
            MutedColor));

        if (!snapshot.Root.Available)
        {
            root.AddView(BigButton("Solicitar root de nuevo", (_, _) => RetryRoot()));
        }
        AddCard(root);

        var actions = Card();
        actions.AddView(Label("ACCIONES"));
        actions.AddView(BigButton("Información de la app", OnAppInfo));
        actions.AddView(BigButton("Ahorro de batería", (_, _) =>
            OpenSettings("android.settings.BATTERY_OPTIMIZATION_SETTINGS", 23)));
        AddCard(actions);

        var footer = Card();
        footer.AddView(Txt(
            "Turbo Android 1.0 · Las lecturas dependen del kernel, del ROM y del permiso de root. " +
            "No se modifican frecuencias, voltajes ni parámetros del sistema.",
            11f,
            MutedColor));
        AddCard(footer);
    }

    private void AddRootNotice(MobileSnapshot snapshot)
    {
        var card = Card();
        card.AddView(Label("PERMISO ROOT"));
        card.AddView(Txt(
            snapshot.Root.Available ? "Root activo" : snapshot.Root.Message,
            16f,
            snapshot.Root.Available ? GoodColor : WarnColor,
            true));
        card.AddView(Txt(
            snapshot.Root.Available
                ? "Los sensores avanzados están disponibles."
                : "Root permite leer sensores restringidos por Android y todas las particiones. Los datos públicos siguen disponibles sin root.",
            11f,
            MutedColor));

        if (!snapshot.Root.Available)
        {
            card.AddView(BigButton("Solicitar root", (_, _) => RetryRoot()));
        }
        AddCard(card);
    }

    private void AddCoreRow(LinearLayout parent, CoreStats core)
    {
        string color = PercentColor(core.UsagePct);
        var wrap = new LinearLayout(this) { Orientation = Orientation.Vertical };
        wrap.SetPadding(0, Dp(7), 0, Dp(3));

        var top = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        var name = Txt(core.Name, 13f, TextColor, true);
        name.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
        top.AddView(name);
        top.AddView(Txt(core.HasUsage ? $"{core.UsagePct:0}%" : "—", 13f, color, true));
        wrap.AddView(top);

        string frequency = core.CurrentKhz > 0 ? FmtMhz(core.CurrentKhz) : "Frecuencia no disponible";
        string range = core.MaxKhz > 0 ? $" · {FmtMhz(core.MinKhz)}–{FmtMhz(core.MaxKhz)}" : "";
        string governor = string.IsNullOrWhiteSpace(core.Governor) ? "" : $" · {core.Governor}";
        wrap.AddView(Txt(frequency + range + governor, 10f, MutedColor));
        wrap.AddView(NewBar((int)Math.Round(core.UsagePct), color));
        parent.AddView(wrap);
    }

    private void AddSensorRow(LinearLayout parent, ThermalSensor sensor)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetPadding(0, Dp(3), 0, 0);

        var name = Txt(sensor.Name, 12f, TextColor);
        name.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
        row.AddView(name);
        row.AddView(Txt($"{sensor.TempC:0.0} °C", 14f, TempColor(sensor.TempC), true));
        parent.AddView(row);
    }

    private LinearLayout QuickCard(string title, string value, string detail, string color, bool left)
    {
        var card = Card(false);
        card.LayoutParameters = new LinearLayout.LayoutParams(
            0,
            ViewGroup.LayoutParams.WrapContent,
            1f)
        {
            RightMargin = left ? Dp(6) : 0,
            LeftMargin = left ? 0 : Dp(6),
            BottomMargin = Dp(12)
        };

        card.AddView(Label(title));
        card.AddView(Txt(value, 22f, color, true));
        card.AddView(Txt(detail, 10f, MutedColor));
        return card;
    }

    private LinearLayout MessageCard(string message)
    {
        var card = Card();
        card.AddView(Txt(message, 14f, TextColor));
        return card;
    }

    private void AddRow(LinearLayout parent, string label, string value)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetPadding(0, Dp(5), 0, 0);

        var labelView = Txt(label, 12f, MutedColor);
        labelView.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);

        var valueView = Txt(string.IsNullOrWhiteSpace(value) ? "—" : value, 12f, TextColor, true);
        valueView.Gravity = GravityFlags.End;
        valueView.SetSingleLine(false);

        row.AddView(labelView);
        row.AddView(valueView);
        parent.AddView(row);
    }

    private void AddCard(LinearLayout card)
    {
        _content.AddView(card);
    }

    private TextView Label(string text)
    {
        return Txt(text, 11f, MutedColor, true);
    }

    private TextView Txt(string text, float sizeSp, string color, bool bold = false)
    {
        var view = new TextView(this) { Text = text, TextSize = sizeSp };
        view.SetTextColor(Col(color));
        if (bold)
        {
            view.SetTypeface(Typeface.Default, TypefaceStyle.Bold);
        }
        return view;
    }

    private TextView Chip(string text, string color, string fill)
    {
        var chip = Txt(text, 10f, color, true);
        chip.SetPadding(Dp(9), Dp(4), Dp(9), Dp(4));
        chip.Background = Bg(fill, 99, color);
        return chip;
    }

    private LinearLayout Card(bool withMargin = true)
    {
        var card = new LinearLayout(this) { Orientation = Orientation.Vertical };
        card.SetPadding(Dp(16), Dp(14), Dp(16), Dp(14));
        card.Background = Bg(CardColor, 18, BorderColor);

        var parameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent);
        if (withMargin)
        {
            parameters.BottomMargin = Dp(12);
        }
        card.LayoutParameters = parameters;
        return card;
    }

    private ProgressBar NewBar(int percent, string color)
    {
        var bar = new ProgressBar(this, null, Android.Resource.Attribute.ProgressBarStyleHorizontal)
        {
            Max = 100,
            Progress = Math.Clamp(percent, 0, 100)
        };
        bar.ProgressTintList = ColorStateList.ValueOf(Col(color));
        bar.ProgressBackgroundTintList = ColorStateList.ValueOf(Col("#262B36"));

        var parameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(8));
        parameters.TopMargin = Dp(8);
        parameters.BottomMargin = Dp(8);
        bar.LayoutParameters = parameters;
        return bar;
    }

    private Button SmallButton(string text)
    {
        var button = new Button(this) { Text = text };
        button.SetAllCaps(false);
        button.SetTextColor(Col(TextColor));
        button.TextSize = 12f;
        button.SetPadding(Dp(12), Dp(6), Dp(12), Dp(6));
        button.Background = Bg("#1F2430", 12, BorderColor);
        return button;
    }

    private Button BigButton(string text, EventHandler click)
    {
        var button = new Button(this) { Text = text };
        button.SetAllCaps(false);
        button.SetTextColor(Col(TextColor));
        button.TextSize = 14f;
        button.Gravity = GravityFlags.CenterVertical;
        button.SetPadding(Dp(14), Dp(12), Dp(14), Dp(12));
        button.Background = Bg("#1F2430", 14, BorderColor);

        var parameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Dp(8)
        };
        button.LayoutParameters = parameters;
        button.Click += click;
        return button;
    }

    private void AddFooter()
    {
        var note = Txt("Actualización cada 5 segundos. Usa Monitor para seguir la temperatura en segundo plano.", 10f, MutedColor);
        note.SetPadding(0, Dp(6), 0, 0);
        _content.AddView(note);
    }

    private void OnClearCache(object? sender, EventArgs e)
    {
        long before = DirSize(CacheDir?.AbsolutePath) + DirSize(ExternalCacheDir?.AbsolutePath);
        ClearDir(CacheDir?.AbsolutePath);
        ClearDir(ExternalCacheDir?.AbsolutePath);
        long after = DirSize(CacheDir?.AbsolutePath) + DirSize(ExternalCacheDir?.AbsolutePath);
        long freed = Math.Max(0, before - after);

        Toast.MakeText(this, $"Caché liberada: {FmtBytes(freed)}", ToastLength.Long)?.Show();
        _ = RefreshAsync(false);
    }

    private void OnAppInfo(object? sender, EventArgs e)
    {
        try
        {
            var intent = new Intent(
                Settings.ActionApplicationDetailsSettings,
                Android.Net.Uri.Parse("package:" + PackageName)!);
            StartActivity(intent);
        }
        catch
        {
            Toast.MakeText(this, "No se pudo abrir la información de la app", ToastLength.Short)?.Show();
        }
    }

    private void OpenSettings(string action, int minimumApi)
    {
        if ((int)Build.VERSION.SdkInt < minimumApi)
        {
            Toast.MakeText(this, "No disponible en esta versión de Android", ToastLength.Short)?.Show();
            return;
        }

        try
        {
            StartActivity(new Intent(action));
        }
        catch
        {
            Toast.MakeText(this, "No se pudo abrir el ajuste", ToastLength.Short)?.Show();
        }
    }

    private void RetryRoot()
    {
        _probe.ResetRoot();
        _ = RefreshAsync(true);
    }

    private int Dp(float value) => (int)(value * (Resources?.DisplayMetrics?.Density ?? 1f) + 0.5f);

    private static Color Col(string hex) => Color.ParseColor(hex);

    private Drawable Bg(string fill, float radiusDp, string? stroke = null)
    {
        var drawable = new GradientDrawable();
        drawable.SetColor(Col(fill));
        drawable.SetCornerRadius(Dp(radiusDp));
        if (!string.IsNullOrEmpty(stroke))
        {
            drawable.SetStroke(Dp(1), Col(stroke!));
        }
        return drawable;
    }

    private static string PercentColor(double percent)
    {
        return percent > 90 ? BadColor : percent > 75 ? WarnColor : GoodColor;
    }

    private static string BatteryColor(int percent, bool charging)
    {
        if (charging)
        {
            return GoodColor;
        }
        return percent < 20 ? BadColor : percent < 50 ? WarnColor : GoodColor;
    }

    private static string TempColor(double temp)
    {
        return temp > 65 ? BadColor : temp > 45 ? WarnColor : GoodColor;
    }

    private static string PluggedText(BatteryStats battery)
    {
        if (battery.PluggedWireless) return "Carga inalámbrica";
        if (battery.PluggedAc) return "Conectado a corriente";
        if (battery.PluggedUsb) return "Conectado por USB";
        return battery.Charging ? "Cargando" : "Sin cargador";
    }

    private static string FmtMhz(long khz)
    {
        return khz >= 1000000 ? $"{khz / 1000000.0:0.0} GHz" : $"{khz / 1000.0:0} MHz";
    }

    private static string FmtHz(long hz)
    {
        return hz >= 1000000000 ? $"{hz / 1000000000.0:0.0} GHz" : $"{hz / 1000000.0:0} MHz";
    }

    private static string FmtBytes(long bytes)
    {
        if (bytes >= 1024L * 1024L * 1024L) return $"{bytes / 1073741824.0:0.0} GB";
        if (bytes >= 1024L * 1024L) return $"{bytes / 1048576.0:0} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:0} KB";
        return $"{bytes} B";
    }

    private static string FmtUptime(long milliseconds)
    {
        var time = TimeSpan.FromMilliseconds(milliseconds);
        if (time.TotalDays >= 1) return $"{(int)time.TotalDays} d {time.Hours} h {time.Minutes} min";
        if (time.TotalHours >= 1) return $"{time.Hours} h {time.Minutes} min";
        return $"{time.Minutes} min";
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

    private static void ClearDir(string? path)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            return;
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
        {
            try
            {
                if (Directory.Exists(entry))
                {
                    Directory.Delete(entry, true);
                }
                else
                {
                    File.Delete(entry);
                }
            }
            catch
            {
            }
        }
    }
}
