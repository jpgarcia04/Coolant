using System.Diagnostics;
using System.Drawing.Drawing2D;
using Coolant.Hardware;
using Coolant.History;

namespace Coolant.UI;

/// <summary>
/// Pestaña Historial: lo que anotó la caja negra, dibujado a mano como el resto. Los datos solo se leen al abrir la
/// pestaña (unos 270 KB) y se sueltan al salir de ella o al ocultar la ventana, así que con Coolant en la bandeja no
/// ocupa nada. Mientras está abierta se vuelve a leer cada minuto para ir añadiendo lo nuevo.
/// Tres franjas sobre el mismo eje de tiempo: temperaturas, uso de CPU y RAM, y RPM (solo existen de los ratos con la
/// ventana abierta), más una tira con lo que hacía Coolant (curva, manual, NitroSense abierto, aviso de EC). Los huecos
/// (Coolant cerrado, portátil suspendido o apagado) se ven rayados. Clic o arrastre sobre la gráfica: valores de ese momento.
/// </summary>
internal sealed class HistoryPage
{
    private static readonly (string Label, int Hours)[] Ranges = [("1 h", 1), ("6 h", 6), ("24 h", 24), ("48 h", 48)];
    private const int MaxRpm = 8500; // tope de la gráfica: al 100 % se han visto 8075 rpm (CPU) y 7435 (GPU)
    private const int GapSeconds = 45; // filas cada 10 s: más de 45 s sin filas es un hueco de verdad
    private static readonly TimeSpan ReloadEvery = TimeSpan.FromMinutes(1);

    private static readonly Color CpuColor = Gfx.C(0xFFB547), GpuColor = Gfx.C(0x4FD8EB), EcColor = Gfx.C(0xFF5A36),
        RamColor = Gfx.C(0xB59CFF), LoadColor = Gfx.C(0x9AA4B0);

    private readonly BlackBoxReader _source;
    private readonly Action _invalidate;
    private readonly Action _export;
    private BlackBoxRecord[]? _rows; // se reutiliza al releer; null = pestaña cerrada
    private int _count;              // filas válidas al principio de _rows
    private DateTime _loadedAt;
    private int _hours = 1;
    private uint? _cursor; // segundos Unix del punto elegido

    /// <summary>Rellena el buffer (lo crea o reutiliza) y devuelve cuántas filas válidas hay.</summary>
    public delegate int BlackBoxReader(ref BlackBoxRecord[]? buffer);

    public HistoryPage(BlackBoxReader source, Action invalidate, Action export)
    {
        _source = source;
        _invalidate = invalidate;
        _export = export;
    }

    public bool Loaded => _rows is not null;

    /// <summary>Lee la caja negra (al abrir la pestaña). Apunta en coolant.log cuánto tarda y cuánta RAM cuesta.</summary>
    public void Load() => Read(log: true);

    private void Read(bool log)
    {
        long before = log ? PrivateMb() : 0;
        var sw = Stopwatch.StartNew();
        _count = _source(ref _rows);
        _loadedAt = DateTime.Now;
        if (log) FanWatchdog.Log($"historial: vista abierta: {_count} filas en {sw.Elapsed.TotalMilliseconds:F0} ms, " +
                                 $"RAM privada {before} → {PrivateMb()} MB");
        _invalidate();
    }

    /// <summary>Cada lectura de Coolant (2 s): si pasó un minuto, se relee (en el mismo buffer) para añadir lo nuevo.</summary>
    public void Tick()
    {
        if (_rows is not null && DateTime.Now - _loadedAt >= ReloadEvery) Read(log: false);
    }

    public void Release()
    {
        _rows = null;
        _count = 0;
        _cursor = null;
    }

    private static long PrivateMb()
    {
        using var me = Process.GetCurrentProcess();
        return me.PrivateMemorySize64 / (1024 * 1024);
    }

    // ── Dibujo ────────────────────────────────────────────────────────────────────

    /// <summary>Resumen de las filas que caen en una columna de píxeles.</summary>
    private struct Col
    {
        public bool Any;
        public uint First, Last;
        public int Cpu, Gpu, CpuRpm, GpuRpm, LoadN, Ram;
        public double LoadSum;
        public byte Flags, Mode;
    }

