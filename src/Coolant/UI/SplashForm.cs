using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Coolant.UI;

/// <summary>
/// Animación de arranque (como la maqueta, design/prototipo/index.html): el anillo térmico se dibuja, aparece el
/// contorno de la gota, la turbina arranca a tope y se frena, el refrigerante llena la gota, se escribe "coolant"
/// y el logo vuela al de la barra de título mientras todo se desvanece. Unos 3,6 s; un clic la adelanta.
///
/// Es una ventana aparte, sin borde y sin foco, encima del área de cliente de la ventana principal: la principal
/// ya está abierta y pintando debajo (la animación no retrasa nada), y al desvanecerse (ventana con transparencia)
/// se ve la interfaz real, sin capturas en mapas de bits. Al terminar se cierra y se libera.
/// </summary>
internal sealed class SplashForm : Form
{
    private const double FlyAt = SplashScene.FlyAt, FadeDelay = SplashScene.FadeDelay, FadeDuration = SplashScene.FadeDuration,
        End = SplashScene.End;

    private readonly Form _owner;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer _frames = new() { Interval = 15 };
    private readonly SplashScene _scene = new();
    private double _flyAt = FlyAt, _angle, _last;
    private bool _flying, _done;

    public int Frames { get; private set; }
    public TimeSpan? FirstFrame { get; private set; }
    public TimeSpan Elapsed => _clock.Elapsed;
    public event Action? Finished;

    /// <summary>¿Windows tiene activados los efectos de animación? (Configuración > Accesibilidad > Efectos visuales).</summary>
    public static bool AnimationsEnabled()
    {
        bool on = true;
        return !SystemParametersInfo(0x1042 /* SPI_GETCLIENTAREAANIMATION */, 0, ref on, 0) || on;
    }

    public SplashForm(Form owner)
    {
        _owner = owner;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Gfx.C(0x0B0E11);
        AllowTransparency = true; // ventana con capa desde el principio: al bajar la opacidad no parpadea
        Owner = owner;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.Opaque, true);
        FollowOwner();
        owner.LocationChanged += OnOwnerMoved;
        owner.SizeChanged += OnOwnerMoved;
        owner.VisibleChanged += OnOwnerVisibleChanged;

        _frames.Tick += (_, _) => Tick();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80 /* WS_EX_TOOLWINDOW */ | 0x08000000 /* WS_EX_NOACTIVATE */;
            return cp;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _last = _clock.Elapsed.TotalSeconds;
        _frames.Start();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        double t = _clock.Elapsed.TotalSeconds;
        if (t < _flyAt) _flyAt = t; // clic: directo al final
    }

    private void FollowOwner()
    {
        if (_owner.WindowState == FormWindowState.Minimized) return;
        Bounds = _owner.RectangleToScreen(_owner.ClientRectangle);
    }

    private void OnOwnerMoved(object? sender, EventArgs e)
    {
        if (_owner.WindowState == FormWindowState.Minimized) Finish(); else FollowOwner();
    }

    private void OnOwnerVisibleChanged(object? sender, EventArgs e)
    {
        if (!_owner.Visible) Finish();
    }

    private void Tick()
    {
        double t = _clock.Elapsed.TotalSeconds;
        _angle = (_angle + SplashScene.Speed(t) * (t - _last)) % 360;
        _last = t;
        if (t >= _flyAt + End) { Finish(); return; }
        double fade = Clamp01((t - _flyAt - FadeDelay) / FadeDuration);
        if (fade > 0) Opacity = 1 - fade;
        if (t >= _flyAt) _flying = true;
        // Antes del vuelo solo cambia el centro (logo y textos); durante el vuelo, todo.
        if (_flying) Invalidate();
        else
        {
            var r = SplashScene.LockupBounds(W, H);
            Invalidate(Rectangle.Round(new RectangleF(r.X * Gfx.K, r.Y * Gfx.K, r.Width * Gfx.K, r.Height * Gfx.K)));
        }
    }

    private void Finish()
    {
        if (_done) return;
        _done = true;
        _frames.Stop();
        _owner.LocationChanged -= OnOwnerMoved;
        _owner.SizeChanged -= OnOwnerMoved;
        _owner.VisibleChanged -= OnOwnerVisibleChanged;
        Finished?.Invoke();
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _frames.Dispose();
            _scene.Dispose();
        }
        base.Dispose(disposing);
    }

    // ── Dibujo: lo hace SplashScene ──────────────────────────────────────────────────

    private float W => ClientSize.Width / Gfx.K;
    private float H => ClientSize.Height / Gfx.K;

    protected override void OnPaint(PaintEventArgs e)
    {
        FirstFrame ??= _clock.Elapsed;
        Frames++;
        var g = e.Graphics;
        Gfx.HighQuality(g);
        g.ScaleTransform(Gfx.K, Gfx.K);
        _scene.Paint(g, W, H, _clock.Elapsed.TotalSeconds, _flyAt, _angle);
    }

    private static double Clamp01(double v) => Math.Clamp(v, 0, 1);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref bool value, uint winIni);
}

