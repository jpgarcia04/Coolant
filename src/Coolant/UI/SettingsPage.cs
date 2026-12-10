using Coolant.Hardware;
using Coolant.Platform;

namespace Coolant.UI;

/// <summary>
/// Pestaña Ajustes (icono de la derecha de la barra, como en la maqueta de design/prototipo): las preferencias que antes
/// estaban en el menú del icono de la bandeja, y «Acerca de». Solo dibuja y avisa con eventos: cada cambio lo aplica
/// TrayContext con los mismos métodos de siempre. No consulta el firmware. Si no cabe (ventana baja o estrecha), se
/// desplaza con la rueda del ratón.
/// </summary>
internal sealed class SettingsPage
{
    public const string RepoUrl = "https://github.com/jpgarcia04/coolant";
    private const string IssuesUrl = RepoUrl + "/issues/new/choose";
    private const string AuthorName = "Juan Pablo García";
    private const string AuthorLogin = "jpgarcia04";
    private const string AuthorUrl = "https://github.com/" + AuthorLogin;

    public enum NitroKeyState { Off, Learning, On }

    // ── Estado (lo pone TrayContext) ──────────────────────────────────────────────
    /// <summary>Tarea de inicio con Windows; null mientras se consulta (schtasks tarda unas décimas).</summary>
    public Autostart.State? AutostartState { get; set; }
    public bool StartupAnimation { get; set; }
    public NitroKeyState NitroKey { get; set; }
    /// <summary>Atajo del límite de carga ("Ctrl+Alt+Mayús+B"); null si el equipo no tiene límite de carga.</summary>
    public string? BatteryHotkey { get; set; }
    public bool BatteryHotkeyRegistered { get; set; }
    public bool ProfileSuggestions { get; set; }
    public bool BlackBox { get; set; }
    public bool TrayHeatIcon { get; set; }

    // ── «Acerca de» (lo pone MainForm) ────────────────────────────────────────────
    public long MemoryMb { get; set; }
    public TimeSpan Startup { get; set; }

    public event Action? AutostartToggled, AnimationToggled, NitroKeyToggled, SuggestionsToggled, EditRulesRequested,
        BlackBoxToggled, TrayHeatToggled, DataFolderRequested;

    private readonly Action _invalidate;
    private float _scroll, _content, _view;

    public SettingsPage(Action invalidate) => _invalidate = invalidate;

    public void Invalidate() => _invalidate();

    /// <summary>Rueda del ratón: 60 px lógicos por muesca.</summary>
    public void Wheel(int delta)
    {
        float before = _scroll;
        _scroll = Math.Clamp(_scroll - delta / 120f * 60, 0, Math.Max(0, _content - _view));
        if (_scroll != before) _invalidate();
    }

    private enum Kind { Switch, Keys }

    private readonly record struct Row(string Title, string Text, Kind Kind, bool On, Action? Click,
        bool Busy = false, string? Link = null, Action? LinkClick = null);

    private List<Row> Rows()
    {
        var a = AutostartState;
        var rows = new List<Row>
        {
            new("Iniciar con Windows", a switch
            {
                Autostart.State.OtherPath => "La tarea de inicio apunta a otra copia de Coolant. Actívalo para que arranque esta.",
                Autostart.State.Unknown => "No se pudo consultar la tarea de inicio de Windows.",
                _ => "Arranca en la bandeja al iniciar sesión, sin aviso de UAC. Espera 3 minutos antes de hablar con el firmware.",
            }, Kind.Switch, a == Autostart.State.On, () => AutostartToggled?.Invoke(), Busy: a is null),
            new("Animación al abrir", "La gota que se llena al abrir la ventana. Nunca sale al arrancar con Windows.",
                Kind.Switch, StartupAnimation, () => AnimationToggled?.Invoke()),
            new("Tecla NitroSense abre Coolant", NitroKey == NitroKeyState.Learning
                    ? "Pulsa ahora la tecla NitroSense para que Coolant la aprenda (tienes 10 segundos)."
                    : "La tecla NitroSense del teclado abre y cierra esta ventana. Al desactivarlo, vuelve a abrir NitroSense.",
                Kind.Switch, NitroKey != NitroKeyState.Off, () => NitroKeyToggled?.Invoke(), Busy: NitroKey == NitroKeyState.Learning),
        };
        if (BatteryHotkey is not null)
            rows.Add(new("Atajo de carga máxima", BatteryHotkeyRegistered
                    ? "Alterna el límite de carga entre 80 % y 100 % desde cualquier sitio, sin abrir Coolant."
                    : "No se pudo registrar: probablemente otro programa usa esta combinación.",
                Kind.Keys, BatteryHotkeyRegistered, null));
        rows.Add(new("Sugerencias de perfil", "Una línea discreta en el módulo Perfil. Coolant nunca cambia el perfil solo.",
            Kind.Switch, ProfileSuggestions, () => SuggestionsToggled?.Invoke(),
            Link: "Editar reglas por app…", LinkClick: () => EditRulesRequested?.Invoke()));
        rows.Add(new("Caja negra (historial)", "Anota cada 10 s lo que Coolant ya lee: 48 h en unos 270 KB. Apagarla no borra lo anotado.",
            Kind.Switch, BlackBox, () => BlackBoxToggled?.Invoke()));
        rows.Add(new("Gota con color de temperatura", "Con la ventana cerrada, el icono de la bandeja pasa a ámbar, naranja o rojo si la CPU o la GPU se calientan, y a «!» si algo falla.",
            Kind.Switch, TrayHeatIcon, () => TrayHeatToggled?.Invoke()));
        return rows;
    }

