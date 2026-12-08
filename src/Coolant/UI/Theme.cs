using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Coolant.UI;

/// <summary>Colores, fuentes y formas de la marca (ver docs/diseno.md), y utilidades de dibujo GDI+.</summary>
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

    // Fuentes de la marca, cargadas desde fonts/ (si faltan, Segoe UI). Se cargan la primera vez que se pintan,
    // no al arrancar: Coolant puede pasar el día en la bandeja sin abrir la ventana.
    public static FontFamily Display => Fonts.Display;
    public static FontFamily Ui => Fonts.Ui;
    private static class Fonts
    {
        private static readonly PrivateFontCollection Pfc = new();
        public static readonly FontFamily Display, Ui;
        static Fonts()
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
        private static FontFamily? Find(string prefix)
        {
            foreach (var fam in Pfc.Families) if (fam.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return fam;
            return null;
        }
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
