using System.Diagnostics;
using Coolant.Hardware;
using Coolant.Platform;

namespace Coolant;

internal static class Program
{
    private static readonly TimeSpan AutostartDelay = TimeSpan.FromSeconds(90);

    [STAThread]
    private static void Main(string[] args)
    {
        // Modo vigilante: proceso aparte, sin interfaz (ver Hardware/FanWatchdog.cs).
        if (args.Length == 2 && args[0] == FanWatchdog.Argument && int.TryParse(args[1], out int parentPid))
        {
            Environment.ExitCode = FanWatchdog.Run(parentPid);
            return;
        }

        var startup = Stopwatch.StartNew();
        // --tray: arranque desde la tarea programada al iniciar sesión; no abre la ventana.
        bool startInTray = args.Contains(Autostart.TrayArgument, StringComparer.OrdinalIgnoreCase);

        using var mutex = new Mutex(true, @"Local\Coolant.SingleInstance", out bool first);
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Coolant.Show");
        if (!first)
        {
            // Ya hay una instancia (quizá solo en la bandeja): que muestre su ventana.
            if (!startInTray) showSignal.Set();
            return;
        }

        ApplicationConfiguration.Initialize();

        // Al iniciar sesión, los servicios de Acer también le preguntan cosas al controlador embebido. Los dos cuelgues
        // del EC del 2026-12-08 pasaron en los primeros minutos tras encender, con Coolant arrancando con Windows (y
        // consultas de 0,5-2,6 s, cuando lo normal son ~11 ms). Por si acaso, desde la tarea de inicio Coolant espera
        // antes de hablar con el firmware. Los ventiladores siguen en automático (manda el firmware) mientras tanto.
        if (startInTray)
        {
            FanWatchdog.Log($"coolant: arranque con Windows: espero {AutostartDelay.TotalSeconds:F0} s antes de hablar con el firmware");
            Thread.Sleep(AutostartDelay);
        }

        // Justo al iniciar sesión, el servicio WMI puede tardar unos segundos en estar listo.
        var wmi = AcerWmi.TryOpen();
        for (int i = 0; wmi is null && startInTray && i < 10; i++)
        {
            Thread.Sleep(2000);
            wmi = AcerWmi.TryOpen();
        }
        if (wmi is null)
        {
            MessageBox.Show(
                "No encuentro la interfaz WMI de Acer (AcerGamingFunction).\n" +
                "¿Estás en un Acer compatible y con permisos de administrador?",
                "Coolant", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var battery = BatteryWmi.TryOpen(); // null si este equipo no tiene BatteryControl
        using (wmi)
        {
            Application.Run(new TrayContext(wmi, battery, startup, showWindow: !startInTray, showSignal));
        }
    }
}