    public void Draw(Graphics g, RectangleF r, DrawnPanel panel)
    {
        g.Clear(Gfx.Bg);
        using var fh = Gfx.F(Gfx.Display, 22f);
        using var fp = Gfx.F(Gfx.Ui, 13f, FontStyle.Bold);
        using var fs = Gfx.F(Gfx.Ui, 13f);
        using var fsm = Gfx.F(Gfx.Ui, 11.5f, FontStyle.Bold);
        using var tb = new SolidBrush(Gfx.Text);
        using var mb = new SolidBrush(Gfx.Muted);
        using var db = new SolidBrush(Gfx.Dim);
        float m = 24, w = r.Width - 2 * m;
        g.DrawString("Historial", fh, tb, m, 22);
        float px = m + g.MeasureString("Historial", fh).Width + 24;
        foreach (var (label, hours) in Ranges)
        {
            int h = hours;
            px = MainForm.Pill(g, panel, label, fp, px, 22, _hours == h, () => { _hours = h; _cursor = null; _invalidate(); }) + 8;
        }
        var ex = g.MeasureString("Exportar CSV", fp).Width + 20;
        if (r.Width - m - ex > px + 16) MainForm.Pill(g, panel, "Exportar CSV", fp, r.Width - m - ex, 22, false, _export);

        var rows = new ReadOnlySpan<BlackBoxRecord>(_rows ?? [], 0, _rows is null ? 0 : _count);
        uint end = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), span = (uint)(_hours * 3600), start = end - span;
        int lo = LowerBound(rows, start);

        // Resumen del rango
        string summary;
        if (lo >= rows.Length)
            summary = rows.IsEmpty
                ? "Aún no hay nada anotado. Coolant apunta cada 10 s lo que ya lee (también en la bandeja) y guarda las últimas 48 h."
                : "Nada anotado en este rango (Coolant cerrado o el portátil apagado o suspendido).";
        else summary = Summary(rows, lo);
        BlackBoxRecord? picked = null;
        if (_cursor is uint cur && cur >= start && cur <= end && Nearest(rows, cur) is { } near
            && Math.Abs((long)near.Time - cur) <= Math.Max(GapSeconds, 2.0 * span / Math.Max(1, r.Width)))
            picked = near;
        // Con un momento elegido, esta línea enseña sus valores en vez del resumen.
        g.DrawString(MainForm.FitText(g, picked is { } pk ? Readout(pk) : summary, fs, w), fs, picked is null ? mb : tb, m, 68);

        // Tarjeta con las gráficas
        var card = new RectangleF(m, 100, w, Math.Max(360, r.Height - 100 - 20));
        using (var path = Gfx.Rounded(card, 10))
        using (var pb = new SolidBrush(Gfx.Panel))
        using (var lp = new Pen(Gfx.Line))
        {
            g.FillPath(pb, path);
            g.DrawPath(lp, path);
        }
        float left = card.X + 56, right = card.Right - 20, top = card.Y + 44, bottom = card.Bottom - 58;
        float plotW = Math.Max(10, right - left), plotH = bottom - top;
        float stripH = 12, gapLane = 30, free = plotH - stripH - 3 * gapLane;
        var temp = new RectangleF(left, top, plotW, free * .5f);
        var use = new RectangleF(left, temp.Bottom + gapLane, plotW, free * .28f);
        var rpm = new RectangleF(left, use.Bottom + gapLane, plotW, free * .22f);
        var strip = new RectangleF(left, rpm.Bottom + gapLane, plotW, stripH);

