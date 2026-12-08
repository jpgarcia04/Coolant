using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;

namespace BancoUi;

/// <summary>
/// Plan B: la pantalla de Inicio de la maqueta en WinForms, dibujada a mano con GDI+ (como G-Helper).
/// Para que gaste poco, lo que no se mueve se dibuja una vez en mapas de bits y, en cada fotograma
/// (30 por segundo), solo se repintan las tres zonas con turbina: los dos medidores y la gota.
/// </summary>
internal static class WinFormsDrawn
{
    public static void Run()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var metrics = new Metrics("winforms-dibujo");
        var ctx = new ApplicationContext();
        var form = new DrawnHomeForm();
        metrics.Built();
        form.Load += (_, _) => metrics.LaidOut();
        form.Shown += (_, _) =>
        {
            form.Update();
            metrics.FirstFrame();
            form.StartAnimation(); // las animaciones, después del primer pintado
            int second = 0;
            var clock = new Timer { Interval = 1000 };
            clock.Tick += (_, _) =>
            {
                switch (metrics.Tick(++second))
                {
                    case Step.CloseWindow:
                        form.Close(); form.Dispose(); form = null;
                        break;
                    case Step.Finish:
                        clock.Stop();
                        string summary = metrics.Save();
                        if (!Program.Auto) MessageBox.Show(summary, "Banco de pruebas");
                        ctx.ExitThread();
                        break;
                }
            };
            clock.Start();
        };
        form.Show();
        Application.Run(ctx);
    }
}

internal static class Gfx
{
    public static Color C(uint rgb, int a = 255) => Color.FromArgb(a, (int)(rgb >> 16) & 255, (int)(rgb >> 8) & 255, (int)rgb & 255);
    public static readonly Color Bg = C(0x0F1216), Bg2 = C(0x12161B), Panel = C(0x161A20), Raised = C(0x1D2229), Line = C(0x242A32),
        Text = C(0xE9EDF1), Muted = C(0x9AA4B0), Dim = C(0x76808C), Track = C(0x1A1F25), TickOff = C(0x262C34), Frost = C(0x4FD8EB);

    private static readonly (double t, Color c)[] Stops = { (40, C(0x4FD8EB)), (64, C(0xFFB547)), (86, C(0xFF5A36)) };
    public static Color Heat(double t)
    {
        if (t <= Stops[0].t) return Stops[0].c;
        for (int i = 1; i < Stops.Length; i++)
            if (t <= Stops[i].t)
            {
                double f = (t - Stops[i - 1].t) / (Stops[i].t - Stops[i - 1].t);
                Color a = Stops[i - 1].c, b = Stops[i].c;
                return Color.FromArgb((int)(a.R + (b.R - a.R) * f), (int)(a.G + (b.G - a.G) * f), (int)(a.B + (b.B - a.B) * f));
            }
        return Stops[^1].c;
    }

