using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace BancoUi;

/// <summary>
/// La pantalla de Inicio de la maqueta (design/prototipo) hecha en WPF, con datos simulados:
/// dos medidores gemelos, la gota con la RAM, isotermas, módulos y panel de supervisión,
/// con las turbinas girando cada fotograma. Es lo que costaría la interfaz nueva de verdad.
/// </summary>
internal static class WpfHome
{
    public static void Run(string[] args)
    {
        bool Has(string a) => Array.IndexOf(args, a) >= 0;
        string mode = Has("--wpf-segoe") ? "wpf-segoe" : Has("--wpf-vacia") ? "wpf-vacia" : Has("--wpf-sw") ? "wpf-sw" : "wpf";
        FontChoice.System = mode == "wpf-segoe"; // antes de tocar Theme: su constructor estático lo lee
        if (mode == "wpf-sw") System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        var metrics = new Metrics(mode);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Window win = mode == "wpf-vacia"
            ? new Window { Title = "Banco de pruebas: WPF vacía", Width = 600, Height = 400, Content = new TextBlock { Text = "Ventana WPF vacía", FontSize = 24, Margin = new Thickness(24) } }
            : new HomeWindow();
        metrics.Built();
        win.Loaded += (_, _) => metrics.LaidOut();
        win.ContentRendered += (_, _) =>
        {
            metrics.FirstFrame();
            int second = 0;
            var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            clock.Tick += (_, _) =>
            {
                switch (metrics.Tick(++second))
                {
                    case Step.CloseWindow:
                        win.Close(); win = null;
                        break;
                    case Step.Finish:
                        clock.Stop();
                        string summary = metrics.Save();
                        if (!Program.Auto) MessageBox.Show(summary, "Banco de pruebas");
                        app.Shutdown();
                        break;
                }
            };
            clock.Start();
        };
        app.Run(win);
    }
}

/// <summary>true: Segoe UI del sistema en vez de las fuentes de la marca (en otra clase para fijarlo antes de que Theme se inicialice).</summary>
internal static class FontChoice { public static bool System; }

