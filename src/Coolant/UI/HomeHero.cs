using System.Drawing.Drawing2D;
using Coolant.Hardware;

namespace Coolant.UI;

/// <summary>Lo que muestra el Inicio. Lo rellena MainForm con cada lectura.</summary>
internal sealed class HomeState
{
    public double? CpuTemp, GpuTemp, CpuUse, GpuUse;
    /// <summary>La GPU NVIDIA está apagada para ahorrar (el firmware da 0 °C): se muestra "Reposo".</summary>
    public bool GpuAsleep;
    public double CpuRpm, GpuRpm, Ram, RamUsedGb, RamTotalGb;
}

/// <summary>
/// Medidores gemelos CPU/GPU y la gota con la RAM. Tres capas: fondo fijo (mapa de bits), turbinas (cada fotograma,
/// solo sus zonas) y datos (mapa de bits que se rehace mientras los valores se deslizan). Los mapas de bits se crean
/// al pintar y se sueltan con <see cref="ReleaseCaches"/> cuando se oculta la ventana.
/// </summary>
internal sealed class HeroView : Control
{
    private readonly HomeState _sim;
    private Bitmap? _bg, _fg;
    private bool _bgDirty = true, _fgDirty = true;
    private RectangleF _cpuR, _gpuR, _hubR;
    private double _aCpu, _aGpu, _aHub, _wave, _heatShown = 50, _heatInBg = -100;
    // Velocidad de giro que se ve: sigue a las RPM en ~0,5 s, para que un cambio de RPM no dé un acelerón de golpe.
    private double _spinCpu, _spinGpu;
    // Fondo nuevo dibujándose en otro hilo (cuando cambia el color por la temperatura). La generación sube al
    // redimensionar o soltar los mapas de bits: un fondo de una generación vieja se tira.
    private bool _bgBuilding;
    private int _bgGeneration;