        // Columnas: cada píxel resume las filas que le caen
        int n = Math.Max(1, (int)plotW);
        var cols = new Col[n];
        for (int i = lo; i < rows.Length; i++)
        {
            var row = rows[i];
            if (row.Time > end) break;
            int c = Math.Clamp((int)((row.Time - start) / (double)span * n), 0, n - 1);
            ref var col = ref cols[c];
            if (!col.Any) col = new Col { Any = true, First = row.Time, Cpu = -1, Gpu = -1, CpuRpm = -1, GpuRpm = -1, Ram = -1 };
            col.Last = row.Time;
            if (row.CpuTemp != BlackBoxRecord.None) col.Cpu = Math.Max(col.Cpu, row.CpuTemp);
            if (row.GpuTemp is not BlackBoxRecord.None and > 0) col.Gpu = Math.Max(col.Gpu, row.GpuTemp); // 0 = NVIDIA en reposo
            if (row.CpuRpm != BlackBoxRecord.NoRpm) col.CpuRpm = Math.Max(col.CpuRpm, row.CpuRpm);
            if (row.GpuRpm != BlackBoxRecord.NoRpm) col.GpuRpm = Math.Max(col.GpuRpm, row.GpuRpm);
            if (row.CpuLoad != BlackBoxRecord.None) { col.LoadSum += row.CpuLoad; col.LoadN++; }
            if (row.Ram != BlackBoxRecord.None) col.Ram = row.Ram;
            col.Flags |= row.Flags;
            col.Mode = row.FanMode;
        }

        // Huecos (rayados, en todas las franjas)
        using (var hatch = new HatchBrush(HatchStyle.WideUpwardDiagonal, Color.FromArgb(22, Gfx.Text), Color.Transparent))
        {
            int prev = -1;
            uint prevTime = start;
            for (int c = 0; c <= n; c++)
            {
                bool last = c == n;
                if (!last && !cols[c].Any) continue;
                uint t = last ? end : cols[c].First;
                if (t - prevTime > GapSeconds && c - prev > 1)
                    g.FillRectangle(hatch, left + prev + 1, top, c - prev - 1, strip.Bottom - top);
                if (!last) { prev = c; prevTime = cols[c].Last; }
            }
        }

        // Ejes, rejilla y leyendas
        using var grid = new Pen(Gfx.Line);
        Lane(g, temp, [40, 60, 80, 100], 20, 105, grid, fsm, db);
        Lane(g, use, [50, 100], 0, 100, grid, fsm, db);
        Lane(g, rpm, [4000, 8000], 0, MaxRpm, grid, fsm, db);
        using (var dash = new Pen(Color.FromArgb(90, EcColor)) { DashStyle = DashStyle.Dash })
        {
            float y90 = Y(temp, FanGuard.MaxCpuTempManual, 20, 105);
            g.DrawLine(dash, left, y90, right, y90);
        }
        float lgx = left;
        foreach (var (label, color) in new[] { ("CPU °C", CpuColor), ("GPU °C", GpuColor) }) lgx = Legend(g, label, color, fsm, lgx, card.Y + 16) + 16;
        if (lgx + 300 < right) g.DrawString("a trazos: 90 °C, límite de Coolant en manual y curva", fsm, db, lgx + 8, card.Y + 16);
        float ux = Legend(g, "Uso de CPU %", LoadColor, fsm, left, use.Y - 22, filled: true) + 16;
        Legend(g, "RAM %", RamColor, fsm, ux, use.Y - 22);
        float rx = Legend(g, "Ventilador CPU rpm", CpuColor, fsm, left, rpm.Y - 22) + 16;
        rx = Legend(g, "Ventilador GPU rpm", GpuColor, fsm, rx, rpm.Y - 22) + 16;
        if (rx + 260 < right) g.DrawString("(solo de los ratos con la ventana abierta)", fsm, db, rx, rpm.Y - 22);

        // Uso de CPU como área, el resto como líneas
        Area(g, cols, use, n, c => c.LoadN == 0 ? null : c.LoadSum / c.LoadN, 0, 100, Color.FromArgb(70, LoadColor));
        Line(g, cols, use, n, c => c.Ram < 0 ? null : c.Ram, 0, 100, RamColor, 1.4f);
        Line(g, cols, temp, n, c => c.Gpu < 0 ? null : c.Gpu, 20, 105, GpuColor, 1.8f);
        Line(g, cols, temp, n, c => c.Cpu < 0 ? null : c.Cpu, 20, 105, CpuColor, 1.8f);
        Line(g, cols, rpm, n, c => c.GpuRpm < 0 ? null : c.GpuRpm, 0, MaxRpm, GpuColor, 1.4f);
        Line(g, cols, rpm, n, c => c.CpuRpm < 0 ? null : c.CpuRpm, 0, MaxRpm, CpuColor, 1.4f);