internal static class Theme
{
    public static Color C(uint rgb, byte a = 255) => Color.FromArgb(a, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    public static SolidColorBrush B(uint rgb, byte a = 255) { var b = new SolidColorBrush(C(rgb, a)); b.Freeze(); return b; }

    public static readonly SolidColorBrush Bg = B(0x0F1216), Bg2 = B(0x12161B), Panel = B(0x161A20), Raised = B(0x1D2229),
        Line = B(0x242A32), Line2 = B(0x313843), Text = B(0xE9EDF1), Muted = B(0x9AA4B0), Dim = B(0x76808C),
        Track = B(0x1A1F25), TickOff = B(0x262C34), Frost = B(0x4FD8EB);

    /// <summary>Acento térmico: cambia de color con la temperatura (no se congela).</summary>
    public static readonly SolidColorBrush Accent = new(C(0x4FD8EB));
    public static readonly SolidColorBrush AccentSoft = new(C(0x4FD8EB, 34));

    public static readonly FontFamily Display, Ui;

    static Theme()
    {
        if (FontChoice.System)
        {
            Display = new FontFamily("Segoe UI Variable Display, Segoe UI");
            Ui = new FontFamily("Segoe UI");
            return;
        }
        var fonts = new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "fonts") + System.IO.Path.DirectorySeparatorChar);
        Display = new FontFamily(fonts, "./#Unbounded");
        Ui = new FontFamily(fonts, "./#Manrope");
    }

    private static readonly (double t, Color c)[] Stops = { (40, C(0x4FD8EB)), (64, C(0xFFB547)), (86, C(0xFF5A36)) };
    public static Color Heat(double t)
    {
        if (t <= Stops[0].t) return Stops[0].c;
        for (int i = 1; i < Stops.Length; i++)
            if (t <= Stops[i].t)
            {
                double f = (t - Stops[i - 1].t) / (Stops[i].t - Stops[i - 1].t);
                Color a = Stops[i - 1].c, b = Stops[i].c;
                return Color.FromRgb((byte)(a.R + (b.R - a.R) * f), (byte)(a.G + (b.G - a.G) * f), (byte)(a.B + (b.B - a.B) * f));
            }
        return Stops[^1].c;
    }

    public static readonly Geometry Turbine = BuildTurbine();
    private static Geometry BuildTurbine()
    {
        var blade = Geometry.Parse("M 0,-12 C 8,-14 16,-22 15,-46 C 25,-43 33,-31 31,-20 C 29.5,-11 20,-6 11,-6 C 6,-6 2,-8 0,-12 Z");
        var g = new GeometryGroup { FillRule = FillRule.Nonzero };
        for (int i = 0; i < 5; i++)
        {
            var b = blade.Clone();
            b.Transform = new RotateTransform(i * 72);
            g.Children.Add(b);
        }
        g.Children.Add(new EllipseGeometry(new Point(0, 0), 11, 11));
        g.Freeze();
        return g;
    }

    public static readonly Geometry Drop = Freeze(Geometry.Parse("M 50,5 C 57,18 69,31 76.3,43.7 A 32,32 0 1 1 23.7,43.7 C 31,31 43,18 50,5 Z"));
    private static Geometry Freeze(Geometry g) { g.Freeze(); return g; }

    public static TextBlock T(string text, double size, Brush fg, FontFamily font = null, FontWeight? weight = null) => new()
    {
        Text = text, FontSize = size, Foreground = fg, FontFamily = font ?? Ui, FontWeight = weight ?? FontWeights.SemiBold,
    };

    /// <summary>Turbina centrada en (cx, cy) con radio r. Devuelve el giro para animarla.</summary>
    public static (Canvas host, RotateTransform rot) MakeTurbine(double cx, double cy, double r, Brush fill, Brush hub)
    {
        var host = new Canvas { IsHitTestVisible = false };
        var rot = new RotateTransform();
        var tg = new TransformGroup();
        tg.Children.Add(new ScaleTransform(r / 50, r / 50));
        tg.Children.Add(rot);
        tg.Children.Add(new TranslateTransform(cx, cy));
        host.Children.Add(new Path { Data = Turbine, Fill = fill, RenderTransform = tg });
        var hole = new Ellipse { Width = r * .09 * 2, Height = r * .09 * 2, Fill = hub };
        Canvas.SetLeft(hole, cx - r * .09); Canvas.SetTop(hole, cy - r * .09);
        host.Children.Add(hole);
        return (host, rot);
    }

    private static ControlTemplate _flat;
    /// <summary>Botón plano con plantilla propia (la app real los tendría así, sin el tema de Windows).</summary>
    public static Button FlatButton(string text, bool on, double size = 12.5)
    {
        if (_flat is null)
        {
            _flat = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(cp);
            _flat.VisualTree = border;
            _flat.Seal();
        }
        return new Button
        {
            Template = _flat, Content = text, FontFamily = Ui, FontSize = size, FontWeight = FontWeights.SemiBold,
            Foreground = on ? Text : Muted, Background = on ? Raised : Brushes.Transparent,
            BorderBrush = on ? Accent : Line, BorderThickness = new Thickness(1), Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 6, 6), Cursor = System.Windows.Input.Cursors.Hand,
        };
    }

    public static Border Card(UIElement child) => new()
    {
        Background = Panel, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
        Padding = new Thickness(18, 16, 18, 16), Margin = new Thickness(7, 0, 7, 0), Child = child,
    };
}

/// <summary>Medidor: anillo exterior = temperatura, interior = uso, turbina detrás según las RPM.</summary>
internal sealed class Gauge
{
    private const double Cx = 200, Cy = 200, RT = 154, RU = 131, Tmin = 30, Tmax = 100, A0 = 135, Sweep = 270;
    public readonly Viewbox View;
    private readonly Path _temp, _use;
    private readonly Line[] _ticks = new Line[71];
    private readonly Brush[] _tickOn = new Brush[71];
    private readonly TextBlock _big, _useText, _rpm;
    public readonly RotateTransform Spin;

    private static Point P(double r, double a) => new(Cx + r * Math.Cos(a * Math.PI / 180), Cy + r * Math.Sin(a * Math.PI / 180));
    private static double Ang(double t) => A0 + Sweep * (Math.Clamp(t, Tmin, Tmax) - Tmin) / (Tmax - Tmin);