/// <summary>
/// Los fotogramas de la animación de arranque, separados de la ventana para poder dibujarlos en cualquier Graphics
/// (por ejemplo, para revisarlos en imágenes). Coordenadas en píxeles lógicos de 96 ppp.
/// </summary>
internal sealed class SplashScene : IDisposable
{
    public const double FlyAt = 2.7, FlyDuration = .75, FadeDelay = .1, FadeDuration = .55, End = .9;
    private const float LogoPx = 200, Unit = LogoPx / 120f; // el logo de 200 px muestra 120 unidades del dibujo
    private const string Tagline = "Ventiladores, modos y batería para tu Nitro";

    private readonly PointF[] _dropPts;
    private readonly float[] _dropLen; // longitud acumulada hasta cada punto
    private readonly Font _wordFont = Gfx.F(Gfx.Display, 34f), _tagFont = Gfx.F(Gfx.Ui, 13f, FontStyle.Bold);
    private double _flyAt = FlyAt, _angle;

    public SplashScene()
    {
        using var flat = (GraphicsPath)Gfx.Drop.Clone();
        flat.Flatten(null, .25f);
        var pts = flat.PathPoints;
        _dropPts = [.. pts, pts[0]];
        _dropLen = new float[_dropPts.Length];
        for (int i = 1; i < _dropPts.Length; i++)
            _dropLen[i] = _dropLen[i - 1] + Distance(_dropPts[i - 1], _dropPts[i]);
    }

    public void Dispose()
    {
        _wordFont.Dispose();
        _tagFont.Dispose();
    }


    // Logo + 22 + "coolant" (≈42) + 22 + lema (≈18), centrado en vertical.
    private static float LockupTop(float h) => (h - (LogoPx + 22 + 42 + 22 + 18)) / 2;
    public static RectangleF LockupBounds(float w, float h) => new(w / 2 - 240, LockupTop(h) - 30, 480, LogoPx + 22 + 42 + 22 + 18 + 60);

