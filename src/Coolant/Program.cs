using System.Diagnostics;
using Coolant.Hardware;
using Coolant.Platform;

namespace Coolant;

internal static class Program
{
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