    // Fuentes de la marca, cargadas desde fonts/ (si faltan, Segoe UI).
    private static readonly PrivateFontCollection Pfc = new();
    public static readonly FontFamily Display, Ui;
    static Gfx()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "fonts");
        foreach (var f in new[] { "Unbounded-Regular.ttf", "Manrope-SemiBold.ttf", "Manrope-Bold.ttf" })
        {
            string p = Path.Combine(dir, f);
            if (File.Exists(p)) Pfc.AddFontFile(p);
        }
        Display = Find("Unbounded") ?? new FontFamily("Segoe UI");
        Ui = Find("Manrope") ?? new FontFamily("Segoe UI");
    }
    private static FontFamily Find(string prefix)
    {
        foreach (var fam in Pfc.Families) if (fam.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return fam;
        return null;
    }

    /// <summary>Turbina de cinco álabes, radio 50, centrada en (0, 0).</summary>
    public static readonly GraphicsPath Turbine = BuildTurbine();
    private static GraphicsPath BuildTurbine()
    {
        var blade = new PointF[] { new(0, -12), new(8, -14), new(16, -22), new(15, -46), new(25, -43), new(33, -31), new(31, -20), new(29.5f, -11), new(20, -6), new(11, -6), new(6, -6), new(2, -8), new(0, -12) };
        var path = new GraphicsPath(FillMode.Winding);
        for (int i = 0; i < 5; i++)
        {
            var pts = (PointF[])blade.Clone();
            using var m = new Matrix(); m.Rotate(i * 72); m.TransformPoints(pts);
            path.StartFigure(); path.AddBeziers(pts); path.CloseFigure();
        }
        path.AddEllipse(-11, -11, 22, 22);
        return path;
    }

    /// <summary>Gota del logo en un cuadro de 100×100.</summary>
    public static readonly GraphicsPath Drop = BuildDrop();
    private static GraphicsPath BuildDrop()
    {
        var p = new GraphicsPath();
        p.AddBezier(50, 5, 57, 18, 69, 31, 76.3f, 43.7f);
        p.AddArc(18, 30, 64, 64, -34.8f, 249.6f);
        p.AddBezier(23.7f, 43.7f, 31, 31, 43, 18, 50, 5);
        p.CloseFigure();
        return p;
    }

    /// <summary>Fuente en píxeles lógicos (96 ppp); el escalado por DPI lo hace la transformación.</summary>
    public static Font F(FontFamily fam, float px, FontStyle style = FontStyle.Regular) => new(fam, px, style, GraphicsUnit.Pixel);
    /// <summary>Escala de la pantalla (1 = 96 ppp, 1,5 = 150 %).</summary>
    public static float K = 1;

    public static void HighQuality(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.CompositingQuality = CompositingQuality.HighSpeed;
    }

    public static void Center(Graphics g, string s, Font f, Color c, float cx, float y)
    {
        using var b = new SolidBrush(c);
        var size = g.MeasureString(s, f, PointF.Empty, StringFormat.GenericTypographic);
        g.DrawString(s, f, b, cx - size.Width / 2, y, StringFormat.GenericTypographic);
    }

    public static GraphicsPath Rounded(RectangleF r, float rad)
    {
        var p = new GraphicsPath(); float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }
}

internal sealed class DrawnHomeForm : Form
{
    private readonly SimData _sim = new();
    private readonly HeroView _hero;
    private readonly InfoView _modules, _rail;
    private readonly Timer _data = new() { Interval = 500 }, _frames = new() { Interval = 33 };
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private double _last;

    public DrawnHomeForm()
    {
        Text = "Banco de pruebas: Coolant en WinForms dibujado";
        Gfx.K = DeviceDpi / 96f;
        int P(int v) => (int)(v * Gfx.K);
        ClientSize = new Size(P(1380), P(860)); MinimumSize = new Size(P(1100), P(680));
        StartPosition = FormStartPosition.CenterScreen; BackColor = Gfx.Bg;

        var bar = new InfoView(DrawBar) { Dock = DockStyle.Top, Height = P(56) };
        _rail = new InfoView(DrawRail) { Dock = DockStyle.Right, Width = P(296) };
        _modules = new InfoView(DrawModules) { Dock = DockStyle.Bottom, Height = P(214) };
        _hero = new HeroView(_sim) { Dock = DockStyle.Fill };
        Controls.Add(_hero); Controls.Add(_modules); Controls.Add(_rail); Controls.Add(bar);

        _data.Tick += (_, _) =>
        {
            _sim.Step();
            _cpuHist.Enqueue(_sim.Cpu); _gpuHist.Enqueue(_sim.Gpu);
            if (_cpuHist.Count > 60) { _cpuHist.Dequeue(); _gpuHist.Dequeue(); }
            _hero.DataChanged(); _rail.Invalidate(); };
        // Historial lleno desde el principio, para que las gráficas ocupen todo el ancho
        for (int i = 0; i < 60; i++) { _cpuHist.Enqueue(_sim.Cpu); _gpuHist.Enqueue(_sim.Gpu); }
        _data.Start();
        _frames.Tick += (_, _) =>
        {
            double now = _clock.Elapsed.TotalSeconds, dt = Math.Min(.1, now - _last); _last = now;
            _hero.Animate(dt);
        };
    }

