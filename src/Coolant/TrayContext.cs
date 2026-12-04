using System.Diagnostics;
using Coolant.Hardware;

namespace Coolant;

/// <summary>
/// Icono en la bandeja + ventana. Lee cada 2 s con la ventana abierta y cada 10 s si solo está
/// el icono (menos CPU en reposo); en modo manual de ventiladores lee siempre cada 2 s para que
/// el límite de temperatura de FanGuard reaccione rápido.
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private const int FastMs = 2000;
    private const int SlowMs = 10000;

    private readonly AcerWmi _wmi;
    private readonly FanGuard _fans;
    private readonly NotifyIcon _tray;
    private readonly MainForm _form;
    private readonly System.Windows.Forms.Timer _timer;

    public TrayContext(AcerWmi wmi, Stopwatch startup)
    {
        _wmi = wmi;
        _fans = new FanGuard(wmi);
        _timer = new System.Windows.Forms.Timer { Interval = FastMs };
        _timer.Tick += (_, _) => Refresh();

        _form = new MainForm(wmi.GetSupportedProfiles() ?? 0);
        _form.VisibleChanged += (_, _) => UpdateInterval();
        _form.ProfileRequested += OnProfileRequested;
        _form.FanRequested += OnFanRequested;

        var menu = new ContextMenuStrip();
        menu.Items.Add("Abrir", null, (_, _) => ShowForm());
        menu.Items.Add("Ventiladores en automático", null, (_, _) => OnFanRequested(false, 0));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Salir", null, (_, _) => ExitThread());

        _tray = new NotifyIcon
        {
            Icon = SystemIcons.Application, // TODO: icono propio
            Text = "Coolant",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleForm(); };

        // Si al arrancar los ventiladores están en manual (p. ej., tras un cierre forzado), lo mostramos tal cual.
        var modes = wmi.GetFanModes();
        _form.SetFanManualUi(modes.Cpu == FanMode.Manual || modes.Gpu == FanMode.Manual);

        Refresh();
        ShowForm();
        _form.SetStartupTime(startup.Elapsed);
        _timer.Start();
    }

    private void OnProfileRequested(PerformanceProfile profile)
    {
        bool ok;
        try { ok = _wmi.SetProfile(profile); }
        catch (Exception ex) { Debug.WriteLine(ex); ok = false; }
        if (!ok) _tray.ShowBalloonTip(3000, "Coolant", $"El firmware rechazó el perfil {ProfileName(profile)}.", ToolTipIcon.Warning);
        Refresh();
    }

    private void OnFanRequested(bool manual, int percent)
    {
        bool ok;
        try { ok = manual ? (_fans.ManualActive ? _fans.SetSpeed(percent) : _fans.SetManual(percent)) : _fans.RestoreAuto(); }
        catch (Exception ex) { Debug.WriteLine(ex); _fans.RestoreAuto(); ok = false; }
        if (!ok) _tray.ShowBalloonTip(3000, "Coolant", "No se pudo aplicar el modo de ventiladores. Quedan en automático.", ToolTipIcon.Warning);
        _form.SetFanManualUi(_fans.ManualActive);
        UpdateInterval();
        Refresh();
    }

    private void UpdateInterval() => _timer.Interval = _form.Visible || _fans.ManualActive ? FastMs : SlowMs;

    private void Refresh()
    {
        SensorSnapshot s;
        try { s = _wmi.ReadAll(); }
        catch (Exception ex) { _tray.Text = "Coolant: error de lectura"; Debug.WriteLine(ex); return; }

        if (_fans.CheckTemperatures(s))
        {
            _form.SetFanManualUi(false);
            UpdateInterval();
            _tray.ShowBalloonTip(5000, "Coolant",
                $"Temperatura alta (CPU {Fmt(s.CpuTemp)} °C, GPU {Fmt(s.GpuTemp)} °C): ventiladores en automático.",
                ToolTipIcon.Warning);
        }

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
        _fans.Dispose(); // vuelve a automático si estaba en manual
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