    /// <summary>Pinta el fotograma del segundo <paramref name="t"/> (el vuelo empieza en <paramref name="flyAt"/>).</summary>
    public void Paint(Graphics g, float w, float h, double t, double flyAt, double angle)
    {
        _flyAt = flyAt;
        _angle = angle;
        // Fondo: degradado radial como el de la maqueta (60 % del tamaño, centrado un poco por encima).
        g.Clear(Gfx.C(0x0B0E11));
        using (var glow = new GraphicsPath())
        {
            glow.AddEllipse(w / 2 - w * .42f, h * .46f - h * .42f, w * .84f, h * .84f);
            using var pb = new PathGradientBrush(glow) { CenterColor = Gfx.C(0x141A20), SurroundColors = [Gfx.C(0x0B0E11)] };
            g.FillPath(pb, glow);
        }

        float top = LockupTop(h), left = w / 2 - LogoPx / 2;
        var state = g.Save();
        if (t > _flyAt)
        {
            // Vuelo: el centro de la gota va al logo de la barra de título (gota de 30 px con centro en 33, 28).
            double p = Bezier(.6, 0, .2, 1, (t - _flyAt) / FlyDuration);
            float fx = left + 60 * Unit, fy = top + 56 * Unit; // centro de la gota (50, 50) en el logo
            float s = (float)(1 + (30 / (100 * Unit) - 1) * p);
            g.TranslateTransform(fx + (33 - fx) * (float)p, fy + (28 - fy) * (float)p);
            g.ScaleTransform(s, s);
            g.TranslateTransform(-fx, -fy);
        }

        DrawLogo(g, t, left, top);
        DrawWords(g, t, w, top + LogoPx + 22);
        g.Restore(state);
    }