        // Tira de Coolant: qué hacía en cada momento
        using (var bg = new SolidBrush(Gfx.Track)) g.FillRectangle(bg, strip);
        for (int c = 0; c < n; c++)
        {
            if (!cols[c].Any) continue;
            var col = cols[c];
            Color? k = (col.Flags & (BlackBox.FlagEcSuspect | BlackBox.FlagReadError)) != 0 ? EcColor
                : (col.Flags & BlackBox.FlagNitroSense) != 0 ? Gfx.Dim
                : col.Mode == BlackBox.FanCurve ? MainForm.AccentColor
                : col.Mode == BlackBox.FanManual ? CpuColor
                : col.Mode == BlackBox.FanCurvePaused ? Color.FromArgb(120, MainForm.AccentColor) : null;
            if (k is Color kc) using (var b = new SolidBrush(kc)) g.FillRectangle(b, left + c, strip.Y, 1.2f, strip.Height);
            if ((col.Flags & BlackBox.FlagStart) != 0) using (var p = new Pen(Gfx.Text)) g.DrawLine(p, left + c, strip.Y - 3, left + c, strip.Bottom + 3);
        }
        var cw = g.MeasureString("Coolant", fsm);
        g.DrawString("Coolant", fsm, db, left - cw.Width - 6, strip.Y + (strip.Height - cw.Height) / 2);
        float sx = left;
        foreach (var (label, color) in new[] { ("Curva", MainForm.AccentColor), ("Manual", CpuColor), ("NitroSense abierto", Gfx.Dim), ("EC: aviso o error", EcColor) })
            sx = Legend(g, label, color, fsm, sx, strip.Bottom + 28, filled: true) + 14;
        foreach (var tail in new[] { "| arranque · rayado: sin datos · clic en la gráfica: valores de ese momento", "| arranque · rayado: sin datos", "" })
            if (sx + g.MeasureString(tail, fsm).Width < right) { g.DrawString(tail, fsm, db, sx, strip.Bottom + 28); break; }

        TimeAxis(g, temp, start, span, fsm, db, strip.Bottom);

