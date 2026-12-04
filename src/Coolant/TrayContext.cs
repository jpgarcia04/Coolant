using System.Diagnostics;
using Coolant.Hardware;

namespace Coolant;

/// <summary>
/// Icono en la bandeja + ventana pequeña con sensores. Solo lectura.
/// Lee cada 2 s con la ventana abierta y cada 10 s si solo está el icono (menos CPU en reposo).
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private const int FastMs = 2000;
    private const int SlowMs = 10000;

    private readonly AcerWmi _wmi;
    private readonly NotifyIcon _tray;
    private readonly MainForm _form;
    private readonly System.Windows.Forms.Timer _timer;

    public TrayContext(AcerWmi wmi, Stopwatch startup)
    {
        _wmi = wmi;
        _form = new MainForm();
        _form.VisibleChanged += (_, _) => _timer!.Interval = _form.Visible ? FastMs : SlowMs;

        var menu = new ContextMenuStrip();
        menu.Items.Add("Abrir", null, (_, _) => ShowForm());
        menu.Items.Add("Salir", null, (_, _) => ExitThread());

        _tray = new NotifyIcon
        {
            Icon = SystemIcons.Application, // TODO: icono propio
            Text = "Coolant",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleForm(); };

        _timer = new System.Windows.Forms.Timer { Interval = FastMs };
        _timer.Tick += (_, _) => Refresh();

        Refresh();
        ShowForm();
        _form.SetStartupTime(startup.Elapsed);
        _timer.Start();
    }

    private void Refresh()
    {
        SensorSnapshot s;
        try { s = _wmi.ReadAll(); }
        catch (Exception ex) { _tray.Text = "Coolant: error de lectura"; Debug.WriteLine(ex); return; }

        // NotifyIcon.Text admite como máximo 63 caracteres
        string tip = $"CPU {Fmt(s.CpuTemp)}°C · GPU {Fmt(s.GpuTemp)}°C · {ProfileName(s.Profile)}";
        _tray.Text = tip.Length > 63 ? tip[..63] : tip;

        if (_form.Visible) _form.UpdateSensors(s);
    }

    private void ShowForm()
    {
        _form.Show();
        _form.Activate();
        Refresh();
    }

    private void ToggleForm()
    {
        if (_form.Visible) _form.Hide(); else ShowForm();
    }

    protected override void ExitThreadCore()
    {
        _timer.Stop();
        _tray.Visible = false;
        _tray.Dispose();
        _form.AllowClose = true;
        _form.Close();
        base.ExitThreadCore();
    }

    internal static string Fmt(int? v) => v?.ToString() ?? "–";

    internal static string ProfileName(PerformanceProfile? p) => p switch
    {
        PerformanceProfile.Quiet => "Silencioso",
        PerformanceProfile.Balanced => "Equilibrado",
        PerformanceProfile.Performance => "Rendimiento",
        PerformanceProfile.Turbo => "Turbo",
        PerformanceProfile.Eco => "Eco",
        _ => "?",
    };
}