    public HeroView(HomeState sim)
    {
        _sim = sim;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Opaque, true);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        float k = Gfx.K, w = Width / k, h = Height / k;
        // Los números de la escala sobresalen ~4 % del cuadro del medidor: se deja sitio para que no se corten
        // en ventanas estrechas (monitor vertical).
        float s = Math.Max(150, Math.Min(410, Math.Min((w / 2 - 108 - 12) / 1.05f, h - 50)));
        float cy = h / 2 - 10;
        RectangleF R(float x, float y, float rw, float rh) => new(x * k, y * k, rw * k, rh * k);
        _hubR = R(w / 2 - 85, cy - 120, 170, 262); // alto de sobra: el texto de la RAM llega hasta ~250
        _cpuR = R(w / 2 - 98 - s - 10, cy - s / 2, s, s);
        _gpuR = R(w / 2 + 98 + 10, cy - s / 2, s, s);
        _bgGeneration++;
        _bgBuilding = false; // si había uno en marcha, llegará con la generación vieja y se tirará
        _bgDirty = _fgDirty = true; Invalidate();
    }

    public void DataChanged()
    {
        _heatShown += (Math.Max(_sim.CpuTemp ?? 40, _sim.GpuTemp ?? 40) - _heatShown) * .5;
        if (Math.Abs(_heatShown - _heatInBg) > 1.5) RebuildBgInBackground();
        // Los arcos y números no saltan: Animate los lleva poco a poco hasta los valores nuevos.
    }

    /// <summary>
    /// El fondo (isotermas teñidas por la temperatura, marcas y pistas) cuesta ~15 ms de dibujar: en el hilo de la
    /// interfaz se notaba como un tirón de las turbinas cada vez que cambiaba la temperatura. Se dibuja en otro hilo
    /// con objetos propios (sin fuentes ni nada compartido) y se cambia por el viejo cuando está listo.
    /// </summary>
    private void RebuildBgInBackground()
    {
        if (_bgBuilding || _bg is null || !IsHandleCreated) { if (_bg is null) _bgDirty = true; return; }
        _bgBuilding = true;
        int gen = _bgGeneration, w = Width, h = Height;
        double heat = _heatShown;
        var (cpu, gpu, hub) = (_cpuR, _gpuR, _hubR);
        Task.Run(() =>
        {
            Bitmap? bmp = null;
            try { bmp = BuildBg(w, h, heat, cpu, gpu, hub); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException) { }
            try { BeginInvoke(() => SwapBg(bmp, gen, heat)); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { bmp?.Dispose(); } // ventana cerrada
        });
    }

    private void SwapBg(Bitmap? bmp, int gen, double heat)
    {
        _bgBuilding = false;
        if (bmp is null) { _bgDirty = true; Invalidate(); return; } // falló en el otro hilo: se rehace aquí
        if (gen != _bgGeneration || _bg is null) { bmp.Dispose(); return; } // se redimensionó o se ocultó mientras tanto
        _bg.Dispose();
        _bg = bmp;
        _heatInBg = heat;
        Invalidate();
        if (Math.Abs(_heatShown - _heatInBg) > 1.5) RebuildBgInBackground(); // la temperatura siguió moviéndose
    }

    // Valores que se ven en pantalla; persiguen a los reales en unos 0,3 s.
    private double _vCpu = 30, _vGpu = 30, _vCu, _vGu, _vRam, _vCr, _vGr;
    private bool Ease(double dt)
    {
        double f = 1 - Math.Exp(-dt / .09);
        bool moving = false;
        void E(ref double v, double target, double eps) { double d = target - v; if (Math.Abs(d) > eps) { v += d * f; moving = true; } else v = target; }
        E(ref _vCpu, _sim.CpuTemp ?? 30, .03); E(ref _vGpu, _sim.GpuTemp ?? 30, .03);
        E(ref _vCu, _sim.CpuUse ?? 0, .1); E(ref _vGu, _sim.GpuUse ?? 0, .1);
        E(ref _vRam, _sim.Ram, .05); E(ref _vCr, _sim.CpuRpm, 2); E(ref _vGr, _sim.GpuRpm, 2);
        return moving;
    }

    public void Animate(double dt)
    {
        double k = 1 - Math.Exp(-dt / .5);
        _spinCpu += (_sim.CpuRpm - _spinCpu) * k;
        _spinGpu += (_sim.GpuRpm - _spinGpu) * k;
        _aCpu = (_aCpu + _spinCpu / 60 * 360 * .04 * dt) % 360;
        _aGpu = (_aGpu + _spinGpu / 60 * 360 * .04 * dt) % 360;
        _aHub = (_aHub + (_spinCpu + _spinGpu) / 120 * 360 * .02 * dt) % 360;
        _wave = (_wave + dt * 18) % 25;
        if (Ease(dt))
        {
            // Mientras los valores se mueven, se repintan los medidores enteros; cuando llegan, solo las turbinas.
            _fgDirty = true;
            Invalidate(Rectangle.Ceiling(_cpuR)); Invalidate(Rectangle.Ceiling(_gpuR)); Invalidate(Rectangle.Ceiling(_hubR));
            return;
        }
        // Solo las zonas de las turbinas (el centro de cada medidor y la gota), no toda la ventana.
        Invalidate(Inner(_cpuR)); Invalidate(Inner(_gpuR)); Invalidate(Rectangle.Ceiling(new RectangleF(_hubR.X, _hubR.Y, _hubR.Width, 175 * Gfx.K)));
    }
    private static Rectangle Inner(RectangleF r) { float k = r.Width / 400f; return Rectangle.Ceiling(new RectangleF(r.X + 85 * k, r.Y + 85 * k, 230 * k, 230 * k)); }

    private static float Ang(double t) => (float)(135 + 270 * (Math.Clamp(t, 30, 100) - 30) / 70);

    /// <summary>Suelta los mapas de bits (unos MB); se rehacen al volver a pintar.</summary>
    public void ReleaseCaches()
    {
        _bg?.Dispose(); _fg?.Dispose();
        _bg = _fg = null;
        _bgGeneration++;
        _bgBuilding = false;
        _bgDirty = _fgDirty = true;
    }

    /// <summary>Fondo en el hilo de la interfaz: al pintar por primera vez, tras redimensionar o si falló el del otro hilo.</summary>
    private void RebuildBg()
    {
        _bgDirty = false;
        if (Width < 10 || Height < 10) return;
        _bg?.Dispose();
        _bg = BuildBg(Width, Height, _heatShown, _cpuR, _gpuR, _hubR);
        _heatInBg = _heatShown;
    }

    /// <summary>
    /// Dibuja el fondo en un mapa de bits nuevo. Se puede llamar desde otro hilo: solo usa objetos que crea aquí (sin
    /// fuentes: los números de la escala van en la capa de datos).
    /// </summary>
    private static Bitmap BuildBg(int width, int height, double heatValue, RectangleF cpuR, RectangleF gpuR, RectangleF hubR)
    {
        var bmp = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        Color heat = Gfx.Heat(heatValue);
        using var g = Graphics.FromImage(bmp);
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
                pts[i] = new PointF((float)(width / 2 + r * Math.Cos(th)), (float)(height / 2 + r * Math.Sin(th)));
            }
            using var p = new Pen(Color.FromArgb((int)(255 * (k % 4 == 0 ? .2 : .1) * (1 - k / 16.0)), heat), k % 4 == 0 ? 1.4f : .8f);
            g.DrawPolygon(p, pts);
        }
        foreach (var r in new[] { cpuR, gpuR })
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
            using var track = new Pen(Gfx.Track, 15) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(track, 46, 46, 308, 308, 135, 270);
            track.Width = 6; g.DrawArc(track, 69, 69, 262, 262, 135, 270);
            g.Restore(st);
        }
        // Anillo de la gota
        var hs = g.Save();
        g.TranslateTransform(hubR.X, hubR.Y); g.ScaleTransform(hubR.Width / 128f, hubR.Width / 128f); g.TranslateTransform(14, 10);
        using (var ring = new LinearGradientBrush(new PointF(-7, -3), new PointF(107, 111), Color.FromArgb(115, 0x4F, 0xD8, 0xEB), Color.FromArgb(115, 0xFF, 0x5A, 0x36)))
        using (var rp = new Pen(ring, 1.6f)) g.DrawEllipse(rp, -7, -3, 114, 114);
        g.Restore(hs);
        return bmp;
    }

    private void RebuildFg()
    {
        _fgDirty = false;
        if (Width < 10 || Height < 10) return;
        if (_fg is null || _fg.Width != Width || _fg.Height != Height)
        {
            _fg?.Dispose();
            _fg = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        }
        using var g = Graphics.FromImage(_fg);
        g.Clear(Color.Transparent);
        Gfx.HighQuality(g);
        DrawGaugeData(g, _cpuR, "CPU", _sim.CpuTemp is null ? null : _vCpu, _sim.CpuUse is null ? null : _vCu, _vCr, FanGuard.MaxCpuTempManual);
        DrawGaugeData(g, _gpuR, "GPU", _sim.GpuTemp is null ? null : _vGpu, _sim.GpuUse is null ? null : _vGu, _vGr, FanGuard.MaxGpuTempManual, _sim.GpuAsleep);
        using var fl = Gfx.F(Gfx.Ui, 12.7f, FontStyle.Bold); using var fv = Gfx.F(Gfx.Display, 33.3f); using var fs = Gfx.F(Gfx.Ui, 12.7f);
        var hs = g.Save();
        g.TranslateTransform(_hubR.X, _hubR.Y); g.ScaleTransform(Gfx.K, Gfx.K);
        Gfx.Center(g, "RAM", fl, Gfx.Muted, 85, 176);
        Gfx.Center(g, $"{Math.Round(_vRam)} %", fv, Gfx.Text, 85, 194);
        Gfx.Center(g, $"{Num.Dec1(_vRam / 100 * _sim.RamTotalGb)} de {Num.Int(_sim.RamTotalGb)} GB", fs, Gfx.Muted, 85, 232);
        g.Restore(hs);
    }

    private static void DrawGaugeData(Graphics g, RectangleF r, string label, double? temp, double? usage, double rpm, double limit, bool asleep = false)
    {
        double t = temp ?? 30, use = usage ?? 0;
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
        using (var fs = Gfx.F(Gfx.Display, 12.7f)) // números de la escala (antes en el fondo; ver BuildBg)
            foreach (int n in new[] { 30, 50, 70, 90 })
            {
                double a = Ang(n) * Math.PI / 180;
                Gfx.Center(g, n.ToString(), fs, Gfx.Dim, (float)(200 + 203 * Math.Cos(a)), (float)(200 + 203 * Math.Sin(a)) - 7);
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
        if (asleep)
        {
            using var fz = Gfx.F(Gfx.Display, 40f);
            Gfx.Center(g, "Reposo", fz, Gfx.Muted, 200, 160);
            Gfx.Center(g, "apagada para ahorrar", fuse, Gfx.Dim, 200, 246);
        }
        else
        {
            string big = temp is null ? "–" : Math.Round(t).ToString();
            var bs = g.MeasureString(big, fb, PointF.Empty, StringFormat.GenericTypographic);
            using (var tb = new SolidBrush(Gfx.Text)) g.DrawString(big, fb, tb, 200 - bs.Width / 2 - 10, 130, StringFormat.GenericTypographic);
            using (var mb = new SolidBrush(Gfx.Muted)) g.DrawString("°C", fu, mb, 200 + bs.Width / 2 - 4, 140, StringFormat.GenericTypographic);
            Gfx.Center(g, usage is null ? "Uso –" : $"Uso {Math.Round(use)} %", fuse, Gfx.Muted, 200, 246);
        }
        Gfx.Center(g, Num.Int(rpm), fr, Gfx.Text, 200, 316);
        Gfx.Center(g, "rpm del ventilador", frl, Gfx.Dim, 200, 344);
        g.Restore(st);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (_bgDirty || _bg is null) RebuildBg();
        if (_fgDirty || _fg is null) RebuildFg();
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
        DrawHelp(g);
    }

    // ── Ayuda: un «?» discreto arriba a la derecha; al pasar el ratón enseña qué es cada cosa ──────────────────
    // Antes era una fila fija de leyenda bajo los medidores. JP la ve todo el día, así que ahora solo sale si se pide.
    private bool _help;
    private RectangleF HelpButton => new(Width / Gfx.K - 40, 12, 24, 24);
    private RectangleF HelpPanel => new(Width / Gfx.K - 40 - 300, 42, 324, 132);

    private void DrawHelp(Graphics g)
    {
        var st = g.Save();
        g.ScaleTransform(Gfx.K, Gfx.K);
        var b = HelpButton;
        using (var f = Gfx.F(Gfx.Ui, 13f, FontStyle.Bold))
        using (var pen = new Pen(_help ? Gfx.Muted : Gfx.Line, 1.2f))
        {
            g.DrawEllipse(pen, b);
            Gfx.Center(g, "?", f, _help ? Gfx.Text : Gfx.Dim, b.X + b.Width / 2, b.Y + 4);
        }
        if (_help)
        {
            var p = HelpPanel;
            using (var path = Gfx.Rounded(p, 10))
            using (var fill = new SolidBrush(Color.FromArgb(240, Gfx.Raised)))
            using (var line = new Pen(Gfx.Line))
            {
                g.FillPath(fill, path);
                g.DrawPath(line, path);
            }
            using var ft = Gfx.F(Gfx.Ui, 12.5f, FontStyle.Bold);
            using var tb = new SolidBrush(Gfx.Text);
            var rows = new (string Text, Color Mark, int Kind)[]
            {
                ("Arco de color: temperatura (°C)", Gfx.Heat(64), 0),
                ("Arco fino: uso (%)", Gfx.C(0xC9D0D8), 0),
                ($"Marca blanca: límite de protección", Color.White, 1),
                ("La gota se llena con la RAM en uso", Gfx.Frost, 2),
            };
            float y = p.Y + 14;
            foreach (var (text, mark, kind) in rows)
            {
                float mx = p.X + 16, my = y + 9;
                using (var mp = new Pen(mark, kind == 1 ? 2.4f : 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    if (kind == 0) g.DrawArc(mp, mx, my - 6, 16, 16, 200, 110);
                    else if (kind == 1) g.DrawLine(mp, mx + 4, my - 5, mx + 12, my + 3);
                    else
                    {
                        var dst = g.Save();
                        g.TranslateTransform(mx, my - 9); g.ScaleTransform(.17f, .17f);
                        using var db = new SolidBrush(Color.FromArgb(150, mark));
                        g.FillPath(db, Gfx.Drop);
                        g.Restore(dst);
                    }
                g.DrawString(text, ft, tb, p.X + 42, y);
                y += 27;
            }
        }
        g.Restore(st);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pt = new PointF(e.X / Gfx.K, e.Y / Gfx.K);
        bool over = HelpButton.Contains(pt) || _help && HelpPanel.Contains(pt);
        if (over != _help) SetHelp(over);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_help) SetHelp(false);
    }

    private void SetHelp(bool on)
    {
        _help = on;
        var r = RectangleF.Union(HelpButton, HelpPanel);
        Invalidate(Rectangle.Ceiling(new RectangleF(r.X * Gfx.K - 4, r.Y * Gfx.K - 4, r.Width * Gfx.K + 8, r.Height * Gfx.K + 8)));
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
