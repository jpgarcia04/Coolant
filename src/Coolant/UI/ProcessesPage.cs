using System.Diagnostics;
using Coolant.Hardware;
using Coolant.Platform;

namespace Coolant.UI;

/// <summary>
/// Pestaña Procesos: las apps que más consumen, con las cifras del Administrador de tareas (CPU, memoria privada y GPU),
/// agrupadas por app y sin los procesos de Windows (ver <see cref="AppGrouper"/>). No consulta el firmware ni WMI.
///
/// Coste: solo existe con la pestaña visible. Entonces lee la lista de procesos cada 2 s (una llamada a Windows) y
/// suelta todo al salir de la pestaña o al ocultar la ventana, así que con la ventana en otra pestaña o cerrada no gasta
/// nada. La GPU por proceso sale de los contadores que la ventana ya lee cada segundo para el Inicio.
/// coolant.log apunta al abrirla lo que cuesta, y cada 5 min, mientras está abierta, cuánto tarda cada lectura.
/// </summary>
internal sealed class ProcessesPage
{
    private const int MinRows = 10, MaxRows = 15;
    private const int SampleEverySeconds = 2;

    private readonly Action _invalidate;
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
        Sample(null);
    }

    /// <summary>Al salir de la pestaña o al ocultar la ventana: se suelta todo.</summary>
    public void Release()
    {
        if (_table is null) return;
        _table.Dispose();
        _table = null;
        _grouper = null;
        _snap = null;
    }

    /// <summary>Cada segundo con la pestaña visible (temporizador de estadísticas de la ventana); lee cada 2 s.</summary>
    public void Tick(IReadOnlyDictionary<int, double>? gpuByPid)
    {
        if (_table is null) return;
        if (++_ticks < SampleEverySeconds) { _invalidate(); return; } // los totales del equipo, cada segundo
        _ticks = 0;
        Sample(gpuByPid);
    }

    private void Sample(IReadOnlyDictionary<int, double>? gpuByPid)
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
                    t.HasWindow, t.PathOf, t.Describe, gpuByPid, _sort, MaxRows);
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

    private static readonly Color[] Badges =
        [Gfx.C(0x4FD8EB), Gfx.C(0xFFB547), Gfx.C(0xB59CFF), Gfx.C(0x6FDB8F), Gfx.C(0xFF7AA8), Gfx.C(0xFF8A4C), Gfx.C(0x7AA8FF)];

    public void Draw(Graphics g, RectangleF r, DrawnPanel panel)
    {
        g.Clear(Gfx.Bg);
        using var fh = Gfx.F(Gfx.Display, 22f);
        using var fs = Gfx.F(Gfx.Ui, 13f);
        using var fn = Gfx.F(Gfx.Ui, 13.5f, FontStyle.Bold);
        using var fv = Gfx.F(Gfx.Ui, 13f, FontStyle.Bold);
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

        var card = new RectangleF(m, 100, w, Math.Max(200, r.Height - 100 - 56));
        using (var path = Gfx.Rounded(card, 10))
        using (var pb = new SolidBrush(Gfx.Panel))
        using (var lp = new Pen(Gfx.Line))
        {
            g.FillPath(pb, path);
            g.DrawPath(lp, path);
        }

        // Columnas (derecha a izquierda): GPU, Memoria, CPU
        float pad = 18, colCpu = 78, colMem = 112, colGpu = 74;
        float xGpu = card.Right - pad - colGpu, xMem = xGpu - colMem, xCpu = xMem - colCpu;
        float headY = card.Y + 12, headH = 30;
        Header(g, panel, "CPU", AppSort.Cpu, xCpu, colCpu, headY, headH, fsm);
        Header(g, panel, "Memoria", AppSort.Memory, xMem, colMem, headY, headH, fsm);
        Header(g, panel, "GPU", AppSort.Gpu, xGpu, colGpu, headY, headH, fsm);
        g.DrawString("App", fsm, db, card.X + pad, headY + 7);
        using (var lp = new Pen(Gfx.Line)) g.DrawLine(lp, card.X + 1, headY + headH + 4, card.Right - 1, headY + headH + 4);

        float listTop = headY + headH + 8, listH = card.Bottom - 10 - listTop;
        if (_snap is not { } snap)
        {
            string msg = _failed ? "Windows no dio la lista de procesos. Se vuelve a intentar en 2 s." : "Leyendo procesos…";
            g.DrawString(msg, fs, mb, card.X + pad, listTop + 12);
            return;
        }
        int fit = Math.Clamp((int)(listH / 40), MinRows, MaxRows);
        float rowH = Math.Min(44, listH / Math.Max(MinRows, Math.Min(fit, snap.Apps.Count)));
        int shown = Math.Min(snap.Apps.Count, fit);
        for (int i = 0; i < shown; i++)
        {
            var a = snap.Apps[i];
            float y = listTop + i * rowH, cy = y + rowH / 2;
            if (i > 0) using (var lp = new Pen(Color.FromArgb(120, Gfx.Line))) g.DrawLine(lp, card.X + pad, y, card.Right - pad, y);

            // Monograma
            float bs = Math.Min(26, rowH - 10);
            var badge = new RectangleF(card.X + pad, cy - bs / 2, bs, bs);
            var bc = Badges[(int)((uint)StableHash(a.Key) % Badges.Length)];
            using (var bp = Gfx.Rounded(badge, 6))
            using (var bf = new SolidBrush(Color.FromArgb(38, bc)))
            using (var bl = new Pen(Color.FromArgb(110, bc)))
            {
                g.FillPath(bf, bp);
                g.DrawPath(bl, bp);
            }
            string letter = a.Name.Length > 0 ? char.ToUpperInvariant(a.Name[0]).ToString() : "?";
            Gfx.Center(g, letter, fsm, bc, badge.X + bs / 2, cy - 7);

            // Nombre, número de procesos y si va en segundo plano
            float nx = badge.Right + 12, nmax = xCpu - 12 - nx;
            string count = a.Count > 1 ? $" ({a.Count})" : "";
            string extra = a.HasWindow ? "" : "  en segundo plano";
            string name = MainForm.FitText(g, a.Name, fn, Math.Max(40, nmax - g.MeasureString(count + extra, fsm).Width));
            var ns = g.MeasureString(name, fn);
            g.DrawString(name, fn, tb, nx, cy - ns.Height / 2);
            float after = nx + ns.Width - 4;
            if (count.Length > 0) { g.DrawString(count, fs, mb, after, cy - ns.Height / 2 + 1); after += g.MeasureString(count, fs).Width - 4; }
            if (extra.Length > 0 && after + g.MeasureString(extra, fsm).Width < xCpu - 8) g.DrawString(extra, fsm, db, after, cy - 7);

            // Celdas con fondo según cuánto consumen (como el sombreado del Administrador de tareas)
            Cell(g, snap.CpuReady ? Pct(a.Cpu) : "…", snap.CpuReady ? a.Cpu / 40 : 0, xCpu, colCpu, y, rowH, fv, _sort == AppSort.Cpu);
            Cell(g, Mem(a.PrivateBytes), a.PrivateBytes / (1.5 * 1024 * 1024 * 1024), xMem, colMem, y, rowH, fv, _sort == AppSort.Memory);
            Cell(g, a.Gpu is double ag ? Pct(ag) : "—", (a.Gpu ?? 0) / 40, xGpu, colGpu, y, rowH, fv, _sort == AppSort.Gpu);
        }
        if (shown == 0) g.DrawString("Ninguna app consumiendo ahora mismo.", fs, mb, card.X + pad, listTop + 12);

        // Pie: lo escondido, para que las cuentas cuadren con el Administrador de tareas
        string foot = $"Ocultos: Windows y servicios ({snap.HiddenCount} procesos), " +
                      (snap.CpuReady ? $"{Pct(snap.HiddenCpu)} de CPU y " : "") + $"{Mem(snap.HiddenBytes)}";
        g.DrawString(MainForm.FitText(g, foot, fsm, w), fsm, db, m, card.Bottom + 12);
    }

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

    /// <summary>Hash estable entre ejecuciones (string.GetHashCode cambia en cada arranque): el color de cada app no salta.</summary>
    private static int StableHash(string s)
    {
        unchecked
        {
            int h = 23;
            foreach (char ch in s.ToLowerInvariant()) h = h * 31 + ch;
            return h;
        }
    }
}
