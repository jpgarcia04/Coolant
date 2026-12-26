using System.Diagnostics;
using Coolant.Hardware;
using Coolant.Platform;

namespace Coolant.UI;

/// <summary>
/// Pestaña Procesos y tarjeta «Apps» del Inicio: las apps que más consumen, con las cifras del Administrador de tareas
/// (CPU, memoria privada y GPU), agrupadas por app y sin los procesos de Windows (ver <see cref="AppGrouper"/>). Añade lo
/// que el Administrador no da: qué app está calentando el portátil (<see cref="HeatCulprit"/>), fugas de memoria o de
/// identificadores (<see cref="LeakWatch"/>) y una línea que vigila los servicios de Acer y wlanext.exe aunque estén
/// escondidos. No consulta el firmware ni WMI: las temperaturas son las que la ventana ya tiene.
///
/// Coste: solo existe con la pestaña visible, o con el Inicio visible y la tarjeta a la vista (ventana alta). Entonces lee la lista de procesos cada 2 s (una llamada a Windows) y
/// suelta todo al salir de la pestaña o al ocultar la ventana, así que con la ventana en otra pestaña o cerrada no gasta
/// nada. La GPU por proceso sale de los contadores que la ventana ya lee cada segundo para el Inicio.
/// coolant.log apunta al abrirla lo que cuesta, y cada 5 min, mientras está abierta, cuánto tarda cada lectura.
/// </summary>
internal sealed class ProcessesPage
{
    private const int MinRows = 10, MaxRows = 15;
    public const int CardRowHeight = 32, CardChrome = 64; // tarjeta del Inicio: cabecera + pie
    /// <summary>Avisos de los vigilados: identificadores de un servicio de Acer o RAM de wlanext.exe (el 2026-12-08: millones y 7 GB).</summary>
    public const long WatchHandles = 100_000, WatchBytes = 1024L * 1024 * 1024;
    private const int SampleEverySeconds = 2;

    private readonly Action _invalidate;
    private readonly LeakWatch _leaks = new();
    private readonly HashSet<string> _noPath = new(StringComparer.OrdinalIgnoreCase); // para apuntarlo una sola vez
    private readonly HeatCulprit _heat = new();
    private HeatCulprit.Result? _culprit;
    // Temperaturas de la última lectura de la ventana (las pone MainForm; no se consulta nada nuevo).
    public double? CpuTemp { get; set; }
    public double? GpuTemp { get; set; }
    private ProcessTable? _table;
    private AppGrouper? _grouper;
    private AppSnapshot? _snap;
    private bool _failed;
    private int _ticks;
    private AppSort _sort = AppSort.Memory; // como la captura de JP del Administrador de tareas
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    // Medida, para coolant.log
    private int _samples;
    private double _sumMs, _maxMs;
    private long _openedPrivateMb;
    private bool _loggedFirst;

    // Totales del equipo (los pone MainForm desde SystemStats)
    public double? CpuTotal { get; set; }
    public double? GpuTotal { get; set; }
    public double RamUsedGb { get; set; }
    public double RamTotalGb { get; set; }

    public ProcessesPage(Action invalidate) => _invalidate = invalidate;

    public bool Open => _table is not null;

