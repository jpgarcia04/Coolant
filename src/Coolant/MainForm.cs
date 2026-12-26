using System.Diagnostics;
using System.Drawing.Drawing2D;
using Coolant.Hardware;
using Coolant.Platform;
using Coolant.UI;

namespace Coolant;

/// <summary>
/// Ventana: Inicio (medidores CPU/GPU, gota con la RAM y módulos de perfil, ventiladores, batería y protección),
/// Ventiladores (velocidad manual y curvas) y el panel de supervisión. Dibujada a mano con GDI+ (diseño en
/// docs/diseno.md). Solo interfaz: las acciones salen por eventos y las aplica TrayContext. No hace consultas WMI:
/// pinta lo que le pasa TrayContext, más uso de CPU/GPU y RAM que lee de Windows (Platform/SystemStats).
/// Al ocultarse suelta los mapas de bits y para las animaciones.
/// </summary>
internal sealed class MainForm : Form
{
    private static readonly (PerformanceProfile Profile, string Name)[] AllProfiles =
    [
        (PerformanceProfile.Eco, "Eco"),
        (PerformanceProfile.Quiet, "Silencioso"),
        (PerformanceProfile.Balanced, "Equilibrado"),
        (PerformanceProfile.Performance, "Rendimiento"),
        (PerformanceProfile.Turbo, "Turbo"),
    ];

    private enum Page { Home, Fans, History, Processes, Settings }

    private readonly (PerformanceProfile Profile, string Name)[] _profiles;
    private readonly List<CurveSet> _curves;
    // Editor de curvas: qué curva se edita (CPU o GPU) y, mientras se arrastra un punto, el borrador de la personalizada.
    private bool _editGpu;
    private List<(int Temp, int Percent)>? _draftCpu, _draftGpu;
    private int _dragIndex = -1;
    private PointF _dragOrigin;
    private readonly bool _batterySupported;
    private readonly HomeState _home = new();
    private readonly HeroView _hero;
    private readonly DrawnPanel _bar, _rail, _modules, _appsCard, _fansPage, _alert, _historyPanel, _processesPanel, _settingsPanel;
    private int _appsRows; // filas de la tarjeta «Apps» del Inicio (0 = no cabe: ventana baja)
    // Historial (caja negra): los datos solo se leen al abrir la pestaña y se sueltan al salir de ella.
    private readonly HistoryPage _history;
    private readonly ProcessesPage _processes;

    /// <summary>Pestaña Ajustes (preferencias y «Acerca de»). TrayContext le pone el estado y escucha sus eventos.</summary>
    internal SettingsPage Settings { get; }
    // Por debajo de este ancho (px lógicos) el panel de supervisión se oculta: lo que muestra ya está en el Inicio,
    // y así caben los medidores y los módulos (monitor vertical). El aviso del EC va en una franja aparte.
    private const int RailMinWidth = 1300;
    private readonly Panel _homePage;
    // 15 ms ≈ 60 fps (como la animación de arranque, medida a 60 fps); con batería, 33 ms (~30 fps: la mitad de CPU,
    // ~1,2 % frente a ~2,5 % medido). El movimiento va por tiempo (dt), no por fotograma, así que solo cambia la suavidad.
    private const int FrameMs = 15, BatteryFrameMs = 33;
    private readonly System.Windows.Forms.Timer _frames = new() { Interval = FrameMs };
    private readonly System.Windows.Forms.Timer _speedDebounce = new() { Interval = 300 };
    // Uso de CPU/GPU y RAM una vez por segundo, como el Administrador de tareas (solo Windows, sin WMI). Las
    // temperaturas y RPM siguen llegando cada 2 s de TrayContext: el firmware no se consulta más.
    private readonly System.Windows.Forms.Timer _statsTick = new() { Interval = 1000 };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Queue<double> _cpuHist = new(), _gpuHist = new();
    private const int HistoryLength = 60; // 2 min a una lectura cada 2 s
    private double _lastFrame;
    private SystemStats? _stats;
    private Page _page = Page.Home;

    private SensorSnapshot? _s;
    private PerformanceProfile? _profile;
    private FanUiMode _fanMode = FanUiMode.Auto;
    private int _manualPercent = 60;
    private string? _curveName;
    private string _curveInfo = "";
    private bool _curvePaused; // la curva está elegida, pero ahora manda el firmware
    private string? _noData;   // por qué no hay lecturas (null = las hay, o faltan sin motivo que contar)
    private bool? _limit80;
    private TimeSpan _startup;
    private string _selfText = "";
    private string? _ecWarning;
    private (string Profile, string Reason)? _suggestion;

    public event Action<PerformanceProfile>? ProfileRequested;
    public event Action<bool, int>? FanRequested; // (manual, porcentaje)
    public event Action<string>? CurveRequested; // nombre de la curva
    public event Action<CurveSet>? CurveEdited; // curva personalizada, al soltar un punto del editor
    public event Action<bool>? BatteryLimitRequested; // true = límite 80 %
    public event Action? SuggestionApplied;   // sugerencia de perfil: aplicar (lo decide el usuario)
    public event Action? SuggestionDismissed; // sugerencia de perfil: esconder un rato
    public event Action? HistoryExportRequested; // Historial: exportar a CSV
    public event Action? SettingsOpened; // se ve la pestaña Ajustes (para consultar la tarea de inicio con Windows)

    // Hidden: propiedades de código, no del diseñador de WinForms (que esta ventana dibujada a mano no usa). Desde .NET 9
    // el analizador WFO1000 exige decirlo.

    /// <summary>De dónde lee la pestaña Historial (la caja negra de TrayContext). Sin ella, la pestaña no aparece.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public HistoryPage.BlackBoxReader? HistorySource { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AllowClose { get; set; }

    private int ReadHistory(ref Coolant.History.BlackBoxRecord[]? buffer) => HistorySource?.Invoke(ref buffer) ?? 0;