    public void Draw(Graphics g, RectangleF r, DrawnPanel panel)
    {
        g.Clear(Gfx.Bg);
        _view = r.Height;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, _content - _view));
        using var fh = Gfx.F(Gfx.Display, 22f);
        using var tb = new SolidBrush(Gfx.Text);
        float m = 24, w = r.Width - 2 * m, top = -_scroll;
        g.DrawString("Ajustes", fh, tb, m, 22 + top);

        // Dos columnas si caben; si no (monitor vertical estrecho), «Acerca de» va debajo.
        bool two = w >= 820;
        float gap = 20, leftW = two ? (w - gap) * .57f : w;
        float leftBottom = DrawPreferences(g, panel, m, 70 + top, leftW);
        float aboutX = two ? m + leftW + gap : m, aboutY = two ? 70 + top : leftBottom + 16;
        float aboutBottom = DrawAbout(g, panel, aboutX, aboutY, two ? w - gap - leftW : w);
        _content = Math.Max(leftBottom, aboutBottom) + _scroll + 24;

        if (_content > _view + 1) // barra de desplazamiento fina, solo si hace falta
        {
            float h = Math.Max(30, _view * _view / _content), y = (_view - h) * (_scroll / (_content - _view));
            using var path = Gfx.Rounded(new RectangleF(r.Width - 7, y + 2, 4, h - 4), 2);
            using var b = new SolidBrush(Gfx.Dim);
            g.FillPath(b, path);
        }
    }

    private static void CardBox(Graphics g, RectangleF box)
    {
        using var path = Gfx.Rounded(box, 10);
        using var pb = new SolidBrush(Gfx.Panel);
        using var lp = new Pen(Gfx.Line);
        g.FillPath(pb, path);
        g.DrawPath(lp, path);
    }

    /// <summary>Tarjeta de preferencias: una fila por ajuste, con el texto a la izquierda y el control a la derecha.</summary>
    private float DrawPreferences(Graphics g, DrawnPanel panel, float x, float y, float w)
    {
        using var ft = Gfx.F(Gfx.Ui, 15f, FontStyle.Bold);
        using var fs = Gfx.F(Gfx.Ui, 13f);
        using var fl = Gfx.F(Gfx.Ui, 13f, FontStyle.Bold);
        using var fk = Gfx.F(Gfx.Ui, 12f, FontStyle.Bold);
        using var tb = new SolidBrush(Gfx.Text);
        using var mb = new SolidBrush(Gfx.Muted);
        using var lb = new SolidBrush(MainForm.AccentColor);
        const float pad = 20, vpad = 15;

        var rows = Rows();
        // Primero se mide (el alto de cada fila depende de cuántas líneas ocupe su texto) y luego se dibuja.
        var heights = new float[rows.Count];
        var controlW = new float[rows.Count];
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            controlW[i] = row.Kind == Kind.Switch ? 42 : KeysWidth(g, fk);
            float textW = Math.Max(120, w - 2 * pad - controlW[i] - 20);
            float h = g.MeasureString(row.Title, ft, (int)textW).Height + 3 + g.MeasureString(row.Text, fs, (int)textW).Height;
            if (row.Link is { } lk) h += 6 + g.MeasureString(lk, fl).Height;
            heights[i] = Math.Max(26, h) + 2 * vpad;
        }
        var card = new RectangleF(x, y, w, heights.Sum() + 8);
        CardBox(g, card);

        float ry = y + 4;
        using var sep = new Pen(Gfx.Line);
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (i > 0) g.DrawLine(sep, x + pad, ry, card.Right - pad, ry);
            float textW = Math.Max(120, w - 2 * pad - controlW[i] - 20);
            float ty = ry + vpad;
            g.DrawString(row.Title, ft, tb, new RectangleF(x + pad, ty, textW, 400));
            ty += g.MeasureString(row.Title, ft, (int)textW).Height + 3;
            g.DrawString(row.Text, fs, mb, new RectangleF(x + pad, ty, textW, 400));
            ty += g.MeasureString(row.Text, fs, (int)textW).Height;
            if (row.Link is { } link)
            {
                var sz = g.MeasureString(link, fl);
                g.DrawString(link, fl, lb, x + pad, ty + 6);
                if (row.LinkClick is { } act) panel.Hit(new RectangleF(x + pad, ty + 4, sz.Width, sz.Height + 4), act);
            }

            float cx = card.Right - pad - controlW[i], cy = ry + heights[i] / 2;
            if (row.Kind == Kind.Switch)
            {
                var sw = new RectangleF(cx, cy - 12, 42, 24);
                DrawSwitch(g, sw, row.On, row.Busy);
                if (row.Click is { } click) panel.Hit(RectangleF.Inflate(sw, 8, 8), click);
            }
            else DrawKeys(g, fk, cx, cy - 13, row.On);
            ry += heights[i];
        }
        return card.Bottom;
    }

    private static void DrawSwitch(Graphics g, RectangleF r, bool on, bool busy)
    {
        Color accent = MainForm.AccentColor;
        int alpha = busy ? 110 : 255;
        using (var path = Gfx.Rounded(r, r.Height / 2))
        {
            using var fill = new SolidBrush(on ? Color.FromArgb(alpha, accent) : Color.FromArgb(alpha, Gfx.C(0x14181D)));
            using var border = new Pen(on ? Color.FromArgb(alpha, accent) : Gfx.Line, 1.2f);
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }
        float d = r.Height - 8, kx = on ? r.Right - 4 - d : r.X + 4;
        using var knob = new SolidBrush(Color.FromArgb(alpha, on ? Gfx.Bg : Gfx.Muted));
        g.FillEllipse(knob, kx, r.Y + 4, d, d);
    }

    private static readonly string[] Keycaps = ["Ctrl", "Alt", "Mayús", "B"];

    private static float KeysWidth(Graphics g, Font f) => Keycaps.Sum(k => g.MeasureString(k, f).Width + 14) + 6 * (Keycaps.Length - 1);

    private static void DrawKeys(Graphics g, Font f, float x, float y, bool on)
    {
        using var kb = new SolidBrush(Gfx.Raised);
        using var kp = new Pen(Gfx.Line);
        using var tb = new SolidBrush(on ? Gfx.Text : Gfx.Dim);
        foreach (var k in Keycaps)
        {
            var sz = g.MeasureString(k, f);
            var box = new RectangleF(x, y, sz.Width + 14, 26);
            using (var path = Gfx.Rounded(box, 6)) { g.FillPath(kb, path); g.DrawPath(kp, path); }
            g.DrawString(k, f, tb, x + 7, y + (26 - sz.Height) / 2 + 1);
            x = box.Right + 6;
        }
    }

    /// <summary>«Acerca de»: logo, versión, autor, datos para un informe de fallo y enlaces.</summary>
    private float DrawAbout(Graphics g, DrawnPanel panel, float x, float y, float w)
    {
        using var fw = Gfx.F(Gfx.Display, 22f);
        using var ft = Gfx.F(Gfx.Ui, 15f, FontStyle.Bold);
        using var fs = Gfx.F(Gfx.Ui, 13f);
        using var fp = Gfx.F(Gfx.Ui, 13f, FontStyle.Bold);
        using var fsm = Gfx.F(Gfx.Ui, 11.5f, FontStyle.Bold);
        using var fv = Gfx.F(Gfx.Display, 16f);
        using var tb = new SolidBrush(Gfx.Text);
        using var mb = new SolidBrush(Gfx.Muted);
        using var db = new SolidBrush(Gfx.Dim);
        using var lb = new SolidBrush(MainForm.AccentColor);
        const float pad = 22;
        float iw = w - 2 * pad;

        // Se dibuja en dos pasadas: la primera solo mide (sin pintar ni registrar clics) para saber el alto de la tarjeta.
        float Layout(bool paint)
        {
            float cy = y + pad;
            if (paint)
            {
                var st = g.Save();
                g.TranslateTransform(x + pad, cy);
                g.ScaleTransform(.56f, .56f);
                using (var p = new Pen(MainForm.AccentColor, 5)) g.DrawPath(p, Gfx.Drop);
                g.TranslateTransform(50, 62);
                g.ScaleTransform(.46f, .46f);
                g.FillPath(tb, Gfx.Turbine);
                g.Restore(st);
                g.DrawString("coolant", fw, tb, x + pad + 70, cy + 4);
                g.DrawString($"Versión {Program.Version}", fp, mb, x + pad + 72, cy + 34);
            }
            cy += 70;
            const string tagline = "Control de ventiladores, perfiles y batería para portátiles Acer Nitro. Alternativa ligera a NitroSense.";
            float th = g.MeasureString(tagline, fs, (int)iw).Height;
            if (paint) g.DrawString(tagline, fs, mb, new RectangleF(x + pad, cy, iw, th + 2));
            cy += th + 18;

            if (paint)
            {
                g.DrawString("Hecho por", fsm, db, x + pad, cy);
                g.DrawString(AuthorName, ft, tb, x + pad, cy + 18);
                float nw = g.MeasureString(AuthorName, ft).Width;
                string login = "@" + AuthorLogin;
                var lsz = g.MeasureString(login, fp);
                float lx = x + pad + nw + 8, ly = cy + 20;
                if (lx + lsz.Width > x + pad + iw) { lx = x + pad; ly = cy + 40; } // no cabe al lado: debajo
                g.DrawString(login, fp, lb, lx, ly);
                panel.Hit(new RectangleF(lx, ly - 2, lsz.Width, lsz.Height + 4), () => ShellOpen.Url(AuthorUrl));
                cy = Math.Max(cy + 44, ly + lsz.Height + 4);
            }
            else cy += x + pad + g.MeasureString(AuthorName, ft).Width + 8 + g.MeasureString("@" + AuthorLogin, fp).Width > x + pad + iw ? 62 : 44;
            cy += 12;

            // Datos útiles para un informe de fallo
            var facts = new (string Label, string Value)[]
            {
                ("Memoria en uso", MemoryMb > 0 ? $"{MemoryMb} MB" : "–"),
                ("Tiempo en abrir", Startup > TimeSpan.Zero ? $"{Startup.TotalMilliseconds:F0} ms" : "–"),
                ("Modelo", ModelSupport.ModelName ?? "desconocido"),
                ("Control de ventiladores", ModelSupport.FanControlTested ? "Probado" : "Sin probar"),
            };
            float colW = (iw - 16) / 2;
            for (int i = 0; i < facts.Length; i++)
            {
                float fx = x + pad + (i % 2) * (colW + 16), fy = cy + (i / 2) * 50;
                if (!paint) continue;
                g.DrawString(MainForm.FitText(g, facts[i].Label, fsm, colW), fsm, db, fx, fy);
                g.DrawString(MainForm.FitText(g, facts[i].Value, fv, colW), fv, tb, fx, fy + 18);
            }
            cy += 100 + 6;

            // Enlaces: se abren sin permisos de administrador (ver Platform/ShellOpen.cs)
            float px = x + pad, py = cy;
            foreach (var (text, act) in new (string, Action)[]
            {
                ("github.com/jpgarcia04/coolant", () => ShellOpen.Url(RepoUrl)),
                ("Informar de un problema", () => ShellOpen.Url(IssuesUrl)),
                ("Carpeta de datos", () => DataFolderRequested?.Invoke()),
            })
            {
                float pw = g.MeasureString(text, fp).Width + 20;
                if (px + pw > x + pad + iw && px > x + pad) { px = x + pad; py += 40; }
                px = paint ? MainForm.Pill(g, panel, text, fp, px, py, false, act) + 8 : px + pw + 8;
            }
            cy = py + 32 + 16;

            const string legal = "Código abierto con licencia MIT. No está afiliado a Acer: Acer, Nitro y NitroSense son marcas de Acer Inc.";
            float lh = g.MeasureString(legal, fsm, (int)iw).Height;
            if (paint) g.DrawString(legal, fsm, db, new RectangleF(x + pad, cy, iw, lh + 2));
            return cy + lh + pad;
        }

        float bottom = Layout(paint: false);
        CardBox(g, new RectangleF(x, y, w, bottom - y));
        Layout(paint: true);
        return bottom;
    }
}