    private static Geometry Arc(double r, double frac)
    {
        frac = Math.Clamp(frac, 0, 1);
        if (frac < .002) return Geometry.Empty;
        double a1 = A0 + Sweep * frac;
        var fig = new PathFigure { StartPoint = P(r, A0), IsClosed = false };
        fig.Segments.Add(new ArcSegment(P(r, a1), new Size(r, r), 0, a1 - A0 > 180, SweepDirection.Clockwise, true));
        var g = new PathGeometry();
        g.Figures.Add(fig);
        g.Freeze();
        return g;
    }

    public Gauge(string label, double limit)
    {
        var c = new Canvas { Width = 400, Height = 400, ClipToBounds = false };
        var heat = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(30, 0), EndPoint = new Point(370, 0) };
        heat.GradientStops.Add(new GradientStop(Theme.C(0x4FD8EB), 0));
        heat.GradientStops.Add(new GradientStop(Theme.C(0xFFB547), .5));
        heat.GradientStops.Add(new GradientStop(Theme.C(0xFF5A36), 1));
        heat.Freeze();

        var glow = new Ellipse { Width = 256, Height = 256 };
        var rg = new RadialGradientBrush(Theme.C(0xFFB547, 30), Theme.C(0xFFB547, 0)); rg.Freeze();
        glow.Fill = rg; Canvas.SetLeft(glow, Cx - 128); Canvas.SetTop(glow, Cy - 128);
        c.Children.Add(glow);