    public MainForm(byte supportedProfiles, bool batterySupported, IReadOnlyList<CurveSet> curves)
    {
        _profiles = AllProfiles.Where(p => (supportedProfiles & (1 << (int)p.Profile)) != 0).ToArray();
        _curves = curves.ToList();
        _batterySupported = batterySupported;
        _curveName = curves.FirstOrDefault(c => c.Name == "Equilibrada")?.Name ?? curves.FirstOrDefault()?.Name;

        Text = "Coolant";
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Gfx.Bg;
        Gfx.K = DeviceDpi / 96f;
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        int P(int v) => (int)(v * Gfx.K);
        ClientSize = new Size(Math.Min(P(1380), area.Width - 40), Math.Min(P(860), area.Height - 60));
        // Mínimo pensado para un monitor vertical de 1080 px (sin el panel de supervisión).
        MinimumSize = new Size(Math.Min(P(860), area.Width), Math.Min(P(600), area.Height));

        _bar = new DrawnPanel(DrawBar) { Dock = DockStyle.Top, Height = P(56) };
        _rail = new DrawnPanel(DrawRail) { Dock = DockStyle.Right, Width = P(296) };
        _alert = new DrawnPanel(DrawAlert) { Dock = DockStyle.Top, Height = P(52), Visible = false };
        _modules = new DrawnPanel(DrawModules) { Dock = DockStyle.Bottom, Height = P(214) };
        _hero = new HeroView(_home) { Dock = DockStyle.Fill };
        _homePage = new Panel { Dock = DockStyle.Fill, BackColor = Gfx.Bg };
        _appsCard = new DrawnPanel((g, r, p) => _processes!.DrawCard(g, r, p, _appsRows)) { Dock = DockStyle.Bottom, Visible = false };
        _homePage.Controls.Add(_hero);
        _homePage.Controls.Add(_modules);
        _homePage.Controls.Add(_appsCard); // debajo de los módulos, solo si la ventana es alta (monitor vertical)

        _fansPage = new DrawnPanel(DrawFansPage) { Dock = DockStyle.Fill, Visible = false };
        _historyPanel = new DrawnPanel((g, r, p) => _history!.Draw(g, r, p)) { Dock = DockStyle.Fill, Visible = false };
        _history = new HistoryPage(ReadHistory, _historyPanel.Invalidate, () => HistoryExportRequested?.Invoke());
        _processesPanel = new DrawnPanel((g, r, p) => _processes!.Draw(g, r, p)) { Dock = DockStyle.Fill, Visible = false };
        _processes = new ProcessesPage(() => { _processesPanel.Invalidate(); if (_appsCard.Visible) _appsCard.Invalidate(); });
        _homePage.Resize += (_, _) => LayoutAppsCard();
        _modules.Resize += (_, _) => LayoutAppsCard();
        _settingsPanel = new DrawnPanel((g, r, p) => Settings!.Draw(g, r, p)) { Dock = DockStyle.Fill, Visible = false };
        Settings = new SettingsPage(_settingsPanel.Invalidate);
        _settingsPanel.Wheel = Settings.Wheel;
        Controls.Add(_homePage);
        Controls.Add(_fansPage);
        Controls.Add(_historyPanel);
        Controls.Add(_processesPanel);
        Controls.Add(_settingsPanel);
        Controls.Add(_rail);
        Controls.Add(_alert); // bajo la barra, a todo lo ancho
        Controls.Add(_bar);
        _rail.Visible = ClientSize.Width / Gfx.K >= RailMinWidth;

        _frames.Tick += (_, _) =>
        {
            double now = _clock.Elapsed.TotalSeconds, raw = now - _lastFrame, dt = Math.Min(.1, raw);
            _lastFrame = now;
            // Fluidez, para coolant.log: un hueco de 3 fotogramas seguidos perdidos (50 ms a 60 fps, 104 ms a 30) es un tirón.
            _frameCount++;
            if (raw > (_frames.Interval * 3 + 5) / 1000.0) _slowFrames++;
            _worstFrame = Math.Max(_worstFrame, raw);
            _hero.Animate(dt);
        };
        _speedDebounce.Tick += (_, _) =>
        {
            _speedDebounce.Stop();
            if (_fanMode == FanUiMode.Manual) FanRequested?.Invoke(true, _manualPercent);
        };
        _statsTick.Tick += (_, _) =>
        {
            SampleStats();
            int fi = FrameInterval(); // al enchufar o desenchufar
            if (_frames.Interval != fi) _frames.Interval = fi;
        };
        VisibleChanged += (_, _) => OnVisibilityChanged();
        Resize += (_, _) =>
        {
            bool rail = ClientSize.Width / Gfx.K >= RailMinWidth;
            if (_rail.Visible != rail) { _rail.Visible = rail; _bar.Invalidate(); }
            // Minimizada no se anima nada.
            if (WindowState == FormWindowState.Minimized) _frames.Stop();
            else if (Visible && _page == Page.Home && !_frames.Enabled) StartFrames();
            SyncProcesses();
        };
    }

    // ── Estado que llega de TrayContext ───────────────────────────────────────────

    /// <summary>Tiempo de arranque hasta la ventana. No se llama al arrancar en la bandeja con Windows (ahí incluye la espera a WMI).</summary>
    public void SetStartupTime(TimeSpan t) => Settings.Startup = _startup = t;

    /// <summary>Refleja el estado manual/auto sin disparar eventos (por ejemplo, tras una vuelta a auto por temperatura).</summary>
    public void SetFanManualUi(bool manual) => SetFanModeUi(manual ? FanUiMode.Manual : FanUiMode.Auto);

    public void SetFanModeUi(FanUiMode mode)
    {
        _fanMode = mode;
        if (mode != FanUiMode.Curve) (_curveInfo, _curvePaused) = ("", false);
        InvalidateControls();
    }

    /// <summary>Velocidad manual recordada (settings.json), sin aplicar nada.</summary>
    public void SetManualPercent(int percent)
    {
        _manualPercent = Math.Clamp(percent, AcerWmi.MinManualFanPercent, 100);
        InvalidateControls();
    }

    /// <summary>Curva seleccionada (recordada o recuperada), sin aplicar nada. Se ignora si no existe.</summary>
    public void SetCurveName(string name)
    {
        if (_curves.All(c => c.Name != name)) return;
        _curveName = name;
        InvalidateControls();
    }

    public void SetCurveInfo(string text, bool paused)
    {
        (_curveInfo, _curvePaused) = (text, paused);
        InvalidateControls();
    }

    /// <summary>Aviso fijo de EC colgado en el panel de supervisión (null lo quita).</summary>
    public void SetEcWarning(string? text)
    {
        _ecWarning = text;
        RefreshAlert();
    }

    private void RefreshAlert()
    {
        _alert.Visible = (_ecWarning ?? _noData) is not null;
        _alert.Invalidate();
    }

    /// <summary>
    /// No hay lecturas (el firmware falla o no contesta, NitroSense está abierto...): se borran las últimas, para no
    /// enseñarlas como si fueran de ahora, y se dice por qué. La siguiente lectura buena lo quita.
    /// </summary>
    /// <param name="reason">Texto de la franja de aviso; null = solo borrar (al dormir).</param>
    public void ClearSensors(string? reason)
    {
        if (_s is null && _noData == reason) return;
        _s = null;
        _profile = null;
        (_home.CpuTemp, _home.GpuTemp, _home.GpuAsleep) = (null, null, false);
        (_home.CpuRpm, _home.GpuRpm) = (0, 0);
        _noData = reason;
        RefreshAlert();
        _hero.DataChanged();
        _rail.Invalidate();
        InvalidateControls();
    }

    /// <summary>Sugerencia de perfil discreta bajo los botones de Perfil (null la quita).</summary>
    public void SetSuggestion((string Profile, string Reason)? suggestion)
    {
        if (_suggestion == suggestion) return;
        _suggestion = suggestion;
        InvalidateControls();
    }

    public void SetBatteryLimitUi(bool? limit80)
    {
        if (limit80 is null) return;
        _limit80 = limit80;
        InvalidateControls();
    }

    public void UpdateSensors(SensorSnapshot s)
    {
        _s = s;
        if (_noData is not null) { _noData = null; RefreshAlert(); }
        _profile = s.Profile ?? _profile;
        if (_stats is null) SampleStats(); // la primera vez; después va con su propio temporizador de 1 s

        _home.CpuTemp = s.CpuTemp;
        // Con la NVIDIA apagada (Optimus), el firmware da 0 °C: no es una temperatura, es "en reposo".
        _home.GpuAsleep = s.GpuTemp == 0;
        _home.GpuTemp = _home.GpuAsleep ? null : s.GpuTemp;
        _home.CpuRpm = s.CpuFanRpm ?? 0;
        _home.GpuRpm = s.GpuFanRpm ?? 0;

        if (s.CpuTemp is int ct) Push(_cpuHist, ct);
        if (s.GpuTemp is int gt and > 0) Push(_gpuHist, gt); // sin los 0 del reposo, que no son temperatura

        using var me = Process.GetCurrentProcess();
        Settings.MemoryMb = me.PrivateMemorySize64 / (1024 * 1024);
        _selfText = $"Coolant: {Settings.MemoryMb} MB" +
                    (_startup > TimeSpan.Zero ? $" · arranque {_startup.TotalMilliseconds:F0} ms" : "");

        _hero.DataChanged();
        _rail.Invalidate();
        InvalidateControls();
        if (_page == Page.History && WindowState != FormWindowState.Minimized) _history.Tick();
        if (_page == Page.Settings) _settingsPanel.Invalidate(); // la memoria de «Acerca de»
    }