        // Cursor: clic o arrastre elige un momento
        panel.Hit(new RectangleF(left, top, plotW, strip.Bottom - top), click: () => { }, drag: x =>
        {
            _cursor = start + (uint)(Math.Clamp((x - left) / plotW, 0, 1) * span);
            _invalidate();
        });
        if (picked is { } pt)
        {
            float cx = left + Math.Clamp(((long)pt.Time - start) / (float)span, 0, 1) * plotW;
            using var p = new Pen(Color.FromArgb(160, Gfx.Text));
            g.DrawLine(p, cx, top, cx, strip.Bottom);
        }
    }

    private static string Summary(ReadOnlySpan<BlackBoxRecord> rows, int lo)
    {
        int cpu = -1, gpu = -1, ec = 0; uint cpuAt = 0, gpuAt = 0; double load = 0; int loadN = 0;
        bool inEc = false;
        for (int i = lo; i < rows.Length; i++)
        {
            var r = rows[i];
            if (r.CpuTemp != BlackBoxRecord.None && r.CpuTemp > cpu) { cpu = r.CpuTemp; cpuAt = r.Time; }
            if (r.GpuTemp is not BlackBoxRecord.None and > 0 && r.GpuTemp > gpu) { gpu = r.GpuTemp; gpuAt = r.Time; }
            if (r.CpuLoad != BlackBoxRecord.None) { load += r.CpuLoad; loadN++; }
            bool e = r.Has(BlackBox.FlagEcSuspect);
            if (e && !inEc) ec++;
            inEc = e;
        }
        var parts = new List<string>();
        if (cpu >= 0) parts.Add($"CPU máx {cpu} °C ({Clock(cpuAt)})");
        // Cuánto duró: unos segundos a 90-99 °C al abrir un juego es el turbo, no un problema (docs/curvas.md).
        var (hot, longest) = HotStreaks.Cpu(rows, lo, FanGuard.MaxCpuTempManual, GapSeconds);
        if (hot > 0) parts.Add($"≥{FanGuard.MaxCpuTempManual} °C: {(hot == 1 ? "1 rato" : $"{hot} ratos")}, el más largo ≤{Dur(longest)}");
        if (gpu >= 0) parts.Add($"GPU máx {gpu} °C ({Clock(gpuAt)})");
        if (loadN > 0) parts.Add($"uso medio {load / loadN:F0} %");
        parts.Add(ec == 0 ? "sin avisos de EC" : ec == 1 ? "1 aviso de EC" : $"{ec} avisos de EC");
        return string.Join(" · ", parts);
    }

    private static string Dur(int seconds) => seconds < 120 ? $"{seconds} s" : $"{seconds / 60} min";

    private static string Readout(BlackBoxRecord r)
    {
        var t = r.LocalTime;
        var parts = new List<string> { t.Date == DateTime.Today ? t.ToString("HH:mm:ss") : t.ToString("dd/MM HH:mm:ss") };
        if (r.CpuTemp != BlackBoxRecord.None) parts.Add($"CPU {r.CpuTemp} °C");
        if (r.GpuTemp != BlackBoxRecord.None) parts.Add(r.GpuTemp == 0 ? "GPU en reposo" : $"GPU {r.GpuTemp} °C");
        if (r.CpuLoad != BlackBoxRecord.None) parts.Add($"uso {r.CpuLoad} %");
        if (r.Ram != BlackBoxRecord.None) parts.Add($"RAM {r.Ram} %");
        if (r.CpuRpm != BlackBoxRecord.NoRpm || r.GpuRpm != BlackBoxRecord.NoRpm)
            parts.Add($"{Rpm(r.CpuRpm)} / {Rpm(r.GpuRpm)} rpm");
        if (r.Profile != BlackBoxRecord.None) parts.Add(TrayContext.ProfileName((PerformanceProfile)r.Profile));
        parts.Add(r.FanMode switch
        {
            BlackBox.FanManual => $"manual {r.FanPercent} %",
            BlackBox.FanCurve => $"curva {r.FanPercent} %",
            BlackBox.FanCurvePaused => "curva en pausa",
            _ => "ventiladores auto",
        });
        if (r.Has(BlackBox.FlagEcSuspect)) parts.Add("EC sospechoso");
        if (r.Has(BlackBox.FlagNitroSense)) parts.Add("NitroSense abierto");
        if (r.Has(BlackBox.FlagReadError)) parts.Add("error al leer el firmware");
        return string.Join(" · ", parts);

        static string Rpm(ushort v) => v == BlackBoxRecord.NoRpm ? "–" : v.ToString();
    }

    private static string Clock(uint unix)
    {
        var t = DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime;
        return t.Date == DateTime.Today ? t.ToString("HH:mm") : t.Date == DateTime.Today.AddDays(-1) ? $"ayer {t:HH:mm}" : t.ToString("dd/MM HH:mm");
    }

    private static float Y(RectangleF lane, double v, double min, double max) =>
        lane.Bottom - (float)((Math.Clamp(v, min, max) - min) / (max - min)) * lane.Height;

    private static void Lane(Graphics g, RectangleF lane, int[] ticks, double min, double max, Pen grid, Font f, Brush b)
    {
        g.DrawLine(grid, lane.X, lane.Bottom, lane.Right, lane.Bottom);
        foreach (int t in ticks)
        {
            float y = Y(lane, t, min, max);
            g.DrawLine(grid, lane.X, y, lane.Right, y);
            string s = t >= 1000 ? $"{t / 1000}k" : t.ToString();
            var sz = g.MeasureString(s, f);
            g.DrawString(s, f, b, lane.X - sz.Width - 6, y - sz.Height / 2);
        }
    }

    private static float Legend(Graphics g, string label, Color color, Font f, float x, float y, bool filled = false, bool swatch = true)
    {
        if (swatch)
        {
            using var b = new SolidBrush(color);
            if (filled) g.FillRectangle(b, x, y + 4, 10, 8);
            else g.FillRectangle(b, x, y + 7, 12, 2.5f);
            x += 16;
        }
        using var tb = new SolidBrush(Gfx.Muted);
        g.DrawString(label, f, tb, x, y);
        return x + g.MeasureString(label, f).Width;
    }

    /// <summary>Línea por columnas; se corta en los huecos de más de GapSeconds.</summary>
    private static void Line(Graphics g, Col[] cols, RectangleF lane, int n, Func<Col, double?> value,
        double min, double max, Color color, float width)
    {
        using var pen = new Pen(color, width) { LineJoin = LineJoin.Round };
        var pts = new List<PointF>();
        uint lastTime = 0;
        for (int c = 0; c < n; c++)
        {
            if (!cols[c].Any) continue;
            var v = value(cols[c]);
            bool gap = pts.Count > 0 && cols[c].First - lastTime > GapSeconds;
            if (v is null || gap) { Flush(); if (v is null) continue; }
            pts.Add(new PointF(lane.X + c + .5f, Y(lane, v.Value, min, max)));
            lastTime = cols[c].Last;
        }
        Flush();

        void Flush()
        {
            if (pts.Count >= 2) g.DrawLines(pen, pts.ToArray());
            else if (pts.Count == 1) using (var b = new SolidBrush(color)) g.FillEllipse(b, pts[0].X - width, pts[0].Y - width, 2 * width, 2 * width);
            pts.Clear();
        }
    }

    /// <summary>Área por columnas, como un polígono por tramo seguido (se corta en los huecos).</summary>
    private static void Area(Graphics g, Col[] cols, RectangleF lane, int n, Func<Col, double?> value,
        double min, double max, Color color)
    {
        using var b = new SolidBrush(color);
        var pts = new List<PointF>();
        uint lastTime = 0;
        for (int c = 0; c < n; c++)
        {
            if (!cols[c].Any) continue;
            var v = value(cols[c]);
            bool gap = pts.Count > 0 && cols[c].First - lastTime > GapSeconds;
            if (v is null || gap) { Flush(); if (v is null) continue; }
            float y = Y(lane, v.Value, min, max);
            // Escalón: el valor dura hasta la columna siguiente (en rangos cortos hay menos filas que píxeles).
            if (pts.Count > 0) pts.Add(new PointF(lane.X + c, pts[^1].Y));
            pts.Add(new PointF(lane.X + c, y));
            pts.Add(new PointF(lane.X + c + 1, y));
            lastTime = cols[c].Last;
        }
        Flush();

        void Flush()
        {
            if (pts.Count >= 2)
            {
                pts.Add(new PointF(pts[^1].X, lane.Bottom));
                pts.Add(new PointF(pts[0].X, lane.Bottom));
                g.FillPolygon(b, pts.ToArray());
            }
            pts.Clear();
        }
    }

    private void TimeAxis(Graphics g, RectangleF lane, uint start, uint span, Font f, Brush b, float bottom)
    {
        int step = _hours switch { 1 => 600, 6 => 3600, 24 => 4 * 3600, _ => 8 * 3600 };
        // Las marcas caen en horas redondas de la hora local.
        long offset = (long)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalSeconds;
        long first = ((start + offset) / step + 1) * step - offset;
        using var faint = new Pen(Color.FromArgb(60, Gfx.Line));
        for (long t = first; t < start + span; t += step)
        {
            float x = lane.X + (t - start) / (float)span * lane.Width;
            g.DrawLine(faint, x, lane.Y, x, bottom);
            var lt = DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime;
            // La app va con InvariantGlobalization: los días, a mano en español.
            string s = lt.Hour == 0 && lt.Minute == 0 && _hours >= 24 ? $"{Days[(int)lt.DayOfWeek]} {lt.Day}" : lt.ToString("HH:mm");
            var sz = g.MeasureString(s, f);
            g.DrawString(s, f, b, x - sz.Width / 2, bottom + 4);
        }
    }

    private static readonly string[] Days = ["dom", "lun", "mar", "mié", "jue", "vie", "sáb"];

    private static int LowerBound(ReadOnlySpan<BlackBoxRecord> rows, uint t)
    {
        int lo = 0, hi = rows.Length;
        while (lo < hi) { int mid = (lo + hi) / 2; if (rows[mid].Time < t) lo = mid + 1; else hi = mid; }
        return lo;
    }

    private static BlackBoxRecord? Nearest(ReadOnlySpan<BlackBoxRecord> rows, uint t)
    {
        if (rows.Length == 0) return null;
        int i = LowerBound(rows, t);
        if (i >= rows.Length) return rows[^1];
        if (i == 0) return rows[0];
        return t - rows[i - 1].Time <= rows[i].Time - t ? rows[i - 1] : rows[i];
    }
}