        for (int i = 0; i <= 70; i++)
        {
            double t = Tmin + i, a = Ang(t);
            bool major = (int)t % 10 == 0;
            Point p0 = P(major ? 171 : 175, a), p1 = P(184, a);
            var b = new SolidColorBrush(Theme.Heat(t)); b.Freeze(); _tickOn[i] = b;
            _ticks[i] = new Line { X1 = p0.X, Y1 = p0.Y, X2 = p1.X, Y2 = p1.Y, Stroke = Theme.TickOff, StrokeThickness = major ? 2.4 : 1.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            c.Children.Add(_ticks[i]);
        }
        foreach (int t in new[] { 30, 50, 70, 90 })
        {
            Point p = P(203, Ang(t));
            var tb = Theme.T(t.ToString(), 13, Theme.Dim, Theme.Display, FontWeights.Normal);
            tb.Width = 40; tb.TextAlignment = TextAlignment.Center;
            Canvas.SetLeft(tb, p.X - 20); Canvas.SetTop(tb, p.Y - 9);
            c.Children.Add(tb);
        }
        c.Children.Add(new Path { Data = Arc(RT, 1), Stroke = Theme.Track, StrokeThickness = 15, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        _temp = new Path { Stroke = heat, StrokeThickness = 15, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        c.Children.Add(_temp);
        c.Children.Add(new Path { Data = Arc(RU, 1), Stroke = Theme.Track, StrokeThickness = 6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        _use = new Path { Stroke = Theme.Text, Opacity = .85, StrokeThickness = 6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        c.Children.Add(_use);
        { Point a = P(RT - 13, Ang(limit)), b = P(RT + 13, Ang(limit)); c.Children.Add(new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = Theme.Text, StrokeThickness = 2.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round }); }

        var (turb, rot) = Theme.MakeTurbine(Cx, Cy, 108, Theme.Accent, Brushes.Transparent);
        turb.Opacity = .1; Spin = rot;
        c.Children.Add(turb);

        var lbl = Theme.T(label, 19, Theme.Text, Theme.Display, FontWeights.Medium);
        Center(c, lbl, 102);
        _big = Theme.T("0", 96, Theme.Text, Theme.Display, FontWeights.Normal);
        var unit = Theme.T("°C", 24, Theme.Muted, Theme.Display, FontWeights.Normal);
        unit.Margin = new Thickness(4, 14, 0, 0); unit.VerticalAlignment = VerticalAlignment.Top;
        var bigRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        bigRow.Children.Add(_big); bigRow.Children.Add(unit);
        var bigHost = new Grid { Width = 400 }; bigHost.Children.Add(bigRow);
        Canvas.SetTop(bigHost, 120); c.Children.Add(bigHost);

        var useRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        useRow.Children.Add(Theme.T("Uso ", 17, Theme.Muted));
        _useText = Theme.T("0 %", 17, Theme.Text, Theme.Display, FontWeights.Normal);
        useRow.Children.Add(_useText);
        var useHost = new Grid { Width = 400 }; useHost.Children.Add(useRow);
        Canvas.SetTop(useHost, 244); c.Children.Add(useHost);

        _rpm = Theme.T("0", 20, Theme.Text, Theme.Display, FontWeights.Normal);
        Center(c, _rpm, 316);
        Center(c, Theme.T("rpm del ventilador", 12.5, Theme.Dim), 342);

        View = new Viewbox { Child = c, Stretch = Stretch.Uniform, MaxWidth = 410, MaxHeight = 410, Margin = new Thickness(10) };
    }

    private static void Center(Canvas c, TextBlock tb, double top)
    {
        tb.Width = 400; tb.TextAlignment = TextAlignment.Center;
        Canvas.SetLeft(tb, 0); Canvas.SetTop(tb, top);
        c.Children.Add(tb);
    }

    private int _litUpTo = -1;
    public void Update(double temp, double use, double rpm)
    {
        _temp.Data = Arc(RT, (temp - Tmin) / (Tmax - Tmin));
        _use.Data = Arc(RU, use / 100);
        int lit = (int)Math.Floor(temp - Tmin);
        if (lit != _litUpTo)
        {
            for (int i = 0; i <= 70; i++) _ticks[i].Stroke = i <= lit ? _tickOn[i] : Theme.TickOff;
            _litUpTo = lit;
        }
        _big.Text = Math.Round(temp).ToString();
        _useText.Text = $"{Math.Round(use)} %";
        _rpm.Text = Math.Round(rpm).ToString("N0");
    }
}

internal sealed class HomeWindow : Window
{
    private readonly SimData _sim = new();
    private readonly Gauge _cpu = new("CPU", 90), _gpu = new("GPU", 85);
    private readonly RotateTransform _hubSpin, _logoSpin = new();
    private readonly TranslateTransform _liquidLevel = new(0, 40);
    private readonly TextBlock _ram = Theme.T("0 %", 34, Theme.Text, Theme.Display, FontWeights.Normal), _ramGb = Theme.T("", 12.5, Theme.Muted);
    private readonly TextBlock _rCpu, _rGpu, _rCpuRpm, _rGpuRpm, _rRam;
    private readonly Polyline _sCpu = new() { Stroke = Theme.Accent, StrokeThickness = 1.6 }, _sGpu = new() { Stroke = Theme.Accent, StrokeThickness = 1.6 };
    private readonly double[] _hCpu = new double[60], _hGpu = new double[60];
    private readonly DispatcherTimer _data = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Stopwatch _frameClock = Stopwatch.StartNew();
    private double _lastFrame, _shownHeat = 50, _aCpu, _aGpu, _aHub;
    private int _dataTicks;

    public HomeWindow()
    {
        Title = "Banco de pruebas: Coolant en WPF";
        Width = 1380; Height = 860; MinWidth = 1100; MinHeight = 680;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Theme.Bg; FontFamily = Theme.Ui; UseLayoutRounding = true;
        for (int i = 0; i < 60; i++) { _hCpu[i] = 55 + 3 * Math.Sin(i / 6.0); _hGpu[i] = 45 + 2 * Math.Sin(i / 8.0 + 1); }

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(56) });
        root.RowDefinitions.Add(new RowDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(296) });

        // Barra superior
        var bar = new DockPanel { Background = Theme.Bg2, LastChildFill = false };
        var logo = new Canvas { Width = 30, Height = 30, Margin = new Thickness(18, 13, 10, 13) };
        var lg = new TransformGroup(); lg.Children.Add(new ScaleTransform(.3, .3));
        logo.Children.Add(new Path { Data = Theme.Drop, Stroke = Theme.Accent, StrokeThickness = 7, RenderTransform = lg });
        var (lt, lrot) = Theme.MakeTurbine(15, 18.6, 7, Theme.Text, Theme.Bg2);
        logo.Children.Add(lt); _logoSpin = lrot;
        bar.Children.Add(logo);
        var word = Theme.T("coolant", 17, Theme.Text, Theme.Display, FontWeights.Medium); word.VerticalAlignment = VerticalAlignment.Center; word.Margin = new Thickness(0, 0, 40, 0);
        bar.Children.Add(word);
        foreach (var (n, on) in new[] { ("Inicio", true), ("Ventiladores", false), ("Modos", false), ("Batería", false) })
        {
            var nb = Theme.FlatButton(n, on, 14); nb.Margin = new Thickness(0, 10, 6, 10); nb.BorderThickness = new Thickness(0, 0, 0, on ? 2 : 0);
            bar.Children.Add(nb);
        }
        var sep = new Border { Height = 1, Background = Theme.Line, VerticalAlignment = VerticalAlignment.Bottom };
        var barHost = new Grid(); barHost.Children.Add(bar); barHost.Children.Add(sep);
        Grid.SetColumnSpan(barHost, 2); root.Children.Add(barHost);

        // Zona principal
        var stage = new Grid { ClipToBounds = true, Margin = new Thickness(25, 22, 25, 20) };
        stage.RowDefinitions.Add(new RowDefinition());
        stage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(stage, 1); root.Children.Add(stage);

        stage.Children.Add(Isotherms());

        var hero = new Grid();
        hero.ColumnDefinitions.Add(new ColumnDefinition());
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        hero.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_cpu.View, 0); Grid.SetColumn(_gpu.View, 2);
        hero.Children.Add(_cpu.View); hero.Children.Add(_gpu.View);
        var hub = BuildHub(out _hubSpin); Grid.SetColumn(hub, 1); hero.Children.Add(hub);
        stage.Children.Add(hero);

        var legend = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 14) };
        foreach (var s in new[] { "Anillo exterior: temperatura", "Interior: uso", "Límite de protección", "La gota se llena con la RAM" })
        { var t = Theme.T(s, 12.5, Theme.Muted); t.Margin = new Thickness(11, 0, 11, 0); legend.Children.Add(t); }
        Grid.SetRow(legend, 1); stage.Children.Add(legend);