    public void StartAnimation() { _last = _clock.Elapsed.TotalSeconds; _frames.Start(); }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _data.Stop(); _frames.Stop(); _data.Dispose(); _frames.Dispose();
        base.OnFormClosed(e);
    }

    private static void DrawBar(Graphics g, Rectangle r)
    {
        g.Clear(Gfx.Bg2);
        using var line = new Pen(Gfx.Line); g.DrawLine(line, 0, r.Bottom - 1, r.Right, r.Bottom - 1);
        var st = g.Save();
        g.TranslateTransform(18, 13); g.ScaleTransform(.3f, .3f);
        using (var p = new Pen(Gfx.Heat(56), 7)) g.DrawPath(p, Gfx.Drop);
        g.TranslateTransform(50, 62); g.ScaleTransform(.46f, .46f);
        using (var b = new SolidBrush(Gfx.Text)) g.FillPath(b, Gfx.Turbine);
        g.Restore(st);
        using var fw = Gfx.F(Gfx.Display, 17.3f); using var fn = Gfx.F(Gfx.Ui, 14.0f, FontStyle.Bold);
        using var tb = new SolidBrush(Gfx.Text); using var mb = new SolidBrush(Gfx.Muted);
        g.DrawString("coolant", fw, tb, 56, 17);
        float x = 200;
        foreach (var (n, on) in new[] { ("Inicio", true), ("Ventiladores", false), ("Modos", false), ("Batería", false) })
        {
            var w = g.MeasureString(n, fn).Width;
            g.DrawString(n, fn, on ? tb : mb, x, 18);
            if (on) using (var a = new SolidBrush(Gfx.Heat(56))) g.FillRectangle(a, x + 4, r.Bottom - 3, w - 8, 2);
            x += w + 26;
        }
    }

    private void DrawModules(Graphics g, Rectangle r)
    {
        g.Clear(Gfx.Bg);
        Color accent = Gfx.Heat(56);
        using var fleg = Gfx.F(Gfx.Ui, 12.5f, FontStyle.Bold);
        // Leyenda de los medidores, centrada encima de los módulos
        var legend = new[] { "Anillo exterior: temperatura", "Interior: uso", "Límite de protección", "La gota se llena con la RAM" };
        float total = 0; foreach (var l in legend) total += g.MeasureString(l, fleg).Width + 22;
        float lx = (r.Width - total) / 2;
        using (var mb0 = new SolidBrush(Gfx.Muted)) foreach (var l in legend) { g.DrawString(l, fleg, mb0, lx, 6); lx += g.MeasureString(l, fleg).Width + 22; }

        string[] titles = { "Perfil", "Ventiladores", "Batería", "Protección" };
        float w = (r.Width - 32 - 3 * 14) / 4f, top = 36;
        using var ft = new Font(Gfx.Ui, 15f, FontStyle.Bold, GraphicsUnit.Pixel); using var fbig = Gfx.F(Gfx.Display, 19f);
        using var fp = Gfx.F(Gfx.Ui, 13f, FontStyle.Bold); using var fl = Gfx.F(Gfx.Ui, 13f, FontStyle.Bold);
        using var tb = new SolidBrush(Gfx.Text); using var mb = new SolidBrush(Gfx.Muted);
        using var pb = new SolidBrush(Gfx.Panel); using var lp = new Pen(Gfx.Line);
        for (int i = 0; i < 4; i++)
        {
            var box = new RectangleF(16 + i * (w + 14), top, w, r.Height - top - 14);
            using (var path = Gfx.Rounded(box, 10)) { g.FillPath(pb, path); g.DrawPath(lp, path); }
            float x = box.X + 18, y = box.Y + 18;
            g.DrawString(titles[i], ft, tb, x, y);
            y += 34;
            switch (i)
            {
                case 0:
                    float px = x;
                    px = Pill(g, "Eco", fp, px, y, false, accent) + 8; Pill(g, "Silencioso", fp, px, y, false, accent);
                    px = Pill(g, "Equilibrado", fp, x, y + 40, false, accent) + 8; Pill(g, "Rendimiento", fp, px, y + 40, true, accent);
                    break;
                case 1:
                    g.DrawString("Curva Equilibrada", fbig, tb, x - 1, y - 4);
                    px = Pill(g, "Auto", fp, x, y + 34, false, accent) + 8; px = Pill(g, "Manual", fp, px, y + 34, false, accent) + 8; Pill(g, "Curva", fp, px, y + 34, true, accent);
                    break;
                case 2:
                    g.DrawString("78 %", fbig, tb, x - 1, y - 4);
                    px = Pill(g, "Máx. 80 %", fp, x, y + 34, true, accent) + 8; Pill(g, "Máx. 100 %", fp, px, y + 34, false, accent);
                    break;
                case 3:
                    g.DrawString("Límites: CPU 90, GPU 85 °C", fl, tb, x, y);
                    g.DrawString("Última vez: nunca", fl, mb, x, y + 28);
                    break;
            }
        }
    }

    /// <summary>Botón tipo píldora; devuelve dónde termina.</summary>
    private static float Pill(Graphics g, string text, Font f, float x, float y, bool on, Color accent)
    {
        var sz = g.MeasureString(text, f);
        var box = new RectangleF(x, y, sz.Width + 20, 32);
        using (var path = Gfx.Rounded(box, 7))
        {
            using var fill = new SolidBrush(on ? Color.FromArgb(28, accent) : Gfx.C(0x14181D));
            using var border = new Pen(on ? accent : Gfx.Line, on ? 1.4f : 1f);
            g.FillPath(fill, path); g.DrawPath(border, path);
        }
        using var b = new SolidBrush(on ? Gfx.Text : Gfx.Muted);
        g.DrawString(text, f, b, x + 10, y + (32 - sz.Height) / 2 + 1);
        return box.Right;
    }

    private readonly Queue<double> _cpuHist = new(), _gpuHist = new();

    private void DrawRail(Graphics g, Rectangle r)
    {
        g.Clear(Gfx.Bg2);
        using var lp = new Pen(Gfx.Line); g.DrawLine(lp, 0, 0, 0, r.Bottom);
        using var fh = Gfx.F(Gfx.Ui, 15.5f, FontStyle.Bold); using var fl = Gfx.F(Gfx.Ui, 12.5f, FontStyle.Bold); using var fv = Gfx.F(Gfx.Display, 19f);
        using var tb = new SolidBrush(Gfx.Text); using var mb = new SolidBrush(Gfx.Muted);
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
            double min = double.MaxValue, max = double.MinValue; foreach (var v in h) { min = Math.Min(min, v); max = Math.Max(max, v); }
            double span = Math.Max(4, max - min), mid = (max + min) / 2;
            var pts = new PointF[h.Count]; int i = 0;
            foreach (var v in h) { pts[i] = new PointF(20 + (right - 20) * i / 59f, (float)(yy + 11 - (v - mid) / span * 18)); i++; }
            using var pen = new Pen(Color.FromArgb(200, Gfx.Heat(max)), 1.6f) { LineJoin = LineJoin.Round };
            g.DrawLines(pen, pts);
        }
        Row("CPU", $"{_sim.Cpu:F0} °C"); Spark(_cpuHist, y + 32); y += 78;
        Row("GPU", $"{_sim.Gpu:F0} °C"); Spark(_gpuHist, y + 32); y += 82;
        foreach (var (n, v) in new[] { ("Ventilador CPU", $"{_sim.CpuRpm:N0}"), ("Ventilador GPU", $"{_sim.GpuRpm:N0}"), ("Perfil", "Rendimiento"), ("Batería", "78 %"), ("RAM del sistema", $"{_sim.Ram:F0} %") })
        {
            Row(n, v); y += 38;
        }
    }
}

