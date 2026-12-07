using System.Runtime.InteropServices;

namespace Coolant;

/// <summary>
/// Aviso propio en pantalla (como el del volumen): abajo en el centro, sin robar el foco, y se
/// oculta solo. No depende de las notificaciones de Windows, que pueden estar desactivadas o
/// silenciadas por "No molestar".
/// </summary>
internal sealed class OsdForm : Form
{
    private const int WS_EX_TOPMOST = 0x8;
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private readonly Label _text = new()
    {
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleCenter,
        ForeColor = Color.White,
        BackColor = Color.Transparent,
    };
    private readonly System.Windows.Forms.Timer _hide = new();

    public OsdForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(32, 32, 32);
        Font = new Font("Segoe UI", 11f);
        Controls.Add(_text);
        _hide.Tick += (_, _) => { _hide.Stop(); Hide(); };
        _text.Click += (_, _) => Hide();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Esquinas redondeadas en Windows 11 (en Windows 10 la llamada falla y no pasa nada).
        int round = 2; // DWMWCP_ROUND
        _ = DwmSetWindowAttribute(Handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
    }

    public void ShowMessage(string text, bool warning)
    {
        _text.Text = text;
        BackColor = warning ? Color.FromArgb(120, 40, 20) : Color.FromArgb(32, 32, 32);

        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        var size = TextRenderer.MeasureText(text, Font, new Size(area.Width / 2, 0), TextFormatFlags.WordBreak);
        ClientSize = new Size(size.Width + 40, size.Height + 24);
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Bottom - Height - 64);

        Show();
        _hide.Stop();
        _hide.Interval = Math.Clamp(text.Length * 60, 1800, 6000); // más tiempo si hay más que leer
        _hide.Start();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