        var modules = new UniformGrid { Columns = 4, Margin = new Thickness(-7, 0, -7, 0) };
        modules.Children.Add(Module("Perfil", Wrap(Theme.FlatButton("Eco", false), Theme.FlatButton("Silencioso", false), Theme.FlatButton("Equilibrado", false), Theme.FlatButton("Rendimiento", true))));
        modules.Children.Add(Module("Ventiladores", Stack(Theme.T("Curva Equilibrada", 16, Theme.Text, Theme.Display, FontWeights.Normal), Wrap(Theme.FlatButton("Auto", false), Theme.FlatButton("Manual", false), Theme.FlatButton("Curva", true)))));
        modules.Children.Add(Module("Batería", Stack(Theme.T("78 %", 20, Theme.Text, Theme.Display, FontWeights.Normal), Wrap(Theme.FlatButton("Máx. 80 %", true), Theme.FlatButton("Máx. 100 %", false)))));
        modules.Children.Add(Module("Protección", Stack(Theme.T("Límites: CPU 90, GPU 85 °C", 13, Theme.Muted), Theme.T("Última vez: nunca", 13, Theme.Muted))));
        Grid.SetRow(modules, 2); stage.Children.Add(modules);

        // Panel de supervisión
        var rail = new StackPanel { Margin = new Thickness(20, 22, 20, 22) };
        rail.Children.Add(Theme.T("Supervisión", 15, Theme.Text, null, FontWeights.Bold));
        _rCpu = RailRow(rail, "CPU"); rail.Children.Add(Spark(_sCpu));
        _rGpu = RailRow(rail, "GPU"); rail.Children.Add(Spark(_sGpu));
        _rCpuRpm = RailRow(rail, "Ventilador CPU"); _rGpuRpm = RailRow(rail, "Ventilador GPU");
        RailRow(rail, "Perfil").Text = "Rendimiento"; RailRow(rail, "Batería").Text = "78 %"; _rRam = RailRow(rail, "RAM del sistema");
        var railHost = new Border { Background = Theme.Bg2, BorderBrush = Theme.Line, BorderThickness = new Thickness(1, 0, 0, 0), Child = rail };
        Grid.SetRow(railHost, 1); Grid.SetColumn(railHost, 1); root.Children.Add(railHost);