/// <summary>Control que se pinta con un delegado y doble búfer.</summary>
internal sealed class InfoView : Control
{
    private readonly Action<Graphics, Rectangle> _paint;
    public InfoView(Action<Graphics, Rectangle> paint)
    {
        _paint = paint;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Gfx.HighQuality(g); g.ScaleTransform(Gfx.K, Gfx.K);
        _paint(g, new Rectangle(0, 0, (int)(Width / Gfx.K), (int)(Height / Gfx.K)));
    }
}

/// <summary>Medidores gemelos, gota con la RAM e isotermas. Tres capas: fondo fijo, turbinas (cada fotograma) y datos (cada 0,5 s).</summary>
internal sealed class HeroView : Control
{
    private readonly SimData _sim;
    private Bitmap _bg, _fg;
    private RectangleF _cpuR, _gpuR, _hubR;
    private double _aCpu, _aGpu, _aHub, _wave, _heatShown = 50, _heatInBg = -100;

    public HeroView(SimData sim)
    {
        _sim = sim;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Opaque, true);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        float k = Gfx.K, w = Width / k, h = Height / k;
        float s = Math.Max(240, Math.Min(410, Math.Min((w - 196) / 2 - 20, h - 50)));
        float cy = h / 2 - 10;
        RectangleF R(float x, float y, float rw, float rh) => new(x * k, y * k, rw * k, rh * k);
        _hubR = R(w / 2 - 85, cy - 120, 170, 262); // alto de sobra: el texto de la RAM llega hasta ~250
        _cpuR = R(w / 2 - 98 - s - 10, cy - s / 2, s, s);
        _gpuR = R(w / 2 + 98 + 10, cy - s / 2, s, s);
        RebuildBg(); RebuildFg(); Invalidate();
    }

    public void DataChanged()
    {
        _heatShown += (Math.Max(_sim.Cpu, _sim.Gpu) - _heatShown) * .5;
        if (Math.Abs(_heatShown - _heatInBg) > 1.5) { RebuildBg(); Invalidate(); }
        // Los arcos y números no saltan: Animate los lleva poco a poco hasta los valores nuevos.
    }

    // Valores que se ven en pantalla; persiguen a los reales en unos 0,3 s.
    private double _vCpu = 30, _vGpu = 30, _vCu, _vGu, _vRam, _vCr, _vGr;
    private bool Ease(double dt)
    {
        double f = 1 - Math.Exp(-dt / .09);
        bool moving = false;
        void E(ref double v, double target, double eps) { double d = target - v; if (Math.Abs(d) > eps) { v += d * f; moving = true; } else v = target; }
        E(ref _vCpu, _sim.Cpu, .03); E(ref _vGpu, _sim.Gpu, .03);
        E(ref _vCu, _sim.CpuUse, .1); E(ref _vGu, _sim.GpuUse, .1);
        E(ref _vRam, _sim.Ram, .05); E(ref _vCr, _sim.CpuRpm, 2); E(ref _vGr, _sim.GpuRpm, 2);
        return moving;
    }

    public void Animate(double dt)
    {
        _aCpu = (_aCpu + _sim.CpuRpm / 60 * 360 * .04 * dt) % 360;
        _aGpu = (_aGpu + _sim.GpuRpm / 60 * 360 * .04 * dt) % 360;
        _aHub = (_aHub + (_sim.CpuRpm + _sim.GpuRpm) / 120 * 360 * .02 * dt) % 360;
        _wave = (_wave + dt * 18) % 25;
        if (Ease(dt))
        {
            // Mientras los valores se mueven, se repintan los medidores enteros; cuando llegan, solo las turbinas.
            RebuildFg();
            Invalidate(Rectangle.Ceiling(_cpuR)); Invalidate(Rectangle.Ceiling(_gpuR)); Invalidate(Rectangle.Ceiling(_hubR));
            return;
        }
        // Solo las zonas de las turbinas (el centro de cada medidor y la gota), no toda la ventana.
        Invalidate(Inner(_cpuR)); Invalidate(Inner(_gpuR)); Invalidate(Rectangle.Ceiling(new RectangleF(_hubR.X, _hubR.Y, _hubR.Width, 175 * Gfx.K)));
    }
    private static Rectangle Inner(RectangleF r) { float k = r.Width / 400f; return Rectangle.Ceiling(new RectangleF(r.X + 85 * k, r.Y + 85 * k, 230 * k, 230 * k)); }

    private static float Ang(double t) => (float)(135 + 270 * (Math.Clamp(t, 30, 100) - 30) / 70);

    private void RebuildBg()
    {
        if (Width < 10 || Height < 10) return;
        _bg?.Dispose();
        _bg = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        _heatInBg = _heatShown;
        Color heat = Gfx.Heat(_heatShown);
        using var g = Graphics.FromImage(_bg);
        Gfx.HighQuality(g);
        g.Clear(Gfx.Bg);
        // Isotermas
        for (int k = 0; k < 13; k++)
        {
            double b = 150 + k * 46, ph = k * .7;
            var pts = new PointF[121];
            for (int i = 0; i <= 120; i++)
            {
                double th = i / 120.0 * Math.PI * 2, r = b + 14 * Math.Sin(3 * th + ph) + 9 * Math.Sin(5 * th - ph * 1.3) + 6 * Math.Sin(2 * th + k);
                pts[i] = new PointF((float)(Width / 2 + r * Math.Cos(th)), (float)(Height / 2 + r * Math.Sin(th)));
            }
            using var p = new Pen(Color.FromArgb((int)(255 * (k % 4 == 0 ? .2 : .1) * (1 - k / 16.0)), heat), k % 4 == 0 ? 1.4f : .8f);
            g.DrawPolygon(p, pts);
        }
        foreach (var r in new[] { _cpuR, _gpuR })
        {
            var st = g.Save();
            g.TranslateTransform(r.X, r.Y); g.ScaleTransform(r.Width / 400, r.Width / 400);
            using (var glow = new GraphicsPath())
            {
                glow.AddEllipse(72, 72, 256, 256);
                using var pg = new PathGradientBrush(glow) { CenterColor = Color.FromArgb(30, 0xFF, 0xB5, 0x47), SurroundColors = new[] { Color.FromArgb(0, 0xFF, 0xB5, 0x47) } };
                g.FillPath(pg, glow);
            }
            for (int i = 0; i <= 70; i++)
            {
                double t = 30 + i, a = Ang(t) * Math.PI / 180; bool major = (int)t % 10 == 0;
                float r0 = major ? 171 : 175;
                using var tp = new Pen(Gfx.TickOff, major ? 2.4f : 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(tp, (float)(200 + r0 * Math.Cos(a)), (float)(200 + r0 * Math.Sin(a)), (float)(200 + 184 * Math.Cos(a)), (float)(200 + 184 * Math.Sin(a)));
            }
            using var fs = Gfx.F(Gfx.Display, 12.7f);
            foreach (int t in new[] { 30, 50, 70, 90 }) { double a = Ang(t) * Math.PI / 180; Gfx.Center(g, t.ToString(), fs, Gfx.Dim, (float)(200 + 203 * Math.Cos(a)), (float)(200 + 203 * Math.Sin(a)) - 7); }
            using var track = new Pen(Gfx.Track, 15) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(track, 46, 46, 308, 308, 135, 270);
            track.Width = 6; g.DrawArc(track, 69, 69, 262, 262, 135, 270);
            g.Restore(st);
        }
        // Anillo de la gota
        var hs = g.Save();
        g.TranslateTransform(_hubR.X, _hubR.Y); g.ScaleTransform(_hubR.Width / 128f, _hubR.Width / 128f); g.TranslateTransform(14, 10);
        using (var ring = new LinearGradientBrush(new PointF(-7, -3), new PointF(107, 111), Color.FromArgb(115, 0x4F, 0xD8, 0xEB), Color.FromArgb(115, 0xFF, 0x5A, 0x36)))
        using (var rp = new Pen(ring, 1.6f)) g.DrawEllipse(rp, -7, -3, 114, 114);
        g.Restore(hs);
    }

    private void RebuildFg()
    {
        if (Width < 10 || Height < 10) return;
        if (_fg is null || _fg.Width != Width || _fg.Height != Height)
        {
            _fg?.Dispose();
            _fg = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        }
        using var g = Graphics.FromImage(_fg);
        g.Clear(Color.Transparent);
        Gfx.HighQuality(g);
        DrawGaugeData(g, _cpuR, "CPU", _vCpu, _vCu, _vCr, 90);
        DrawGaugeData(g, _gpuR, "GPU", _vGpu, _vGu, _vGr, 85);
        using var fl = Gfx.F(Gfx.Ui, 12.7f, FontStyle.Bold); using var fv = Gfx.F(Gfx.Display, 33.3f); using var fs = Gfx.F(Gfx.Ui, 12.7f);
        var hs = g.Save();
        g.TranslateTransform(_hubR.X, _hubR.Y); g.ScaleTransform(Gfx.K, Gfx.K);
        Gfx.Center(g, "RAM", fl, Gfx.Muted, 85, 176);
        Gfx.Center(g, $"{Math.Round(_vRam)} %", fv, Gfx.Text, 85, 194);
        Gfx.Center(g, $"{_vRam / 100 * 16:F1} de 16 GB", fs, Gfx.Muted, 85, 232);
        g.Restore(hs);
    }

    private static void DrawGaugeData(Graphics g, RectangleF r, string label, double t, double use, double rpm, double limit)
    {
        var st = g.Save();
        g.TranslateTransform(r.X, r.Y); g.ScaleTransform(r.Width / 400, r.Width / 400);
        int lit = (int)Math.Floor(t - 30);
        for (int i = 0; i <= Math.Min(70, lit); i++)
        {
            double tt = 30 + i, a = Ang(tt) * Math.PI / 180; bool major = (int)tt % 10 == 0;
            float r0 = major ? 171 : 175;
            using var tp = new Pen(Gfx.Heat(tt), major ? 2.4f : 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(tp, (float)(200 + r0 * Math.Cos(a)), (float)(200 + r0 * Math.Sin(a)), (float)(200 + 184 * Math.Cos(a)), (float)(200 + 184 * Math.Sin(a)));
        }
        float sweep = (float)(270 * (Math.Clamp(t, 30, 100) - 30) / 70);
        using (var heat = new LinearGradientBrush(new PointF(30, 0), new PointF(370, 0), Gfx.C(0x4FD8EB), Gfx.C(0xFF5A36)))
        {
            heat.InterpolationColors = new ColorBlend { Colors = new[] { Gfx.C(0x4FD8EB), Gfx.C(0xFFB547), Gfx.C(0xFF5A36) }, Positions = new[] { 0f, .5f, 1f } };
            using var hp = new Pen(heat, 15) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            if (sweep > .5f) g.DrawArc(hp, 46, 46, 308, 308, 135, sweep);
        }
        float us = (float)(270 * Math.Clamp(use, 0, 100) / 100);
        using (var up = new Pen(Color.FromArgb(217, Gfx.Text), 6) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            if (us > .5f) g.DrawArc(up, 69, 69, 262, 262, 135, us);
        double la = Ang(limit) * Math.PI / 180;
        using (var lp = new Pen(Gfx.Text, 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(lp, (float)(200 + 141 * Math.Cos(la)), (float)(200 + 141 * Math.Sin(la)), (float)(200 + 167 * Math.Cos(la)), (float)(200 + 167 * Math.Sin(la)));

        using var fl = Gfx.F(Gfx.Display, 18.7f); using var fb = Gfx.F(Gfx.Display, 93.3f); using var fu = Gfx.F(Gfx.Display, 22.7f);
        using var fuse = Gfx.F(Gfx.Ui, 16.7f); using var fr = Gfx.F(Gfx.Display, 20.0f); using var frl = Gfx.F(Gfx.Ui, 12.7f);
        Gfx.Center(g, label, fl, Gfx.Text, 200, 104);
        string big = Math.Round(t).ToString();
        var bs = g.MeasureString(big, fb, PointF.Empty, StringFormat.GenericTypographic);
        using (var tb = new SolidBrush(Gfx.Text)) g.DrawString(big, fb, tb, 200 - bs.Width / 2 - 10, 130, StringFormat.GenericTypographic);
        using (var mb = new SolidBrush(Gfx.Muted)) g.DrawString("°C", fu, mb, 200 + bs.Width / 2 - 4, 140, StringFormat.GenericTypographic);
        Gfx.Center(g, $"Uso {Math.Round(use)} %", fuse, Gfx.Muted, 200, 246);
        Gfx.Center(g, Math.Round(rpm).ToString("N0"), fr, Gfx.Text, 200, 316);
        Gfx.Center(g, "rpm del ventilador", frl, Gfx.Dim, 200, 344);
        g.Restore(st);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (_bg is null || _fg is null) { g.Clear(Gfx.Bg); return; }
        var clip = e.ClipRectangle;
        g.CompositingMode = CompositingMode.SourceCopy;
        g.DrawImage(_bg, clip, clip, GraphicsUnit.Pixel);
        g.CompositingMode = CompositingMode.SourceOver;
        Gfx.HighQuality(g);
        Color heat = Gfx.Heat(_heatShown);
        using (var tb = new SolidBrush(Color.FromArgb(26, heat)))
        {
            DrawTurbine(g, tb, _cpuR.X + _cpuR.Width / 2, _cpuR.Y + _cpuR.Height / 2, 108 * _cpuR.Width / 400, _aCpu);
            DrawTurbine(g, tb, _gpuR.X + _gpuR.Width / 2, _gpuR.Y + _gpuR.Height / 2, 108 * _gpuR.Width / 400, _aGpu);
        }
        DrawHub(g, heat);
        g.DrawImage(_fg, clip, clip, GraphicsUnit.Pixel);
    }

    private static void DrawTurbine(Graphics g, Brush b, float cx, float cy, float r, double angle)
    {
        var st = g.Save();
        g.TranslateTransform(cx, cy); g.RotateTransform((float)angle); g.ScaleTransform(r / 50, r / 50);
        g.FillPath(b, Gfx.Turbine);
        g.Restore(st);
    }

    private void DrawHub(Graphics g, Color heat)
    {
        var st = g.Save();
        g.TranslateTransform(_hubR.X, _hubR.Y); g.ScaleTransform(_hubR.Width / 128f, _hubR.Width / 128f); g.TranslateTransform(14, 10);
        using (var inside = new SolidBrush(Gfx.C(0x11161B))) g.FillPath(inside, Gfx.Drop);
        // Refrigerante: ola que se mueve, recortada a la gota, a la altura de la RAM
        float level = (float)(94 - _vRam / 100 * 89);
        var clip = g.Clip; g.SetClip(Gfx.Drop, CombineMode.Intersect);
        for (int layer = 0; layer < 2; layer++)
        {
            var pts = new List<PointF>();
            float off = (float)(layer == 0 ? _wave : -_wave * 1.4), dy = layer * 2;
            for (float x = -10; x <= 110; x += 4) pts.Add(new PointF(x, level + dy + 2.5f * (float)Math.Sin((x + off) / 25 * Math.PI * 2)));
            pts.Add(new PointF(110, 110)); pts.Add(new PointF(-10, 110));
            using var lb = new SolidBrush(Color.FromArgb(layer == 0 ? 46 : 56, Gfx.Frost));
            g.FillPolygon(lb, pts.ToArray());
        }
        g.Clip = clip;
        using (var dp = new Pen(heat, 3.4f) { LineJoin = LineJoin.Round }) g.DrawPath(dp, Gfx.Drop);
        using (var wb = new SolidBrush(Gfx.Text)) DrawTurbine(g, wb, 50, 62, 21, _aHub);
        using (var hole = new SolidBrush(Gfx.Bg)) g.FillEllipse(hole, 50 - 1.9f, 62 - 1.9f, 3.8f, 3.8f);
        g.Restore(st);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _bg?.Dispose(); _fg?.Dispose(); }
        base.Dispose(disposing);
    }
}