    /// <summary>Uso de CPU/GPU y RAM de Windows, cada segundo con la ventana visible.</summary>
    private void SampleStats()
    {
        if (!Visible) return;
        _stats ??= new SystemStats();
        _stats.PerProcessGpu = _processes.Open;
        _stats.Sample();
        _home.CpuUse = _stats.CpuUse;
        _home.GpuUse = _stats.GpuUse;
        _home.Ram = _stats.RamUse;
        _home.RamUsedGb = _stats.RamUsedGb;
        _home.RamTotalGb = _stats.RamTotalGb;
        if (_page == Page.Home) _hero.DataChanged();
        if (_rail.Visible) _rail.Invalidate();
        if ((_page == Page.Processes || _page == Page.Home && _appsCard.Visible) && WindowState != FormWindowState.Minimized)
        {
            _processes.CpuTemp = _home.CpuTemp;
            _processes.GpuTemp = _home.GpuTemp;
            _processes.CpuTotal = _stats.CpuUse;
            _processes.GpuTotal = _stats.GpuUse;
            _processes.RamUsedGb = _stats.RamUsedGb;
            _processes.RamTotalGb = _stats.RamTotalGb;
            _processes.Tick(_stats.GpuByPid, _stats.DedicatedGpuByPid);
        }
    }

    /// <summary>
    /// Tarjeta «Apps» del Inicio: sale si, con los medidores en su tamaño cómodo, sobra alto para al menos 4 filas
    /// (hasta 8). En la ventana de siempre (baja) no sale y no se lee nada.
    /// </summary>
    private void LayoutAppsCard()
    {
        const float HeroMin = 450; // por debajo, los medidores se encogen
        float avail = _homePage.Height / Gfx.K - _modules.Height / Gfx.K - HeroMin;
        int rows = Math.Min(8, (int)((avail - ProcessesPage.CardHeight(0)) / ProcessesPage.CardRowHeight));
        bool show = rows >= 4;
        _appsRows = show ? rows : 0;
        int h = show ? (int)Math.Ceiling(ProcessesPage.CardHeight(rows) * Gfx.K) : 0;
        if (show && _appsCard.Height != h) _appsCard.Height = h;
        if (_appsCard.Visible != show)
        {
            _appsCard.Visible = show;
            SyncProcesses();
        }
    }

    /// <summary>
    /// Los procesos solo se leen con la pestaña Procesos visible, o con el Inicio visible y su tarjeta a la vista (y la
    /// ventana sin minimizar); si no, se suelta todo.
    /// </summary>
    private void SyncProcesses()
    {
        bool want = Visible && WindowState != FormWindowState.Minimized
                    && (_page == Page.Processes || _page == Page.Home && _appsCard.Visible);
        if (_stats is not null) _stats.PerProcessGpu = want;
        if (want) _processes.Load(); else _processes.Release();
    }

    /// <summary>Resumen de la pestaña Procesos para coolant.log (null si no se abrió).</summary>
    public string? TakeProcessStats() => _processes.TakeStats();

    private static void Push(Queue<double> q, double v)
    {
        if (q.Count == 0) for (int i = 0; i < HistoryLength - 1; i++) q.Enqueue(v); // llena: la gráfica ocupa todo el ancho
        q.Enqueue(v);
        while (q.Count > HistoryLength) q.Dequeue();
    }

    private void InvalidateControls()
    {
        if (_page == Page.Home) _modules.Invalidate();
        else if (_page == Page.Fans) _fansPage.Invalidate();
    }

    private void OnVisibilityChanged()
    {
        if (Visible)
        {
            if (_page == Page.Home) StartFrames();
            if (_page == Page.History && !_history.Loaded) _history.Load();
            if (_page == Page.Settings) SettingsOpened?.Invoke();
            _statsTick.Start();
            SyncProcesses();
            return;
        }
        // Oculta: nada se anima, se sueltan los mapas de bits y los contadores de la GPU.
        _frames.Stop();
        _statsTick.Stop();
        _hero.ReleaseCaches();
        _history.Release();
        SyncProcesses();
        _stats?.Dispose();
        _stats = null;
        _cpuHist.Clear();
        _gpuHist.Clear();
    }

    private static int FrameInterval() =>
        SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline ? BatteryFrameMs : FrameMs;

    private void StartFrames()
    {
        _frames.Interval = FrameInterval();
        _lastFrame = _clock.Elapsed.TotalSeconds;
        _frames.Start();
    }

    private int _frameCount, _slowFrames;
    private double _worstFrame;

    /// <summary>Resumen de fluidez del Inicio desde la última llamada (null si no se animó nada) y pone los contadores a cero.</summary>
    public string? TakeFrameStats()
    {
        if (_frameCount == 0) return null;
        string s = $"ventana: {_frameCount} fotogramas en el Inicio, {_slowFrames} tirones (3 fotogramas perdidos), peor {_worstFrame * 1000:F0} ms";
        _frameCount = _slowFrames = 0;
        _worstFrame = 0;
        return s;
    }

    private void ShowPage(Page page)
    {
        if (_page == page) return;
        _page = page;
        _homePage.Visible = page == Page.Home;
        _fansPage.Visible = page == Page.Fans;
        _historyPanel.Visible = page == Page.History;
        _processesPanel.Visible = page == Page.Processes;
        _settingsPanel.Visible = page == Page.Settings;
        if (page == Page.History) _history.Load(); else _history.Release();
        SyncProcesses();
        if (page == Page.Settings && Visible) SettingsOpened?.Invoke();
        if (page == Page.Home && Visible) StartFrames();
        else { _frames.Stop(); _hero.ReleaseCaches(); }
        _bar.Invalidate();
    }

    /// <summary>Abre la pestaña Ajustes (desde el menú del icono). Si la ventana está oculta, se ve al mostrarla.</summary>
    public void ShowSettings() => ShowPage(Page.Settings);

    // ── Acciones ──────────────────────────────────────────────────────────────────

    private void RequestFanMode(FanUiMode mode)
    {
        switch (mode)
        {
            case FanUiMode.Auto: FanRequested?.Invoke(false, _manualPercent); break;
            case FanUiMode.Manual: FanRequested?.Invoke(true, _manualPercent); break;
            case FanUiMode.Curve when _curveName is not null: CurveRequested?.Invoke(_curveName); break;
        }
    }

    private void SelectCurve(string name)
    {
        _curveName = name;
        InvalidateControls();
        if (_fanMode == FanUiMode.Curve) CurveRequested?.Invoke(name);
    }

    // ── Dibujo ────────────────────────────────────────────────────────────────────

    private static Color Accent => Gfx.Heat(56);
    internal static Color AccentColor => Accent;