        Content = root;
        Tick();
        _data.Tick += (_, _) => Tick();
        _data.Start();
        CompositionTarget.Rendering += OnFrame;
    }

    protected override void OnClosed(EventArgs e)
    {
        // Al cerrar no queda nada vivo: sin fotogramas, sin temporizador, y la ventana se puede recoger.
        CompositionTarget.Rendering -= OnFrame;
        _data.Stop();
        Content = null;
        base.OnClosed(e);
    }

    private void Tick()
    {
        _sim.Step();
        _cpu.Update(_sim.Cpu, _sim.CpuUse, _sim.CpuRpm);
        _gpu.Update(_sim.Gpu, _sim.GpuUse, _sim.GpuRpm);
        _liquidLevel.Y = 94 - _sim.Ram / 100 * 89;
        _ram.Text = $"{Math.Round(_sim.Ram)} %";
        _ramGb.Text = $"{_sim.Ram / 100 * 16:F1} de 16 GB";
        _rCpu.Text = $"{Math.Round(_sim.Cpu)} °C"; _rGpu.Text = $"{Math.Round(_sim.Gpu)} °C";
        _rCpuRpm.Text = Math.Round(_sim.CpuRpm).ToString("N0"); _rGpuRpm.Text = Math.Round(_sim.GpuRpm).ToString("N0");
        _rRam.Text = $"{Math.Round(_sim.Ram)} %";
        if (++_dataTicks % 2 == 0)
        {
            Array.Copy(_hCpu, 1, _hCpu, 0, 59); _hCpu[59] = _sim.Cpu;
            Array.Copy(_hGpu, 1, _hGpu, 0, 59); _hGpu[59] = _sim.Gpu;
            _sCpu.Points = SparkPoints(_hCpu); _sGpu.Points = SparkPoints(_hGpu);
        }
    }

    private void OnFrame(object sender, EventArgs e)
    {
        double now = _frameClock.Elapsed.TotalSeconds, dt = Math.Min(.1, now - _lastFrame);
        _lastFrame = now;
        // Velocidad visual proporcional a las RPM (reducida, como en la maqueta)
        _aCpu = (_aCpu + _sim.CpuRpm / 60 * 360 * .04 * dt) % 360;
        _aGpu = (_aGpu + _sim.GpuRpm / 60 * 360 * .04 * dt) % 360;
        _aHub = (_aHub + (_sim.CpuRpm + _sim.GpuRpm) / 120 * 360 * .02 * dt) % 360;
        _cpu.Spin.Angle = _aCpu; _gpu.Spin.Angle = _aGpu; _hubSpin.Angle = _aHub;
        _shownHeat += (Math.Max(_sim.Cpu, _sim.Gpu) - _shownHeat) * Math.Min(1, dt * 1.5);
        Color h = Theme.Heat(_shownHeat);
        Theme.Accent.Color = h;
        Theme.AccentSoft.Color = Color.FromArgb(34, h.R, h.G, h.B);
    }

    private static PointCollection SparkPoints(double[] h)
    {
        var pts = new PointCollection(h.Length);
        for (int i = 0; i < h.Length; i++) pts.Add(new Point(i / 59.0 * 256, 28 - (Math.Clamp(h[i], 30, 95) - 30) / 65 * 26));
        pts.Freeze();
        return pts;
    }

    private static UIElement Spark(Polyline line) => new Canvas { Height = 30, Width = 256, Margin = new Thickness(0, 4, 0, 6), Children = { line } };

    private static TextBlock RailRow(Panel rail, string name)
    {
        var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        row.Children.Add(Theme.T(name, 12.5, Theme.Muted));
        var v = Theme.T("–", 19, Theme.Text, Theme.Display, FontWeights.Normal);
        v.HorizontalAlignment = HorizontalAlignment.Right;
        row.Children.Add(v);
        rail.Children.Add(row);
        return v;
    }

    private static Border Module(string title, UIElement body)
    {
        var s = new StackPanel();
        var t = Theme.T(title, 15, Theme.Text, null, FontWeights.Bold); t.Margin = new Thickness(0, 0, 0, 12);
        s.Children.Add(t); s.Children.Add(body);
        return Theme.Card(s);
    }
    private static WrapPanel Wrap(params UIElement[] items) { var w = new WrapPanel(); foreach (var i in items) w.Children.Add(i); return w; }
    private static StackPanel Stack(params UIElement[] items) { var s = new StackPanel(); foreach (var i in items) { if (i is FrameworkElement f) f.Margin = new Thickness(0, 0, 0, 10); s.Children.Add(i); } return s; }

    private UIElement BuildHub(out RotateTransform spin)
    {
        var c = new Canvas { Width = 128, Height = 128 };
        var inner = new Canvas { RenderTransform = new TranslateTransform(14, 10) };
        c.Children.Add(inner);
        var ringBrush = new LinearGradientBrush(Theme.C(0x4FD8EB), Theme.C(0xFF5A36), 45); ringBrush.Freeze();
        var ring = new Ellipse { Width = 114, Height = 114, Stroke = ringBrush, StrokeThickness = 1.6, Opacity = .45 };
        Canvas.SetLeft(ring, 50 - 57); Canvas.SetTop(ring, 54 - 57); inner.Children.Add(ring);

        var liquid = new Canvas { Width = 100, Height = 100, Clip = Theme.Drop };
        liquid.Children.Add(new Rectangle { Width = 100, Height = 100, Fill = Theme.B(0x11161B) });
        var wave = Geometry.Parse("M -100,0 Q -87.5,-5 -75,0 T -50,0 T -25,0 T 0,0 T 25,0 T 50,0 T 75,0 T 100,0 T 125,0 T 150,0 V 120 H -100 Z");
        wave.Freeze();
        foreach (var (op, to, secs, dy) in new[] { (.18, 50.0, 3.2, 0.0), (.22, -50.0, 2.3, 2.0) })
        {
            var slide = new TranslateTransform();
            var tg = new TransformGroup(); tg.Children.Add(slide); tg.Children.Add(new TranslateTransform(0, dy)); tg.Children.Add(_liquidLevel);
            liquid.Children.Add(new Path { Data = wave, Fill = Theme.Frost, Opacity = op, RenderTransform = tg });
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, to, TimeSpan.FromSeconds(secs)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        inner.Children.Add(liquid);
        inner.Children.Add(new Path { Data = Theme.Drop, Stroke = Theme.Accent, StrokeThickness = 3.4, StrokeLineJoin = PenLineJoin.Round });
        var (turb, rot) = Theme.MakeTurbine(50, 62, 21, Theme.Text, Theme.Bg);
        inner.Children.Add(turb);
        spin = rot;

        var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        s.Children.Add(new Viewbox { Child = c, Width = 170, Height = 170 });
        var lbl = Theme.T("RAM", 12.5, Theme.Muted, null, FontWeights.Bold); lbl.HorizontalAlignment = HorizontalAlignment.Center; lbl.Margin = new Thickness(0, 6, 0, 2);
        s.Children.Add(lbl);
        _ram.HorizontalAlignment = HorizontalAlignment.Center; s.Children.Add(_ram);
        _ramGb.HorizontalAlignment = HorizontalAlignment.Center; s.Children.Add(_ramGb);
        return s;
    }

    private static UIElement Isotherms()
    {
        var c = new Canvas { Width = 1000, Height = 1000, IsHitTestVisible = false };
        for (int k = 0; k < 13; k++)
        {
            double b = 150 + k * 46, ph = k * .7;
            var fig = new PathFigure { IsClosed = true };
            var seg = new PolyLineSegment();
            for (int i = 0; i <= 120; i++)
            {
                double th = i / 120.0 * Math.PI * 2;
                double r = b + 14 * Math.Sin(3 * th + ph) + 9 * Math.Sin(5 * th - ph * 1.3) + 6 * Math.Sin(2 * th + k);
                var p = new Point(500 + r * Math.Cos(th), 500 + r * Math.Sin(th));
                if (i == 0) fig.StartPoint = p; else seg.Points.Add(p);
            }
            fig.Segments.Add(seg);
            var g = new PathGeometry(); g.Figures.Add(fig); g.Freeze();
            c.Children.Add(new Path { Data = g, Stroke = Theme.Accent, StrokeThickness = k % 4 == 0 ? 1.4 : .8, Opacity = (k % 4 == 0 ? .2 : .1) * (1 - k / 16.0) });
        }
        var rot = new RotateTransform(0, 500, 500);
        c.RenderTransform = rot;
        rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(220)) { RepeatBehavior = RepeatBehavior.Forever });
        return new Grid { Children = { c }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = 1000, Height = 1000 };
    }
}
