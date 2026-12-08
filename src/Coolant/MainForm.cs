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

    private enum Page { Home, Fans }

    private readonly (PerformanceProfile Profile, string Name)[] _profiles;
    private readonly IReadOnlyList<CurveSet> _curves;
    private readonly bool _batterySupported;
    private readonly HomeState _home = new();
    private readonly HeroView _hero;
    private readonly DrawnPanel _bar, _rail, _modules, _fansPage, _alert;
    // Por debajo de este ancho (px lógicos) el panel de supervisión se oculta: lo que muestra ya está en el Inicio,
    // y así caben los medidores y los módulos (monitor vertical). El aviso del EC va en una franja aparte.
    private const int RailMinWidth = 1300;
    private readonly Panel _homePage;
    // 15 ms ≈ 60 fps (como la animación de arranque, medida a 60 fps). Antes 33 ms (~30 fps); el movimiento va por tiempo (dt), no por fotograma.
    private readonly System.Windows.Forms.Timer _frames = new() { Interval = 15 };
    private readonly System.Windows.Forms.Timer _speedDebounce = new() { Interval = 300 };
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
    private bool? _limit80;
    private TimeSpan _startup;
    private string _selfText = "";
    private string? _ecWarning;
    private (string Profile, string Reason)? _suggestion;

    public event Action<PerformanceProfile>? ProfileRequested;
    public event Action<bool, int>? FanRequested; // (manual, porcentaje)
    public event Action<string>? CurveRequested; // nombre de la curva
    public event Action<bool>? BatteryLimitRequested; // true = límite 80 %
    public event Action? SuggestionApplied;   // sugerencia de perfil: aplicar (lo decide JP)
    public event Action? SuggestionDismissed; // sugerencia de perfil: esconder un rato

    public bool AllowClose { get; set; }

    public MainForm(byte supportedProfiles, bool batterySupported, IReadOnlyList<CurveSet> curves)
    {
        _profiles = AllProfiles.Where(p => (supportedProfiles & (1 << (int)p.Profile)) != 0).ToArray();
        _curves = curves;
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
        _homePage.Controls.Add(_hero);
        _homePage.Controls.Add(_modules);
        _fansPage = new DrawnPanel(DrawFansPage) { Dock = DockStyle.Fill, Visible = false };
        Controls.Add(_homePage);
        Controls.Add(_fansPage);
        Controls.Add(_rail);
        Controls.Add(_alert); // bajo la barra, a todo lo ancho
        Controls.Add(_bar);
        _rail.Visible = ClientSize.Width / Gfx.K >= RailMinWidth;

        _frames.Tick += (_, _) =>
        {
            double now = _clock.Elapsed.TotalSeconds, dt = Math.Min(.1, now - _lastFrame);
            _lastFrame = now;
            _hero.Animate(dt);
        };
        _speedDebounce.Tick += (_, _) =>
        {
            _speedDebounce.Stop();
            if (_fanMode == FanUiMode.Manual) FanRequested?.Invoke(true, _manualPercent);
        };
        VisibleChanged += (_, _) => OnVisibilityChanged();
        Resize += (_, _) =>
        {
            bool rail = ClientSize.Width / Gfx.K >= RailMinWidth;
            if (_rail.Visible != rail) { _rail.Visible = rail; _bar.Invalidate(); }
            // Minimizada no se anima nada.
            if (WindowState == FormWindowState.Minimized) _frames.Stop();
            else if (Visible && _page == Page.Home && !_frames.Enabled) StartFrames();
        };
    }

    // ── Estado que llega de TrayContext ───────────────────────────────────────────

    /// <summary>Tiempo de arranque hasta la ventana. No se llama al arrancar en la bandeja con Windows (ahí incluye la espera a WMI).</summary>
    public void SetStartupTime(TimeSpan t) => _startup = t;

    /// <summary>Refleja el estado manual/auto sin disparar eventos (por ejemplo, tras una vuelta a auto por temperatura).</summary>
    public void SetFanManualUi(bool manual) => SetFanModeUi(manual ? FanUiMode.Manual : FanUiMode.Auto);

    public void SetFanModeUi(FanUiMode mode)
    {
        _fanMode = mode;
        if (mode != FanUiMode.Curve) _curveInfo = "";
        InvalidateControls();
    }

    public void SetCurveInfo(string text)
    {
        _curveInfo = text;
        InvalidateControls();
    }

    /// <summary>Aviso fijo de EC colgado en el panel de supervisión (null lo quita).</summary>
    public void SetEcWarning(string? text)
    {
        _ecWarning = text;
        _alert.Visible = text is not null;
        _alert.Invalidate();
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
        _profile = s.Profile ?? _profile;
        _stats ??= new SystemStats();
        _stats.Sample();

        _home.CpuTemp = s.CpuTemp;
        // Con la NVIDIA apagada (Optimus), el firmware da 0 °C: no es una temperatura, es "en reposo".
        _home.GpuAsleep = s.GpuTemp == 0;
        _home.GpuTemp = _home.GpuAsleep ? null : s.GpuTemp;
        _home.CpuRpm = s.CpuFanRpm ?? 0;
        _home.GpuRpm = s.GpuFanRpm ?? 0;
        _home.CpuUse = _stats.CpuUse;
        _home.GpuUse = _stats.GpuUse;
        _home.Ram = _stats.RamUse;
        _home.RamUsedGb = _stats.RamUsedGb;
        _home.RamTotalGb = _stats.RamTotalGb;

        if (s.CpuTemp is int ct) Push(_cpuHist, ct);
        if (s.GpuTemp is int gt and > 0) Push(_gpuHist, gt); // sin los 0 del reposo, que no son temperatura

        using var me = Process.GetCurrentProcess();
        _selfText = $"Coolant: {me.PrivateMemorySize64 / (1024 * 1024)} MB" +
                    (_startup > TimeSpan.Zero ? $" · arranque {_startup.TotalMilliseconds:F0} ms" : "");

        _hero.DataChanged();
        _rail.Invalidate();
        InvalidateControls();
    }

    private static void Push(Queue<double> q, double v)
    {
        if (q.Count == 0) for (int i = 0; i < HistoryLength - 1; i++) q.Enqueue(v); // llena: la gráfica ocupa todo el ancho
        q.Enqueue(v);
        while (q.Count > HistoryLength) q.Dequeue();
    }

    private void InvalidateControls()
    {
        if (_page == Page.Home) _modules.Invalidate(); else _fansPage.Invalidate();
    }

    private void OnVisibilityChanged()
    {
        if (Visible)
        {
            if (_page == Page.Home) StartFrames();
            return;
        }
        // Oculta: nada se anima, se sueltan los mapas de bits y los contadores de la GPU.
        _frames.Stop();
        _hero.ReleaseCaches();
        _stats?.Dispose();
        _stats = null;
        _cpuHist.Clear();
        _gpuHist.Clear();
    }

    private void StartFrames()
    {
        _lastFrame = _clock.Elapsed.TotalSeconds;
        _frames.Start();
    }

    private void ShowPage(Page page)
    {
        if (_page == page) return;
        _page = page;
        _homePage.Visible = page == Page.Home;
        _fansPage.Visible = page == Page.Fans;
        if (page == Page.Home && Visible) StartFrames();
        else { _frames.Stop(); _hero.ReleaseCaches(); }
        _bar.Invalidate();
    }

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
        foreach (var (name, page) in new[] { ("Inicio", Page.Home), ("Ventiladores", Page.Fans) })
        {
            bool on = page == _page;
            var w = g.MeasureString(name, fn).Width;
            g.DrawString(name, fn, on ? tb : mb, x, 18);
            if (on) using (var a = new SolidBrush(Accent)) g.FillRectangle(a, x + 4, r.Bottom - 3, w - 8, 2);
            var target = page;
            panel.Hit(new RectangleF(x - 8, 8, w + 16, r.Height - 12), () => ShowPage(target));
            x += w + 26;
        }
        if (!_rail.Visible && _selfText.Length > 0)
        {
            using var fs = Gfx.F(Gfx.Ui, 11.5f, FontStyle.Bold);
            using var db = new SolidBrush(Gfx.Dim);
            var sz = g.MeasureString(_selfText, fs);
            if (r.Width - sz.Width - 20 > x) g.DrawString(_selfText, fs, db, r.Width - sz.Width - 20, (r.Height - sz.Height) / 2);
        }
    }

    /// <summary>Franja roja bajo la barra con el aviso de EC colgado. Se ajusta su alto al texto.</summary>
    private void DrawAlert(Graphics g, RectangleF r, DrawnPanel panel)
    {
        g.Clear(Gfx.Bg);
        if (_ecWarning is not { } warn) return;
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

    private static string Rpm(int? v) => v is int x ? x.ToString("N0") : "–";

    private string FanModeText => _fanMode switch
    {
        FanUiMode.Manual => $"Manual {_manualPercent} %",
        FanUiMode.Curve => $"Curva {_curveName}",
        _ => "Automático",
    };

    private void DrawModules(Graphics g, RectangleF r, DrawnPanel panel)
    {
        g.Clear(Gfx.Bg);
        using var fleg = Gfx.F(Gfx.Ui, 12.5f, FontStyle.Bold);
        var legend = new[] { "Anillo exterior: temperatura", "Interior: uso", "Límite de protección", "La gota se llena con la RAM" };
        float total = legend.Sum(l => g.MeasureString(l, fleg).Width + 22);
        bool showLegend = total <= r.Width - 32; // en ventanas muy estrechas no cabe: se quita
        float lx = (r.Width - total) / 2;
        if (showLegend)
            using (var mb0 = new SolidBrush(Gfx.Muted))
                foreach (var l in legend) { g.DrawString(l, fleg, mb0, lx, 6); lx += g.MeasureString(l, fleg).Width + 22; }

        string[] titles = ["Perfil", "Ventiladores", "Batería", "Protección"];
        float w = (r.Width - 32 - 3 * 14) / 4f, top = showLegend ? 36 : 14;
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
                    // Sugerencia discreta (JP la quiere "medio escondida"): una línea apagada con dos enlaces pequeños.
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
                        : "Vigilando: si se pasa, vuelve a automático.";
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
    private static string FitText(Graphics g, string s, Font f, float width)
    {
        if (g.MeasureString(s, f).Width <= width) return s;
        while (s.Length > 1 && g.MeasureString(s + "…", f).Width > width) s = s[..^1];
        return s.TrimEnd() + "…";
    }

    /// <summary>Botón tipo píldora; devuelve dónde termina.</summary>
    private static float Pill(Graphics g, DrawnPanel panel, string text, Font f, float x, float y, bool on, Action click)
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
            FanUiMode.Manual => $"Velocidad fija. Si la CPU pasa de {FanGuard.MaxCpuTempManual} °C o la GPU de {FanGuard.MaxGpuTempManual} °C, vuelve a automático.",
            FanUiMode.Curve => "La velocidad sigue a la temperatura según la curva. Mismos límites de protección que en manual.",
            _ => "El firmware de Acer decide la velocidad según el perfil.",
        };
        g.DrawString(explain, fs, mb, new RectangleF(px + 16, mode.Y + 52, mode.Right - px - 36, 40));
        if (_s is { } s)
            g.DrawString($"El firmware dice: CPU {FanModeName(s.FanModes.Cpu)} · GPU {FanModeName(s.FanModes.Gpu)}", fs, mb, mode.X + 20, mode.Y + 96);

        // Velocidad manual
        float colW = (w - 16) / 2, top = mode.Bottom + 16, h = Math.Max(250, r.Height - top - 24);
        var manual = new RectangleF(m, top, colW, h);
        Card(g, manual, "Velocidad manual", ft);
        bool manualOn = _fanMode == FanUiMode.Manual;
        g.DrawString($"{_manualPercent} %", fbig, manualOn ? tb : mb, manual.X + 20, manual.Y + 56);
        g.DrawString($"≈ CPU {506 + 73 * _manualPercent:N0} rpm · GPU {492 + 67.6 * _manualPercent:N0} rpm", fs, mb, manual.X + 20, manual.Y + 92);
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

        // Curvas
        var curve = new RectangleF(m + colW + 16, top, colW, h);
        Card(g, curve, "Curvas", ft);
        if (_curves.Count == 0)
        {
            g.DrawString("No hay curvas (revisa curvas.json).", fs, mb, curve.X + 20, curve.Y + 56);
            return;
        }
        px = curve.X + 20;
        float py = curve.Y + 54;
        foreach (var c in _curves)
        {
            float pw = g.MeasureString(c.Name, fp).Width + 20;
            if (px + pw > curve.Right - 20 && px > curve.X + 20) { px = curve.X + 20; py += 40; }
            var name = c.Name;
            px = Pill(g, panel, name, fp, px, py, _curveName == name, () => SelectCurve(name)) + 8;
        }
        if (_fanMode == FanUiMode.Curve && _curveInfo.Length > 0)
            g.DrawString($"Ahora: {_curveInfo}", fs, mb, curve.X + 20, py + 44);
        if (_curves.FirstOrDefault(c => c.Name == _curveName) is { } set)
            DrawCurveChart(g, new RectangleF(curve.X + 54, py + 80, curve.Width - 84, curve.Bottom - py - 120), set, fs);
    }

    private void DrawCurveChart(Graphics g, RectangleF a, CurveSet set, Font f)
    {
        if (a.Height < 60) return;
        using var grid = new Pen(Gfx.Line);
        using var mb = new SolidBrush(Gfx.Dim);
        PointF Pt(int temp, int pct) => new(a.X + (temp - 30) / 70f * a.Width, a.Bottom - pct / 100f * a.Height);
        for (int t = 30; t <= 100; t += 10)
        {
            var p = Pt(t, 0);
            g.DrawLine(grid, p.X, a.Y, p.X, a.Bottom);
            if (t % 20 == 10) g.DrawString($"{t}°", f, mb, p.X - 10, a.Bottom + 6);
        }
        foreach (int pct in new[] { 0, 50, 100 })
        {
            var p = Pt(30, pct);
            g.DrawLine(grid, a.X, p.Y, a.Right, p.Y);
            g.DrawString($"{pct}%", f, mb, a.X - 44, p.Y - 9);
        }
        void Line(FanCurve c, Color color)
        {
            var pts = new List<PointF> { Pt(30, c.Evaluate(30)) };
            pts.AddRange(c.Points.Where(p => p.Temp is > 30 and < 100).Select(p => Pt(p.Temp, p.Percent)));
            pts.Add(Pt(100, c.Evaluate(100)));
            using var pen = new Pen(color, 2.4f) { LineJoin = LineJoin.Round };
            g.DrawLines(pen, pts.ToArray());
        }
        Line(set.Gpu, Gfx.Muted);
        Line(set.Cpu, Accent);
        using var fl = Gfx.F(Gfx.Ui, 12f, FontStyle.Bold);
        using (var ab = new SolidBrush(Accent)) g.DrawString("CPU", fl, ab, a.X + 6, a.Y + 4);
        using (var gb = new SolidBrush(Gfx.Muted)) g.DrawString("GPU", fl, gb, a.X + 44, a.Y + 4);
    }

    private static string FanModeName(FanMode m) => m switch
    {
        FanMode.Auto => "auto",
        FanMode.Manual => "manual",
        FanMode.Max => "máximo",
        _ => "?",
    };

    // Cerrar con la X oculta la ventana; la app sigue en la bandeja.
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
        _stats?.Dispose();
        base.OnFormClosed(e);
    }
}

internal enum FanUiMode { Auto, Manual, Curve }