    /// <summary>Al ver la pestaña: primera lectura ya (la CPU necesita dos, la segunda llega en 1 s).</summary>
    public void Load()
    {
        if (_table is not null) return;
        _openedPrivateMb = PrivateMb();
        _loggedFirst = false;
        _table = new ProcessTable();
        _grouper = new AppGrouper(Environment.ProcessorCount, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        _ticks = SampleEverySeconds - 1; // la siguiente, al segundo
        Sample(null, null);
    }

    /// <summary>Al salir de la pestaña o al ocultar la ventana: se suelta todo.</summary>
    public void Release()
    {
        if (_table is null) return;
        _table.Dispose();
        _table = null;
        _grouper = null;
        _snap = null;
        _culprit = null;
    }

    /// <summary>Cada segundo con la pestaña visible (temporizador de estadísticas de la ventana); lee cada 2 s.</summary>
    public void Tick(IReadOnlyDictionary<int, double>? gpuByPid, IReadOnlyDictionary<int, double>? dedicatedGpuByPid)
    {
        if (_table is null) return;
        if (++_ticks < SampleEverySeconds) { _invalidate(); return; } // los totales del equipo, cada segundo
        _ticks = 0;
        Sample(gpuByPid, dedicatedGpuByPid);
    }

    private void Sample(IReadOnlyDictionary<int, double>? gpuByPid, IReadOnlyDictionary<int, double>? dedicatedGpuByPid)
    {
        if (_table is null || _grouper is null) return;
        var sw = Stopwatch.StartNew();
        try
        {
            _failed = !_table.Sample();
            if (!_failed)
            {
                _table.RefreshWindows();
                var t = _table;
                _snap = _grouper.Update(t.Samples, _clock.Elapsed.Ticks, // unidades de 100 ns
                    t.HasWindow, t.PathOf, t.Describe, gpuByPid, _sort, int.MaxValue, dedicatedGpuByPid);
                // Lo que el Administrador de tareas no da: fugas (muestra cada 30 s, 10 min) y quién calienta.
                double now = _clock.Elapsed.TotalSeconds;
                _leaks.Update(now, _snap.Apps.Take(40).Select(a => (a.Key, a.PrivateBytes, a.Handles))
                    .Concat((_snap.Watched ?? []).Select(w => ("watch:" + w.Name, w.PrivateBytes, w.Handles))));
                // Iconos: como mucho 4 nuevos por lectura (leer uno tarda unos ms), solo de las que se ven.
                int loaded = 0;
                foreach (var a in _snap.Apps.Take(MaxRows))
                {
                    if (a.Path is null) { if (_noPath.Add(a.Key)) FanWatchdog.Log($"procesos: no se pudo leer la ruta de {a.Key} (sin icono)"); continue; }
                    if (t.LoadIcon(a.Path) && ++loaded >= 4) break;
                }
                _culprit = _snap.CpuReady ? _heat.Update(_snap.Apps, CpuTemp, GpuTemp, CpuTotal, GpuTotal) : null;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or System.ComponentModel.Win32Exception)
        {
            _failed = true;
            FanWatchdog.LogError("procesos: no se pudo leer la lista de procesos", ex);
        }
        double ms = sw.Elapsed.TotalMilliseconds;
        _samples++;
        _sumMs += ms;
        _maxMs = Math.Max(_maxMs, ms);
        if (!_loggedFirst && _snap is { CpuReady: true })
        {
            _loggedFirst = true;
            FanWatchdog.Log($"procesos: pestaña abierta: {_table.Samples.Count} procesos, lectura {ms:F1} ms, " +
                            $"buffer {_table.BufferBytes / 1024} KB, RAM privada {_openedPrivateMb} → {PrivateMb()} MB");
        }
        _invalidate();
    }

    /// <summary>Resumen para coolant.log desde la última llamada (null si la pestaña no se abrió).</summary>
    public string? TakeStats()
    {
        if (_samples == 0) return null;
        string s = $"procesos: {_samples} lecturas, media {_sumMs / _samples:F1} ms, máx {_maxMs:F1} ms";
        _samples = 0;
        _sumMs = _maxMs = 0;
        return s;
    }

    private static long PrivateMb()
    {
        using var me = Process.GetCurrentProcess();
        return me.PrivateMemorySize64 / (1024 * 1024);
    }

    // ── Dibujo ────────────────────────────────────────────────────────────────────

    private static readonly Color Warn = Gfx.Heat(100);

    /// <summary>Columnas a la derecha de una tabla: x de CPU, Memoria y GPU y sus anchos.</summary>
    private readonly record struct Cols(float Cpu, float Mem, float Gpu, float WCpu, float WMem, float WGpu);

    private static Cols Columns(RectangleF card, float pad, bool compact)
    {
        float wc = compact ? 66 : 78, wm = compact ? 96 : 112, wg = compact ? 62 : 74;
        float xg = card.Right - pad - wg, xm = xg - wm, xc = xm - wc;
        return new Cols(xc, xm, xg, wc, wm, wg);
    }

    public void Draw(Graphics g, RectangleF r, DrawnPanel panel)
    {
        g.Clear(Gfx.Bg);
        using var fh = Gfx.F(Gfx.Display, 22f);
        using var fs = Gfx.F(Gfx.Ui, 13f);
        using var fsm = Gfx.F(Gfx.Ui, 11.5f, FontStyle.Bold);
        using var tb = new SolidBrush(Gfx.Text);
        using var mb = new SolidBrush(Gfx.Muted);
        using var db = new SolidBrush(Gfx.Dim);
        float m = 24, w = r.Width - 2 * m;
        g.DrawString("Procesos", fh, tb, m, 22);
        float tx = m + g.MeasureString("Procesos", fh).Width + 16;
        string note = "Las apps que estás usando · cada 2 s";
        if (tx + g.MeasureString(note, fsm).Width < r.Width - m) g.DrawString(note, fsm, db, tx, 33);

        // Totales del equipo, como las cabeceras del Administrador de tareas
        var parts = new List<string>();
        if (CpuTotal is double c) parts.Add($"CPU {Num.Int(c)} %");
        if (RamTotalGb > 0) parts.Add($"RAM {Num.Dec1(RamUsedGb)} de {Num.Dec1(RamTotalGb)} GB ({Num.Int(100 * RamUsedGb / RamTotalGb)} %)");
        if (GpuTotal is double gp) parts.Add($"GPU {Num.Int(gp)} %");
        g.DrawString(MainForm.FitText(g, "Equipo: " + string.Join(" · ", parts), fs, w), fs, mb, m, 68);

        var card = new RectangleF(m, 100, w, Math.Max(200, r.Height - 100 - 76));
        Panel(g, card);
        float pad = 18;
        var cols = Columns(card, pad, compact: false);
        float listTop = Headers(g, panel, card, pad, cols, compact: false);
        float listH = card.Bottom - 10 - listTop;
        if (_snap is not { } snap)
        {
            string msg = _failed ? "Windows no dio la lista de procesos. Se vuelve a intentar en 2 s." : "Leyendo procesos…";
            g.DrawString(msg, fs, mb, card.X + pad, listTop + 12);
            return;
        }
        int fit = Math.Clamp((int)(listH / 40), MinRows, MaxRows);
        int shown = Math.Min(snap.Apps.Count, fit);
        float rowH = Math.Min(44, listH / Math.Max(MinRows, shown));
        Rows(g, snap, card, pad, cols, listTop, rowH, shown, compact: false);
        if (shown == 0) g.DrawString("Ninguna app consumiendo ahora mismo.", fs, mb, card.X + pad, listTop + 12);

        // Pie: quién calienta, lo escondido (para que las cuentas cuadren) y los vigilados
        float fy = card.Bottom + 10;
        if (CulpritText() is string hot) { g.DrawString(MainForm.FitText(g, hot, fsm, w), fsm, new SolidBrush(Gfx.Heat(80)), m, fy); fy += 20; }
        string foot = $"Ocultos: Windows y servicios ({snap.HiddenCount} procesos), " +
                      (snap.CpuReady ? $"{Pct(snap.HiddenCpu)} de CPU y " : "") + $"{Mem(snap.HiddenBytes)}";
        g.DrawString(MainForm.FitText(g, foot, fsm, w), fsm, db, m, fy);
        fy += 20;
        // Vigilados: solo si hay un problema (JP no quiere ruido cuando todo va bien).
        var (watch, alarm) = WatchText(snap, always: false);
        if (watch is not null)
            using (var wb = new SolidBrush(alarm ? Warn : Gfx.Dim))
                g.DrawString(MainForm.FitText(g, watch, fsm, w), fsm, wb, m, fy);
    }

    /// <summary>Alto de la tarjeta del Inicio para <paramref name="rows"/> filas.</summary>
    public static float CardHeight(int rows) => CardChrome + rows * CardRowHeight + 22;

    /// <summary>Tarjeta «Apps» del Inicio: las primeras filas, quién calienta y avisos. Mismo dato que la pestaña.</summary>
    public void DrawCard(Graphics g, RectangleF r, DrawnPanel panel, int rows)
    {
        g.Clear(Gfx.Bg);
        using var ft = Gfx.F(Gfx.Ui, 15f, FontStyle.Bold);
        using var fs = Gfx.F(Gfx.Ui, 13f);
        using var fsm = Gfx.F(Gfx.Ui, 11.5f, FontStyle.Bold);
        using var mb = new SolidBrush(Gfx.Muted);
        using var db = new SolidBrush(Gfx.Dim);
        var card = new RectangleF(16, 0, r.Width - 32, r.Height - 14);
        Panel(g, card);
        float pad = 18;
        g.DrawString("Apps", ft, new SolidBrush(Gfx.Text), card.X + pad, card.Y + 14);
        // Lo nuevo va junto al título: quién calienta, o un aviso de fuga o de los vigilados
        float tx = card.X + pad + g.MeasureString("Apps", ft).Width + 10;
        var cols = Columns(card, pad, compact: true);
        string? side = CulpritText();
        bool alarm = side is not null;
        if (side is null && _snap is { } s0) (side, alarm) = WatchText(s0, always: false);
        if (side is not null)
            using (var sb = new SolidBrush(alarm ? Gfx.Heat(80) : Gfx.Dim))
                g.DrawString(MainForm.FitText(g, side, fsm, cols.Cpu - 12 - tx), fsm, sb, tx, card.Y + 17);
        float listTop = Headers(g, panel, card, pad, cols, compact: true, y: card.Y + 10);
        if (_snap is not { } snap)
        {
            g.DrawString(_failed ? "Windows no dio la lista de procesos." : "Leyendo procesos…", fs, mb, card.X + pad, listTop + 8);
            return;
        }
        int shown = Math.Min(snap.Apps.Count, rows);
        Rows(g, snap, card, pad, cols, listTop, CardRowHeight, shown, compact: true);
        if (shown == 0) g.DrawString("Ninguna app consumiendo ahora mismo.", fs, mb, card.X + pad, listTop + 8);
    }

    private static void Panel(Graphics g, RectangleF card)
    {
        using var path = Gfx.Rounded(card, 10);
        using var pb = new SolidBrush(Gfx.Panel);
        using var lp = new Pen(Gfx.Line);
        g.FillPath(pb, path);
        g.DrawPath(lp, path);
    }

    /// <summary>Cabeceras clicables (ordenar). Devuelve dónde empieza la lista.</summary>
    private float Headers(Graphics g, DrawnPanel panel, RectangleF card, float pad, Cols c, bool compact, float? y = null)
    {
        using var fsm = Gfx.F(Gfx.Ui, 11.5f, FontStyle.Bold);
        float headY = y ?? card.Y + 12, headH = 30;
        Header(g, panel, "CPU", AppSort.Cpu, c.Cpu, c.WCpu, headY, headH, fsm);
        Header(g, panel, "Memoria", AppSort.Memory, c.Mem, c.WMem, headY, headH, fsm);
        Header(g, panel, "GPU", AppSort.Gpu, c.Gpu, c.WGpu, headY, headH, fsm);
        if (!compact) using (var db = new SolidBrush(Gfx.Dim)) g.DrawString("App", fsm, db, card.X + pad, headY + 7);
        using (var lp = new Pen(Gfx.Line)) g.DrawLine(lp, card.X + 1, headY + headH + 4, card.Right - 1, headY + headH + 4);
        return headY + headH + 8;
    }

    private void Rows(Graphics g, AppSnapshot snap, RectangleF card, float pad, Cols cols, float listTop, float rowH, int shown, bool compact)
    {
        using var fn = Gfx.F(Gfx.Ui, compact ? 13f : 13.5f, FontStyle.Bold);
        using var fs = Gfx.F(Gfx.Ui, 13f);
        using var fv = Gfx.F(Gfx.Ui, compact ? 12.5f : 13f, FontStyle.Bold);
        using var fsm = Gfx.F(Gfx.Ui, 11.5f, FontStyle.Bold);
        using var tb = new SolidBrush(Gfx.Text);
        using var mb = new SolidBrush(Gfx.Muted);
        using var db = new SolidBrush(Gfx.Dim);
        using var hot = new SolidBrush(Gfx.Heat(80));
        for (int i = 0; i < shown; i++)
        {
            var a = snap.Apps[i];
            float y = listTop + i * rowH, cy = y + rowH / 2;
            if (i > 0) using (var lp = new Pen(Color.FromArgb(120, Gfx.Line))) g.DrawLine(lp, card.X + pad, y, card.Right - pad, y);

            // Icono real de la app; si no tiene (o aún no se cargó), su inicial en gris, sin colores (menos ruido).
            float bs = Math.Min(compact ? 20 : 24, rowH - 10);
            var badge = new RectangleF(card.X + pad, cy - bs / 2, bs, bs);
            if (a.Path is string ip && _table?.IconOf(ip) is Bitmap icon)
            {
                var im = g.InterpolationMode;
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(icon, badge);
                g.InterpolationMode = im;
            }
            else
            {
                using (var bp = Gfx.Rounded(badge, 6))
                using (var bf = new SolidBrush(Gfx.Raised))
                using (var bl = new Pen(Gfx.Line))
                {
                    g.FillPath(bf, bp);
                    g.DrawPath(bl, bp);
                }
                string letter = a.Name.Length > 0 ? char.ToUpperInvariant(a.Name[0]).ToString() : "?";
                Gfx.Center(g, letter, fsm, Gfx.Muted, badge.X + bs / 2, cy - 7);
            }

            // Nombre, número de procesos y la etiqueta: calienta / fuga / en segundo plano
            float nx = badge.Right + 12, nmax = cols.Cpu - 12 - nx;
            string count = a.Count > 1 ? $" ({a.Count})" : "";
            bool isCulprit = _culprit?.Key == a.Key;
            bool leak = _leaks.Leaks.TryGetValue(a.Key, out var li);
            string extra = isCulprit ? "  calentando" : leak ? "  ▲ " + LeakShort(li!) : a.HasWindow ? "" : "  en segundo plano";
            string name = MainForm.FitText(g, a.Name, fn, Math.Max(40, nmax - g.MeasureString(count + extra, fsm).Width));
            var ns = g.MeasureString(name, fn);
            g.DrawString(name, fn, tb, nx, cy - ns.Height / 2);
            float after = nx + ns.Width - 4;
            if (count.Length > 0) { g.DrawString(count, fs, mb, after, cy - ns.Height / 2 + 1); after += g.MeasureString(count, fs).Width - 4; }
            if (extra.Length > 0 && after + g.MeasureString(extra, fsm).Width < cols.Cpu - 8)
                g.DrawString(extra, fsm, isCulprit || leak ? hot : db, after, cy - 7);

            // Celdas con fondo según cuánto consumen (como el sombreado del Administrador de tareas)
            Cell(g, snap.CpuReady ? Pct(a.Cpu) : "…", snap.CpuReady ? a.Cpu / 40 : 0, cols.Cpu, cols.WCpu, y, rowH, fv, _sort == AppSort.Cpu);
            Cell(g, Mem(a.PrivateBytes), a.PrivateBytes / (1.5 * 1024 * 1024 * 1024), cols.Mem, cols.WMem, y, rowH, fv, _sort == AppSort.Memory);
            Cell(g, a.Gpu is double ag ? Pct(ag) : "—", (a.Gpu ?? 0) / 40, cols.Gpu, cols.WGpu, y, rowH, fv, _sort == AppSort.Gpu);
        }
    }

    private string? CulpritText() => _culprit is { } c
        ? $"Calentando: {c.Name} · {(c.Gpu ? "GPU" : "CPU")} {Num.Int(c.Share)} % → {Num.Int(c.Temp)} °C"
        : null;

    /// <summary>Línea de los vigilados (Acer, wlanext). Con <paramref name="always"/> sale aunque todo esté bien.</summary>
    private (string? Text, bool Alarm) WatchText(AppSnapshot snap, bool always)
    {
        if (snap.Watched is not { Count: > 0 } ws) return (null, false);
        var acer = ws.Where(x => x.Name.StartsWith("acer", StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.Handles).FirstOrDefault();
        var wlan = ws.FirstOrDefault(x => x.Name.Equals("wlanext.exe", StringComparison.OrdinalIgnoreCase));
        bool acerBad = acer is not null && (acer.Handles >= WatchHandles || _leaks.Leaks.ContainsKey("watch:" + acer.Name));
        bool wlanBad = wlan is not null && (wlan.PrivateBytes >= WatchBytes || _leaks.Leaks.ContainsKey("watch:" + wlan.Name));
        if (!always && !acerBad && !wlanBad) return (null, false);
        var parts = new List<string>();
        if (acer is not null && (always || acerBad))
            parts.Add($"{AppGrouper.Pretty(acer.Name)}: {Handles(acer.Handles)} identificadores" + (acerBad ? " (fuga)" : ""));
        if (wlan is not null && (always || wlanBad))
            parts.Add($"wlanext: {Mem(wlan.PrivateBytes)}" + (wlanBad ? " (fuga)" : ""));
        return ("Vigilados: " + string.Join(" · ", parts), acerBad || wlanBad);
    }

    private static string LeakShort(LeakInfo l) =>
        (l.GrowthBytes > 0 ? "+" + Mem(l.GrowthBytes) : "+" + Handles(l.GrowthHandles) + " id.") + $" en {Num.Int(l.Minutes)} min";

    private static string Handles(long n) => n >= 1_000_000 ? Num.Dec1(n / 1e6) + " M" : n >= 10_000 ? Num.Int(n / 1000.0) + " mil" : Num.Int(n);

    private void Header(Graphics g, DrawnPanel panel, string text, AppSort sort, float x, float width, float y, float h, Font f)
    {
        bool on = _sort == sort;
        string label = on ? text + " ▾" : text;
        var sz = g.MeasureString(label, f);
        using var b = new SolidBrush(on ? Gfx.Text : Gfx.Dim);
        g.DrawString(label, f, b, x + width - sz.Width - 6, y + 7);
        if (on) using (var a = new SolidBrush(MainForm.AccentColor)) g.FillRectangle(a, x + width - sz.Width - 2, y + h - 2, sz.Width - 8, 2);
        panel.Hit(new RectangleF(x, y, width, h), () =>
        {
            if (_sort == sort) return;
            _sort = sort;
            // Reordena ya con la siguiente lectura (en 1 s como mucho).
            _ticks = SampleEverySeconds - 1;
            _invalidate();
        });
    }

    private static void Cell(Graphics g, string text, double level, float x, float width, float y, float h, Font f, bool sorted)
    {
        int alpha = (int)Math.Round(Math.Clamp(level, 0, 1) * 70);
        if (alpha > 3)
            using (var fill = new SolidBrush(Color.FromArgb(alpha, Gfx.Heat(64))))
                g.FillRectangle(fill, x + 2, y + 3, width - 4, h - 6);
        var sz = g.MeasureString(text, f);
        using var b = new SolidBrush(sorted ? Gfx.Text : Gfx.Muted);
        g.DrawString(text, f, b, x + width - sz.Width - 6, y + (h - sz.Height) / 2);
    }

    private static string Pct(double v) => v < .05 ? "0 %" : Num.Dec1(v) + " %";

    private static string Mem(long bytes)
    {
        double mb = bytes / (1024.0 * 1024);
        return mb < 1000 ? Num.Dec1(mb) + " MB" : Num.Dec2(mb / 1024) + " GB";
    }
}
