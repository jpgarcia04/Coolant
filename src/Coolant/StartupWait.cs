namespace Coolant;

/// <summary>
/// La espera al arrancar con Windows (Program.AutostartDelay), con icono en la bandeja desde el primer segundo. Antes el
/// proceso dormía 3 minutos sin icono: abrir Coolant no hacía nada hasta que acababa, y el instalador no podía pedirle
/// que saliera (y te decía que lo cerraras "desde el icono de la gota", que aún no estaba). Durante la espera no se habla
/// con el firmware, igual que antes: solo cambia que se ve y que se puede cerrar.
/// </summary>
internal sealed class StartupWait : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _status = new() { Enabled = false };
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private readonly EventWaitHandle _exitSignal;
    private readonly EventWaitHandle _showSignal;
    private readonly DateTime _end;

    /// <summary>El usuario o el instalador (Coolant.exe --exit) pidió salir durante la espera.</summary>
    public bool ExitRequested { get; private set; }

    /// <summary>Alguien abrió Coolant durante la espera: al terminar se abre la ventana.</summary>
    public bool ShowRequested { get; private set; }

    /// <summary>Espera con el icono en la bandeja y vuelve al terminar (o al pedir salir).</summary>
    public static StartupWait Run(TimeSpan delay, EventWaitHandle exitSignal, EventWaitHandle showSignal)
    {
        var wait = new StartupWait(delay, exitSignal, showSignal);
        Application.Run(wait);
        return wait;
    }

    private StartupWait(TimeSpan delay, EventWaitHandle exitSignal, EventWaitHandle showSignal)
    {
        _exitSignal = exitSignal;
        _showSignal = showSignal;
        _end = DateTime.UtcNow + delay;

        var menu = new ContextMenuStrip();
        menu.Items.Add(_status);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Salir", null, (_, _) => Quit());
        _icon = new NotifyIcon { Icon = AppIcon.Small, ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) RequestShow(); };

        _tick.Tick += (_, _) => OnTick();
        UpdateTexts();
        _tick.Start();
    }

    private void OnTick()
    {
        if (_exitSignal.WaitOne(0)) { Quit(); return; }
        if (_showSignal.WaitOne(0)) RequestShow();
        if (DateTime.UtcNow >= _end) { ExitThread(); return; }
        UpdateTexts();
    }

    private string Remaining()
    {
        var left = _end - DateTime.UtcNow;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        return $"{(int)left.TotalMinutes}:{left.Seconds:00}";
    }

    private void UpdateTexts()
    {
        string left = Remaining();
        _icon.Text = $"Coolant: empieza en {left}";
        _status.Text = $"Empieza en {left} (espera tras iniciar sesión)";
    }

    private void RequestShow()
    {
        ShowRequested = true;
        _icon.ShowBalloonTip(8000, "Coolant",
            $"Empieza en {Remaining()}. Al iniciar sesión, Coolant espera 3 minutos antes de hablar con el firmware, " +
            "para no coincidir con los servicios de Acer. La ventana se abrirá entonces.", ToolTipIcon.Info);
    }

    private void Quit()
    {
        ExitRequested = true;
        ExitThread();
    }

    protected override void ExitThreadCore()
    {
        _tick.Stop();
        _tick.Dispose();
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
        base.ExitThreadCore();
    }
}