    private void DrawBar(Graphics g, RectangleF r, DrawnPanel panel)
    {
        g.Clear(Gfx.Bg2);
        using var line = new Pen(Gfx.Line);
        g.DrawLine(line, 0, r.Bottom - 1, r.Right, r.Bottom - 1);
        var st = g.Save();
        g.TranslateTransform(18, 13); g.ScaleTransform(.3f, .3f);
        using (var p = new Pen(Accent, 7)) g.DrawPath(p, Gfx.Drop);
        g.TranslateTransform(50, 62); g.ScaleTransform(.46f, .46f);
        using (var b = new SolidBrush(Gfx.Text)) g.FillPath(b, Gfx.Turbine);
        g.Restore(st);
        using var fw = Gfx.F(Gfx.Display, 17.3f);
        using var fn = Gfx.F(Gfx.Ui, 14f, FontStyle.Bold);
        using var tb = new SolidBrush(Gfx.Text);
        using var mb = new SolidBrush(Gfx.Muted);
        g.DrawString("coolant", fw, tb, 56, 17);
        float x = 200;
        var tabs = HistorySource is null
            ? new[] { ("Inicio", Page.Home), ("Ventiladores", Page.Fans), ("Procesos", Page.Processes) }
            : new[] { ("Inicio", Page.Home), ("Ventiladores", Page.Fans), ("Historial", Page.History), ("Procesos", Page.Processes) };
        foreach (var (name, page) in tabs)
        {
            bool on = page == _page;
            var w = g.MeasureString(name, fn).Width;
            g.DrawString(name, fn, on ? tb : mb, x, 18);
            if (on) using (var a = new SolidBrush(Accent)) g.FillRectangle(a, x + 4, r.Bottom - 3, w - 8, 2);
            var target = page;
            panel.Hit(new RectangleF(x - 8, 8, w + 16, r.Height - 12), () => ShowPage(target));
            x += w + 26;
        }
        // Ajustes: icono de deslizadores a la derecha, como en la maqueta
        var gear = new RectangleF(r.Width - 16 - 34, (r.Height - 34) / 2, 34, 34);
        bool gearOn = _page == Page.Settings;
        using (var gp = Gfx.Rounded(gear, 8))
        {
            if (gearOn) using (var gf = new SolidBrush(Color.FromArgb(28, Accent))) g.FillPath(gf, gp);
            using var gb = new Pen(gearOn ? Accent : Gfx.Line, gearOn ? 1.4f : 1f);
            g.DrawPath(gb, gp);
        }
        using (var ip = new Pen(gearOn ? Gfx.Text : Gfx.Muted, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            // Trazo de la maqueta (caja de 24): líneas en y=7 y y=17 con un mando en cada una
            float s = 20 / 24f, ox = gear.X + 7, oy = gear.Y + 7;
            PointF P(float px, float py) => new(ox + px * s, oy + py * s);
            g.DrawLine(ip, P(4, 7), P(14, 7)); g.DrawLine(ip, P(18, 7), P(20, 7));
            g.DrawLine(ip, P(4, 17), P(8, 17)); g.DrawLine(ip, P(12, 17), P(20, 17));
            g.DrawEllipse(ip, ox + 14 * s, oy + 5 * s, 4 * s, 4 * s);
            g.DrawEllipse(ip, ox + 8 * s, oy + 15 * s, 4 * s, 4 * s);
        }
        panel.Hit(gear, () => ShowPage(Page.Settings));
        if (!_rail.Visible && _selfText.Length > 0)
        {
            using var fs = Gfx.F(Gfx.Ui, 11.5f, FontStyle.Bold);
            using var db = new SolidBrush(Gfx.Dim);
            var sz = g.MeasureString(_selfText, fs);
            float right = gear.X - 14;
            if (right - sz.Width > x) g.DrawString(_selfText, fs, db, right - sz.Width, (r.Height - sz.Height) / 2);
        }
    }

    /// <summary>Franja roja bajo la barra con el aviso de EC colgado. Se ajusta su alto al texto.</summary>
    private void DrawAlert(Graphics g, RectangleF r, DrawnPanel panel)
    {
        g.Clear(Gfx.Bg);
        if ((_ecWarning ?? _noData) is not { } warn) return;
        using var fw = Gfx.F(Gfx.Ui, 13f, FontStyle.Bold);
        var box = new RectangleF(14, 8, r.Width - 28, 0);
        var textArea = new SizeF(box.Width - 28, 400);
        box.Height = g.MeasureString(warn, fw, textArea).Height + 20;
        int needed = (int)Math.Ceiling((box.Bottom + 6) * Gfx.K);
        if (Math.Abs(needed - panel.Height) > 1) panel.BeginInvoke(() => panel.Height = needed);
        var hot = Gfx.Heat(100);
        using (var path = Gfx.Rounded(box, 8))
        using (var fill = new SolidBrush(Color.FromArgb(40, hot)))
        using (var border = new Pen(hot, 1.4f))
        {
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }
        using var wb = new SolidBrush(Gfx.Text);
        g.DrawString(warn, fw, wb, new RectangleF(box.X + 14, box.Y + 10, textArea.Width, box.Height - 14));
    }

    private void DrawRail(Graphics g, RectangleF r, DrawnPanel panel)
    {
        g.Clear(Gfx.Bg2);
        using var lp = new Pen(Gfx.Line);
        g.DrawLine(lp, 0, 0, 0, r.Bottom);
        using var fh = Gfx.F(Gfx.Ui, 15.5f, FontStyle.Bold);
        using var fl = Gfx.F(Gfx.Ui, 12.5f, FontStyle.Bold);
        using var fv = Gfx.F(Gfx.Display, 19f);
        using var fs = Gfx.F(Gfx.Ui, 11.5f, FontStyle.Bold);
        using var tb = new SolidBrush(Gfx.Text);
        using var mb = new SolidBrush(Gfx.Muted);
        using var db = new SolidBrush(Gfx.Dim);
        g.DrawString("Supervisión", fh, tb, 20, 24);
        float y = 64, right = r.Width - 20;
        void Row(string n, string v)
        {
            g.DrawString(n, fl, mb, 20, y + 5);
            var sz = g.MeasureString(v, fv);
            g.DrawString(v, fv, tb, right - sz.Width + 4, y);
        }
        void Spark(Queue<double> h, float yy)
        {
            if (h.Count < 2) return;
            double min = h.Min(), max = h.Max();
            double span = Math.Max(4, max - min), mid = (max + min) / 2;
            var pts = new PointF[h.Count];
            int i = 0;
            foreach (var v in h)
            {
                pts[i] = new PointF(20 + (right - 20) * i / (float)(HistoryLength - 1), (float)(yy + 11 - (v - mid) / span * 18));
                i++;
            }
            using var pen = new Pen(Color.FromArgb(200, Gfx.Heat(max)), 1.6f) { LineJoin = LineJoin.Round };
            g.DrawLines(pen, pts);
        }
        var s = _s;
        Row("CPU", $"{TrayContext.Fmt(s?.CpuTemp)} °C"); Spark(_cpuHist, y + 32); y += 78;
        Row("GPU", s?.GpuTemp == 0 ? "Reposo" : $"{TrayContext.Fmt(s?.GpuTemp)} °C"); Spark(_gpuHist, y + 32); y += 82;
        var power = SystemInformation.PowerStatus;
        string battery = power.BatteryLifePercent is >= 0 and <= 1 ? $"{Math.Round(power.BatteryLifePercent * 100)} %" : "–";
        foreach (var (n, v) in new[]
        {
            ("Ventilador CPU", Rpm(s?.CpuFanRpm)), ("Ventilador GPU", Rpm(s?.GpuFanRpm)),
            ("Perfil", TrayContext.ProfileName(_profile)), ("Batería", battery),
            ("RAM del sistema", _stats is null ? "–" : $"{Math.Round(_stats.RamUse)} %"),
        })
        {
            Row(n, v);
            y += 38;
        }
        g.DrawString(_selfText, fs, db, 20, r.Bottom - 32);
    }

    private static string Rpm(int? v) => v is int x ? Num.Int(x) : "–";

    private string FanModeText => _fanMode switch
    {
        FanUiMode.Manual => $"Manual {_manualPercent} %",
        FanUiMode.Curve when _curvePaused => "Curva en pausa",
        FanUiMode.Curve => $"Curva {_curveName}",
        _ => "Automático",
    };

    private void DrawModules(Graphics g, RectangleF r, DrawnPanel panel)
    {
        g.Clear(Gfx.Bg);
        // La leyenda de los medidores ya no va aquí: la enseña el «?» del Inicio al pasar el ratón (HeroView).

        string[] titles = ["Perfil", "Ventiladores", "Batería", "Protección"];
        float w = (r.Width - 32 - 3 * 14) / 4f, top = 14;
        float contentBottom = 0; // lo más bajo que llega el contenido de un módulo, para ajustar el alto del panel
        using var ft = Gfx.F(Gfx.Ui, 15f, FontStyle.Bold);
        using var fbig = Gfx.F(Gfx.Display, 19f);
        using var fp = Gfx.F(Gfx.Ui, 13f, FontStyle.Bold);
        using var tb = new SolidBrush(Gfx.Text);
        using var mb = new SolidBrush(Gfx.Muted);
        using var pb = new SolidBrush(Gfx.Panel);
        using var lp = new Pen(Gfx.Line);
        for (int i = 0; i < 4; i++)
        {
            var box = new RectangleF(16 + i * (w + 14), top, w, r.Height - top - 14);
            using (var path = Gfx.Rounded(box, 10)) { g.FillPath(pb, path); g.DrawPath(lp, path); }
            float x = box.X + 18, y = box.Y + 18, maxX = box.Right - 14;
            g.DrawString(titles[i], ft, tb, x, y);
            y += 34;
            float bottom = y;
            switch (i)
            {
                case 0: // perfiles, en filas según quepan
                    bottom = Flow(g, panel, fp, x, y, maxX, _profiles.Select(p =>
                    {
                        var target = p.Profile;
                        return (p.Name, _profile == p.Profile, (Action)(() => ProfileRequested?.Invoke(target)));
                    }));
                    // Sugerencia discreta ("medio escondida", a propósito): una línea apagada con dos enlaces pequeños.
                    if (_suggestion is { } sug)
                    {
                        using var fs2 = Gfx.F(Gfx.Ui, 11.5f, FontStyle.Bold);
                        using var sb = new SolidBrush(Gfx.Muted);
                        using var ab = new SolidBrush(Color.FromArgb(200, Accent));
                        float sy = bottom + 8;
                        string text = FitText(g, $"Sugerencia: {sug.Profile} · {sug.Reason}", fs2, maxX - x);
                        g.DrawString(text, fs2, sb, x, sy);
                        sy += g.MeasureString(text, fs2).Height + 2;
                        float lx2 = x;
                        foreach (var (label, act) in new (string, Action)[] { ("Aplicar", () => SuggestionApplied?.Invoke()), ("Ahora no", () => SuggestionDismissed?.Invoke()) })
                        {
                            var sz2 = g.MeasureString(label, fs2);
                            var hit = new RectangleF(lx2, sy, sz2.Width, sz2.Height);
                            g.DrawString(label, fs2, label == "Aplicar" ? ab : sb, lx2, sy);
                            panel.Hit(hit, act);
                            lx2 += sz2.Width + 14;
                        }
                        bottom = sy + 22;
                    }
                    break;
                case 1:
                    g.DrawString(FitText(g, FanModeText, fbig, maxX - x), fbig, tb, x - 1, y - 4);
                    var fanPills = new List<(string, bool, Action)>
                    {
                        ("Auto", _fanMode == FanUiMode.Auto, () => RequestFanMode(FanUiMode.Auto)),
                        ("Manual", _fanMode == FanUiMode.Manual, () => RequestFanMode(FanUiMode.Manual)),
                    };
                    if (_curves.Count > 0) fanPills.Add(("Curva", _fanMode == FanUiMode.Curve, () => RequestFanMode(FanUiMode.Curve)));
                    bottom = Flow(g, panel, fp, x, y + 34, maxX, fanPills);
                    break;
                case 2:
                    var power = SystemInformation.PowerStatus;
                    string pct = power.BatteryLifePercent is >= 0 and <= 1 ? $"{Math.Round(power.BatteryLifePercent * 100)} %" : "–";
                    g.DrawString(pct, fbig, tb, x - 1, y - 4);
                    string state = power.PowerLineStatus == PowerLineStatus.Online
                        ? (power.BatteryChargeStatus.HasFlag(BatteryChargeStatus.Charging) ? "cargando" : "enchufado")
                        : "con batería";
                    var pw2 = g.MeasureString(pct, fbig).Width;
                    if (x + pw2 + 6 + g.MeasureString(state, fp).Width <= maxX) g.DrawString(state, fp, mb, x + pw2 + 6, y + 3);
                    if (_batterySupported)
                        bottom = Flow(g, panel, fp, x, y + 34, maxX,
                        [
                            ("Máx. 80 %", _limit80 == true, () => BatteryLimitRequested?.Invoke(true)),
                            ("Máx. 100 %", _limit80 == false, () => BatteryLimitRequested?.Invoke(false)),
                        ]);
                    else
                    {
                        g.DrawString("Límite de carga no disponible", fp, mb, new RectangleF(x, y + 40, maxX - x, 40));
                        bottom = y + 80;
                    }
                    break;
                case 3:
                    var areaW = maxX - x;
                    string limits = $"Límites: CPU {FanGuard.MaxCpuTempManual}, GPU {FanGuard.MaxGpuTempManual} °C";
                    float lh = g.MeasureString(limits, fp, (int)areaW).Height;
                    g.DrawString(limits, fp, tb, new RectangleF(x, y, areaW, lh + 2));
                    string guard = _fanMode == FanUiMode.Auto
                        ? "En automático manda el firmware."
                        : _curvePaused ? "Curva en pausa: ahora manda el firmware."
                        : _noData is not null ? "Sin lecturas: ahora no se puede vigilar."
                        : "Vigilando: si se pasa, ventiladores al 100 %.";
                    float gh = g.MeasureString(guard, fp, (int)areaW).Height;
                    g.DrawString(guard, fp, mb, new RectangleF(x, y + lh + 10, areaW, gh + 2));
                    bottom = y + lh + 10 + gh;
                    break;
            }
            contentBottom = Math.Max(contentBottom, bottom - box.Y);
        }

        // El panel crece o encoge para que quepa el módulo más alto (en ventanas estrechas los botones bajan de fila).
        float needed = Math.Max(200, top + contentBottom + 18 + 14);
        int px2 = (int)Math.Ceiling(needed * Gfx.K);
        if (Math.Abs(px2 - panel.Height) > 2) panel.BeginInvoke(() => panel.Height = px2);
    }

    /// <summary>Píldoras en filas según quepan; devuelve dónde termina la última fila.</summary>
    private static float Flow(Graphics g, DrawnPanel panel, Font f, float x, float y, float maxX, IEnumerable<(string Text, bool On, Action Click)> pills)
    {
        float px = x, py = y;
        foreach (var (text, on, click) in pills)
        {
            float pw = g.MeasureString(text, f).Width + 20;
            if (px + pw > maxX && px > x) { px = x; py += 40; }
            px = Pill(g, panel, text, f, px, py, on, click) + 8;
        }
        return py + 32;
    }

    /// <summary>Recorta con "…" si el texto no cabe en el ancho.</summary>
    internal static string FitText(Graphics g, string s, Font f, float width)
    {
        if (g.MeasureString(s, f).Width <= width) return s;
        while (s.Length > 1 && g.MeasureString(s + "…", f).Width > width) s = s[..^1];
        return s.TrimEnd() + "…";
    }

    /// <summary>Botón tipo píldora; devuelve dónde termina.</summary>
    internal static float Pill(Graphics g, DrawnPanel panel, string text, Font f, float x, float y, bool on, Action click)
    {
        var sz = g.MeasureString(text, f);
        var box = new RectangleF(x, y, sz.Width + 20, 32);
        Color accent = Accent;
        using (var path = Gfx.Rounded(box, 7))
        {
            using var fill = new SolidBrush(on ? Color.FromArgb(28, accent) : Gfx.C(0x14181D));
            using var border = new Pen(on ? accent : Gfx.Line, on ? 1.4f : 1f);
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }
        using var b = new SolidBrush(on ? Gfx.Text : Gfx.Muted);
        g.DrawString(text, f, b, x + 10, y + (32 - sz.Height) / 2 + 1);
        panel.Hit(box, click);
        return box.Right;
    }

    private static void Card(Graphics g, RectangleF box, string title, Font ft)
    {
        using (var path = Gfx.Rounded(box, 10))
        using (var pb = new SolidBrush(Gfx.Panel))
        using (var lp = new Pen(Gfx.Line))
        {
            g.FillPath(pb, path);
            g.DrawPath(lp, path);
        }
        using var tb = new SolidBrush(Gfx.Text);
        g.DrawString(title, ft, tb, box.X + 20, box.Y + 18);
    }

    private void DrawFansPage(Graphics g, RectangleF r, DrawnPanel panel)
    {
        g.Clear(Gfx.Bg);
        using var fh = Gfx.F(Gfx.Display, 22f);
        using var ft = Gfx.F(Gfx.Ui, 15f, FontStyle.Bold);
        using var fbig = Gfx.F(Gfx.Display, 19f);
        using var fp = Gfx.F(Gfx.Ui, 13f, FontStyle.Bold);
        using var fs = Gfx.F(Gfx.Ui, 13f);
        using var tb = new SolidBrush(Gfx.Text);
        using var mb = new SolidBrush(Gfx.Muted);
        float m = 24, w = r.Width - 2 * m;
        g.DrawString("Ventiladores", fh, tb, m, 22);

        // Modo
        var mode = new RectangleF(m, 70, w, 128);
        Card(g, mode, "Modo", ft);
        float px = Pill(g, panel, "Automático", fp, mode.X + 20, mode.Y + 54, _fanMode == FanUiMode.Auto, () => RequestFanMode(FanUiMode.Auto)) + 8;
        px = Pill(g, panel, "Manual", fp, px, mode.Y + 54, _fanMode == FanUiMode.Manual, () => RequestFanMode(FanUiMode.Manual)) + 8;
        if (_curves.Count > 0)
            px = Pill(g, panel, "Curva", fp, px, mode.Y + 54, _fanMode == FanUiMode.Curve, () => RequestFanMode(FanUiMode.Curve)) + 8;
        string explain = _fanMode switch
        {
            FanUiMode.Manual => $"Velocidad fija. Si la CPU llega a {FanGuard.MaxCpuTempManual} °C o la GPU a {FanGuard.MaxGpuTempManual} °C, sube al 100 % hasta que bajen 10 °C.",
            FanUiMode.Curve => "La velocidad sigue a la temperatura según la curva. Mismos límites de protección que en manual.",
            _ => "El firmware de Acer decide la velocidad según el perfil.",
        };
        g.DrawString(explain, fs, mb, new RectangleF(px + 16, mode.Y + 52, mode.Right - px - 36, 40));
        if (_s is { } s)
            g.DrawString($"El firmware dice: CPU {FanModeName(s.FanModes.Cpu)} · GPU {FanModeName(s.FanModes.Gpu)}", fs, mb, mode.X + 20, mode.Y + 96);

        // Velocidad manual (columna estrecha) y curvas (ancha: el editor necesita sitio)
        float top = mode.Bottom + 16, h = Math.Max(300, r.Height - top - 24);
        float manualW = Math.Max(300, (w - 16) * .38f), curveW = w - 16 - manualW;
        var manual = new RectangleF(m, top, manualW, h);
        Card(g, manual, "Velocidad manual", ft);
        bool manualOn = _fanMode == FanUiMode.Manual;
        g.DrawString($"{_manualPercent} %", fbig, manualOn ? tb : mb, manual.X + 20, manual.Y + 56);
        g.DrawString(FitText(g, $"≈ CPU {Num.Int(421 + 74.7 * _manualPercent)} rpm · GPU {Num.Int(617 + 65.6 * _manualPercent)} rpm", fs, manual.Width - 40),
            fs, mb, manual.X + 20, manual.Y + 92);
        float x0 = manual.X + 30, x1 = manual.Right - 30, sy = manual.Y + 150;
        using (var track = new Pen(Gfx.Track, 8) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(track, x0, sy, x1, sy);
        float frac = (_manualPercent - AcerWmi.MinManualFanPercent) / (float)(100 - AcerWmi.MinManualFanPercent);
        float kx = x0 + (x1 - x0) * frac;
        using (var fill = new Pen(manualOn ? Accent : Gfx.Dim, 8) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(fill, x0, sy, kx, sy);
        using (var knob = new SolidBrush(Gfx.Text)) g.FillEllipse(knob, kx - 10, sy - 10, 20, 20);
        using (var fsm = Gfx.F(Gfx.Ui, 12f, FontStyle.Bold))
        {
            g.DrawString($"{AcerWmi.MinManualFanPercent} %", fsm, mb, x0 - 8, sy + 18);
            var e = g.MeasureString("100 %", fsm).Width;
            g.DrawString("100 %", fsm, mb, x1 - e + 8, sy + 18);
        }
        g.DrawString(manualOn ? "Se aplica al soltar." : "Elige Manual para aplicarla.", fs, mb, manual.X + 20, sy + 50);
        panel.Hit(new RectangleF(x0 - 16, sy - 20, x1 - x0 + 32, 40),
            click: () => { _speedDebounce.Stop(); _speedDebounce.Start(); },
            drag: lx =>
            {
                double f = Math.Clamp((lx - x0) / (x1 - x0), 0, 1);
                int pct = AcerWmi.MinManualFanPercent + (int)Math.Round(f * (100 - AcerWmi.MinManualFanPercent) / 5) * 5;
                if (pct == _manualPercent) return;
                _manualPercent = pct;
                _fansPage.Invalidate();
            });

        DrawCurveCard(g, panel, new RectangleF(manual.Right + 16, top, curveW, h), ft, fp, fs);
    }

    /// <summary>Puntos de la curva que se ve: el borrador mientras se arrastra, si no la curva seleccionada.</summary>
    private (IReadOnlyList<(int Temp, int Percent)> Cpu, IReadOnlyList<(int Temp, int Percent)> Gpu)? ShownCurve()
    {
        if (_draftCpu is not null && _draftGpu is not null) return (_draftCpu, _draftGpu);
        return _curves.FirstOrDefault(c => c.Name == _curveName) is { } set ? (set.Cpu.Points, set.Gpu.Points) : null;
    }

    /// <summary>
    /// Tarjeta de curvas con el editor arrastrable (como la maqueta de design/prototipo): curvas guardadas, CPU/GPU,
    /// gráfica con los puntos, la zona donde manda la protección (vuelta a automático) y el punto de trabajo en vivo.
    /// Arrastrar un punto de cualquier curva crea (o cambia) la "Personalizada"; al soltar se guarda en curvas.json y,
    /// si los ventiladores están en modo Curva, se aplica.
    /// </summary>
    private void DrawCurveCard(Graphics g, DrawnPanel panel, RectangleF card, Font ft, Font fp, Font fs)
    {
        Card(g, card, "Curvas", ft);
        using var tb = new SolidBrush(Gfx.Text);
        using var mb = new SolidBrush(Gfx.Muted);
        if (_curves.Count == 0)
        {
            g.DrawString("No hay curvas (revisa curvas.json).", fs, mb, card.X + 20, card.Y + 56);
            return;
        }

        // CPU / GPU arriba a la derecha, junto al título
        float tx = card.Right - 20;
        foreach (var (label, gpu) in new[] { ("GPU", true), ("CPU", false) })
        {
            float pw = g.MeasureString(label, fp).Width + 20;
            tx -= pw;
            bool target = gpu;
            Pill(g, panel, label, fp, tx, card.Y + 12, _editGpu == gpu, () => { _editGpu = target; _fansPage.Invalidate(); });
            tx -= 8;
        }

        // Curvas guardadas (más la personalizada mientras se crea)
        var names = _curves.Select(c => c.Name).ToList();
        if (_draftCpu is not null && !names.Contains(CurveEdit.CustomName)) names.Add(CurveEdit.CustomName);
        float px = card.X + 20, py = card.Y + 54;
        foreach (var name in names)
        {
            float pw = g.MeasureString(name, fp).Width + 20;
            if (px + pw > card.Right - 20 && px > card.X + 20) { px = card.X + 20; py += 40; }
            var n = name;
            px = Pill(g, panel, n, fp, px, py, _curveName == n, () => SelectCurve(n)) + 8;
        }

        if (ShownCurve() is not { } shown) return;
        var pts = _editGpu ? shown.Gpu : shown.Cpu;
        var other = _editGpu ? shown.Cpu : shown.Gpu;
        int limit = _editGpu ? FanGuard.MaxGpuTempManual : FanGuard.MaxCpuTempManual;
        int? temp = _s is not { } snap ? null : _editGpu ? (snap.GpuTemp is int gt and > 0 ? gt : null) : snap.CpuTemp;

        // Gráfica
        var a = new RectangleF(card.X + 66, py + 52, card.Width - 66 - 30, card.Bottom - py - 52 - 96);
        if (a.Height < 80 || a.Width < 160) return;
        float X(double t) => a.X + (float)((t - CurveEdit.MinTemp) / (CurveEdit.MaxTemp - CurveEdit.MinTemp)) * a.Width;
        float Y(double p) => a.Bottom - (float)(p / 100) * a.Height;
        using var fax = Gfx.F(Gfx.Ui, 11.5f, FontStyle.Bold);
        using var db = new SolidBrush(Gfx.Dim);
        using (var grid = new Pen(Gfx.Line))
        {
            for (int t = CurveEdit.MinTemp; t <= CurveEdit.MaxTemp; t += 10)
            {
                g.DrawLine(grid, X(t), a.Y, X(t), a.Bottom);
                string l = $"{t} °C";
                g.DrawString(l, fax, db, X(t) - g.MeasureString(l, fax).Width / 2, a.Bottom + 8);
            }
            for (int p = 0; p <= 100; p += 25)
            {
                g.DrawLine(grid, a.X, Y(p), a.Right, Y(p));
                string l = $"{p} %";
                g.DrawString(l, fax, db, a.X - 10 - g.MeasureString(l, fax).Width, Y(p) - 9);
            }
        }

        // Zona de protección: desde el límite, ventiladores al 100 % (FanGuard)
        var hot = Gfx.Heat(100);
        using (var zone = new SolidBrush(Color.FromArgb(16, hot))) g.FillRectangle(zone, X(limit), a.Y, a.Right - X(limit), a.Height);
        using (var lim = new Pen(Color.FromArgb(180, hot), 1.2f) { DashPattern = [4, 4] }) g.DrawLine(lim, X(limit), a.Y, X(limit), a.Bottom);
        using (var hb = new SolidBrush(Color.FromArgb(230, 255, 138, 110)))
        {
            // Abajo de la zona: arriba la tapaban los puntos de la curva (cerca del límite suelen ir al 100 %). Abajo no
            // llega ninguna curva, porque el firmware no baja del 30 %.
            string l = "100 %";
            var lsz = g.MeasureString(l, fax);
            float lx = X(limit) + 6 + lsz.Width <= a.Right ? X(limit) + 6 : X(limit) - 6 - lsz.Width;
            g.DrawString(l, fax, hb, lx, a.Bottom - lsz.Height - 4);
        }

        PointF[] Line(IReadOnlyList<(int Temp, int Percent)> c)
        {
            var list = new List<PointF> { new(X(CurveEdit.MinTemp), Y(Eval(c, CurveEdit.MinTemp))) };
            list.AddRange(c.Where(p => p.Temp > CurveEdit.MinTemp && p.Temp < CurveEdit.MaxTemp).Select(p => new PointF(X(p.Temp), Y(p.Percent))));
            list.Add(new(X(CurveEdit.MaxTemp), Y(Eval(c, CurveEdit.MaxTemp))));
            return list.ToArray();
        }

        // La otra curva, punteada; la que se edita, con relleno
        using (var op = new Pen(Gfx.C(0x4A5360), 2f) { DashPattern = [3, 3], LineJoin = LineJoin.Round })
            g.DrawLines(op, Line(other));
        var line = Line(pts);
        Color accent = temp is int tt ? Gfx.Heat(tt) : Accent;
        using (var area = new GraphicsPath())
        {
            area.AddLines(line);
            area.AddLine(line[^1], new PointF(a.Right, a.Bottom));
            area.AddLine(new PointF(a.Right, a.Bottom), new PointF(a.X, a.Bottom));
            area.CloseFigure();
            using var soft = new LinearGradientBrush(new RectangleF(a.X, a.Y - 1, a.Width, a.Height + 2),
                Color.FromArgb(60, accent), Color.FromArgb(6, accent), LinearGradientMode.Vertical);
            g.FillPath(soft, area);
        }
        using (var lp = new Pen(accent, 3f) { LineJoin = LineJoin.Round }) g.DrawLines(lp, line);

        // Punto de trabajo: temperatura actual y lo que pide la curva
        string readout;
        if (temp is int now)
        {
            double tClamped = Math.Clamp(now, CurveEdit.MinTemp, CurveEdit.MaxTemp);
            int want = Eval(pts, now);
            var dot = new PointF(X(tClamped), Y(want));
            using (var vl = new Pen(Color.FromArgb(90, Gfx.Text), 1f)) g.DrawLine(vl, dot.X, dot.Y, dot.X, a.Bottom);
            using (var halo = new SolidBrush(Color.FromArgb(56, accent))) g.FillEllipse(halo, dot.X - 12, dot.Y - 12, 24, 24);
            using (var core = new SolidBrush(Gfx.Text)) g.FillEllipse(core, dot.X - 5, dot.Y - 5, 10, 10);
            readout = $"{(_editGpu ? "GPU" : "CPU")} {now} °C → {want} %";
        }
        else readout = _editGpu && _s?.GpuTemp == 0 ? "GPU en reposo" : "";

        // Puntos arrastrables (se registran los últimos para que ganen a lo demás)
        using var outline = new Pen(Gfx.Panel, 3f);
        using var pb = new SolidBrush(accent);
        for (int i = 0; i < pts.Count; i++)
        {
            var (pt, pp) = pts[i];
            if (pt < CurveEdit.MinTemp) continue; // fuera de la gráfica (solo si se editó curvas.json a mano)
            var c = new PointF(X(pt), Y(pp));
            float rad = _dragIndex == i ? 9 : 7;
            g.FillEllipse(pb, c.X - rad, c.Y - rad, 2 * rad, 2 * rad);
            g.DrawEllipse(outline, c.X - rad, c.Y - rad, 2 * rad, 2 * rad);
            int index = i;
            bool gpu = _editGpu;
            panel.Hit2D(new RectangleF(c.X - 13, c.Y - 13, 26, 26), lp => DragCurvePoint(gpu, index, a, lp), EndCurveDrag);
        }
        if (_dragIndex >= 0 && _dragIndex < pts.Count)
        {
            var (dt, dp) = pts[_dragIndex];
            readout = $"Punto {_dragIndex + 1}: {dt} °C → {dp} %";
        }

        // Pie: ayuda, lectura en vivo y, si hace falta, aviso de que la curva no llega al 100 % antes del límite
        float fy = a.Bottom + 36;
        if (readout.Length > 0)
        {
            var rw = g.MeasureString(readout, fp).Width;
            g.DrawString(readout, fp, tb, a.Right - rw, fy);
        }
        string help = _fanMode == FanUiMode.Curve && _curveInfo.Length > 0 ? $"Ahora: {_curveInfo}" : "Arrastra los puntos para crear tu curva.";
        g.DrawString(FitText(g, help, fs, a.Width - g.MeasureString(readout, fp).Width - 24), fs, mb, card.X + 20, fy);
        int? full = CurveEdit.FullSpeedFrom(pts);
        string note = full is int f && f <= limit
            ? $"Se guarda como «{CurveEdit.CustomName}» en curvas.json. A partir de {limit} °C, al 100 % (protección)."
            : $"No llega al 100 % antes de {limit} °C; ahí sube al 100 % (protección).";
        g.DrawString(FitText(g, note, fs, card.Width - 40), fs, full is int f2 && f2 <= limit ? db : mb, card.X + 20, fy + 26);
    }

    private static int Eval(IReadOnlyList<(int Temp, int Percent)> pts, int temp)
    {
        if (temp <= pts[0].Temp) return pts[0].Percent;
        for (int i = 1; i < pts.Count; i++)
        {
            var (t1, p1) = pts[i];
            if (temp > t1) continue;
            var (t0, p0) = pts[i - 1];
            return t1 == t0 ? p1 : p0 + (int)Math.Round((p1 - p0) * (temp - t0) / (double)(t1 - t0));
        }
        return pts[^1].Percent;
    }

    /// <summary>
    /// Arrastre de un punto. La primera vez que algo cambia, la curva que se ve se copia en el borrador de la
    /// "Personalizada" (las curvas guardadas no se tocan hasta soltar).
    /// </summary>
    private void DragCurvePoint(bool gpu, int index, RectangleF a, PointF p)
    {
        if (_dragIndex != index) // empieza el arrastre: un clic sin mover no cambia nada
        {
            _dragIndex = index;
            _dragOrigin = p;
            _fansPage.Invalidate();
            return;
        }
        double temp = CurveEdit.MinTemp + (p.X - a.X) / a.Width * (CurveEdit.MaxTemp - CurveEdit.MinTemp);
        double pct = (a.Bottom - p.Y) / a.Height * 100;
        if (_draftCpu is null || _draftGpu is null)
        {
            if (Math.Abs(p.X - _dragOrigin.X) < 4 && Math.Abs(p.Y - _dragOrigin.Y) < 4) return;
            if (ShownCurve() is not { } shown) return;
            var cpu = shown.Cpu.ToList();
            var gpuPts = shown.Gpu.ToList();
            if (!CurveEdit.MovePoint(gpu ? gpuPts : cpu, index, temp, pct, AcerWmi.MinManualFanPercent))
            {
                _fansPage.Invalidate(); // solo resalta el punto
                return;
            }
            (_draftCpu, _draftGpu) = (cpu, gpuPts);
            _curveName = CurveEdit.CustomName;
        }
        else if (!CurveEdit.MovePoint(gpu ? _draftGpu : _draftCpu, index, temp, pct, AcerWmi.MinManualFanPercent)) return;
        _fansPage.Invalidate();
    }

    /// <summary>Al soltar: la personalizada pasa a ser una curva más y TrayContext la guarda (y la aplica si toca).</summary>
    private void EndCurveDrag()
    {
        _dragIndex = -1;
        if (_draftCpu is null || _draftGpu is null) { _fansPage.Invalidate(); return; }
        CurveSet set;
        try { set = new CurveSet(CurveEdit.CustomName, new FanCurve(_draftCpu), new FanCurve(_draftGpu)); }
        catch (ArgumentException) { _draftCpu = _draftGpu = null; _fansPage.Invalidate(); return; }
        _draftCpu = _draftGpu = null;
        int i = _curves.FindIndex(c => c.Name == set.Name);
        if (i >= 0) _curves[i] = set; else _curves.Add(set);
        _curveName = set.Name;
        _fansPage.Invalidate();
        CurveEdited?.Invoke(set);
    }

    private static string FanModeName(FanMode m) => m switch
    {
        FanMode.Auto => "auto",
        FanMode.Manual => "manual",
        FanMode.Max => "máximo",
        _ => "?",
    };

    // Cerrar con la X oculta la ventana; la app sigue en la bandeja.
    /// <summary>
    /// Barra de título oscura y del mismo color que la barra de Coolant (Windows 11: DWMWA_CAPTION_COLOR), con el texto
    /// del tema. En Windows 10 solo existe el modo oscuro; si Windows no conoce un atributo, lo ignora. Una vez, al crear la ventana.
    /// </summary>
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int on = 1;
            DwmSetWindowAttribute(Handle, DwmwaUseImmersiveDarkMode, ref on, sizeof(int));
            int caption = ColorRef(Gfx.Bg2), text = ColorRef(Gfx.Text), border = ColorRef(Gfx.Bg2);
            DwmSetWindowAttribute(Handle, DwmwaCaptionColor, ref caption, sizeof(int));
            DwmSetWindowAttribute(Handle, DwmwaTextColor, ref text, sizeof(int));
            DwmSetWindowAttribute(Handle, DwmwaBorderColor, ref border, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    private static int ColorRef(Color c) => c.R | c.G << 8 | c.B << 16;
    private const int DwmwaUseImmersiveDarkMode = 20, DwmwaBorderColor = 34, DwmwaCaptionColor = 35, DwmwaTextColor = 36;

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _frames.Stop();
        _speedDebounce.Stop();
        _statsTick.Stop();
        _stats?.Dispose();
        base.OnFormClosed(e);
    }
}

internal enum FanUiMode { Auto, Manual, Curve }