    private void DrawLogo(Graphics g, double t, float left, float top)
    {
        var state = g.Save();
        g.TranslateTransform(left + 10 * Unit, top + 6 * Unit);
        g.ScaleTransform(Unit, Unit);

        // Anillo térmico: se dibuja desde arriba en 1 s.
        double ring = Bezier(.6, .1, .2, 1, (t - .1) / 1.0);
        if (ring > 0)
        {
            var box = new RectangleF(-6, -2, 112, 112);
            using var brush = new LinearGradientBrush(box, Gfx.Frost, Gfx.C(0xFF5A36), 45f)
            {
                InterpolationColors = new ColorBlend
                {
                    Colors = [Gfx.C(0x4FD8EB), Gfx.C(0xFFB547), Gfx.C(0xFF5A36)],
                    Positions = [0f, .55f, 1f],
                },
            };
            using var pen = new Pen(brush, 3) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(pen, box, -90, (float)(360 * ring));
        }

        // Órbita: un trazo corto que da una vuelta y se apaga.
        double of = (t - .5) / 1.6;
        if (of is > 0 and < 1)
        {
            float alpha = (float)(of < .3 ? of / .3 : 1 - (of - .3) / .7);
            float rot = (float)(-90 + 420 * Bezier(.3, .6, .2, 1, of));
            using var pen = new Pen(Color.FromArgb((int)(255 * alpha), Gfx.Frost), 1.2f);
            g.DrawArc(pen, -11, -7, 122, 122, rot, 28.8f);
        }

        // Refrigerante: sube y llena la gota, con una ola que se mueve.
        double fill = Bezier(.4, .1, .2, 1, (t - .8) / 1.1);
        if (fill > 0)
        {
            float dy = (float)(60 * (1 - fill)), shift = (float)(-50 * (t % 2.4) / 2.4);
            var wave = new List<PointF>();
            for (float x = -10; x <= 110; x += 2.5f)
                wave.Add(new PointF(x, 52 + dy - 3 * MathF.Sin(2 * MathF.PI * (x - shift) / 50)));
            wave.Add(new PointF(110, 112));
            wave.Add(new PointF(-10, 112));
            var clip = g.Clip;
            g.SetClip(Gfx.Drop, CombineMode.Intersect);
            using (var b = new SolidBrush(Color.FromArgb(56, Gfx.Frost))) g.FillPolygon(b, wave.ToArray());
            g.Clip = clip;
            clip.Dispose();
        }

        // Contorno de la gota: se dibuja desde la punta, en el sentido de las agujas del reloj.
        double drop = Bezier(.5, .1, .2, 1, (t - .35) / .9);
        if (drop > 0)
        {
            using var pen = new Pen(Gfx.Text, 3.2f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            if (drop >= 1) g.DrawPath(pen, Gfx.Drop);
            else if (PartialDrop((float)drop) is { Length: >= 2 } pts) g.DrawLines(pen, pts);
        }

        // Turbina: aparece con un pequeño rebote y gira rápido hasta frenarse, como un ventilador.
        double pop = Bezier(.3, 1.5, .5, 1, (t - .55) / .7);
        if (pop > 0)
        {
            g.TranslateTransform(50, 62);
            g.RotateTransform((float)_angle);
            g.ScaleTransform(.46f * (float)pop, .46f * (float)pop);
            using (var b = new SolidBrush(Gfx.Text)) g.FillPath(b, Gfx.Turbine);
            using (var hub = new SolidBrush(Gfx.Bg)) g.FillEllipse(hub, -4.5f, -4.5f, 9, 9);
        }
        g.Restore(state);
    }

    private void DrawWords(Graphics g, double t, float w, float y)
    {
        // Los textos se van en 0,2 s al empezar el vuelo.
        double gone = t > _flyAt ? 1 - Clamp01((t - _flyAt) / .2) : 1;
        if (gone <= 0) return;

        var fmt = StringFormat.GenericTypographic;
        const string word = "coolant";
        float spacing = 34 * .06f;
        var widths = word.Select(c => g.MeasureString(c.ToString(), _wordFont, PointF.Empty, fmt).Width).ToArray();
        float x = w / 2 - (widths.Sum() + spacing * (word.Length - 1)) / 2;
        for (int i = 0; i < word.Length; i++)
        {
            double q = Bezier(.2, .7, .2, 1, (t - (1.25 + i * .06)) / .5);
            if (q > 0)
            {
                using var b = new SolidBrush(Color.FromArgb((int)(255 * q * gone), Gfx.Text));
                g.DrawString(word[i].ToString(), _wordFont, b, x, y + (float)(10 * (1 - q)), fmt);
            }
            x += widths[i] + spacing;
        }

        double tag = Clamp01((t - 2) / .6);
        if (tag > 0)
            Gfx.Center(g, Tagline, _tagFont, Color.FromArgb((int)(255 * tag * gone), Gfx.Muted), w / 2, y + 42 + 22);
    }

    /// <summary>Puntos del contorno de la gota hasta la fracción <paramref name="p"/> de su longitud.</summary>
    private PointF[]? PartialDrop(float p)
    {
        float target = p * _dropLen[^1];
        var pts = new List<PointF> { _dropPts[0] };
        for (int i = 1; i < _dropPts.Length; i++)
        {
            if (_dropLen[i] >= target)
            {
                float seg = _dropLen[i] - _dropLen[i - 1], f = seg > 0 ? (target - _dropLen[i - 1]) / seg : 0;
                pts.Add(new PointF(_dropPts[i - 1].X + (_dropPts[i].X - _dropPts[i - 1].X) * f,
                                   _dropPts[i - 1].Y + (_dropPts[i].Y - _dropPts[i - 1].Y) * f));
                break;
            }
            pts.Add(_dropPts[i]);
        }
        return pts.ToArray();
    }

    /// <summary>Velocidad de la turbina en grados/s: parada, acelera a tope y se frena (como en la maqueta).</summary>
    public static double Speed(double t) =>
        t < .55 ? 0 : t < 1.3 ? 2200 * ((t - .55) / .75) : Math.Max(60, 2200 * Math.Exp(-(t - 1.3) * 2.2));

    /// <summary>cubic-bezier(x1, y1, x2, y2) de CSS evaluada en x (0..1, se recorta); 0 antes de empezar.</summary>
    internal static double Bezier(double x1, double y1, double x2, double y2, double x)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        static double B(double a, double b, double s) => 3 * a * s * (1 - s) * (1 - s) + 3 * b * s * s * (1 - s) + s * s * s;
        double lo = 0, hi = 1, u = x;
        for (int i = 0; i < 30; i++) // bisección: la curva en x es monótona para x1, x2 en [0, 1]
        {
            u = (lo + hi) / 2;
            if (B(x1, x2, u) < x) lo = u; else hi = u;
        }
        return B(y1, y2, u);
    }

    internal static double Clamp01(double v) => Math.Clamp(v, 0, 1);
    private static float Distance(PointF a, PointF b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

}
