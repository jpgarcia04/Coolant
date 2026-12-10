using System.Diagnostics;
using Coolant.Hardware;
using Coolant.Platform;

namespace Coolant;

internal static class Program
{
    private static readonly TimeSpan AutostartDelay = TimeSpan.FromMinutes(3);

    /// <summary>Versión del csproj ("1.2.0"), sin el "+commit" que añade el SDK.</summary>
    public static string Version => Application.ProductVersion.Split('+')[0];

    public const string ExitArgument = "--exit";
    public const string ExitEventName = @"Local\Coolant.Exit";

    /// <summary>
    /// Pide a la instancia en marcha que salga (como "Salir" del menú: FanGuard devuelve los ventiladores a automático)
    /// y espera hasta 20 s a que no quede ningún Coolant.exe más (el vigilante se cierra solo al ver que Coolant ya no
    /// está y los ventiladores van en automático). Devuelve false si alguno sigue vivo.
    /// </summary>
    private static bool ExitRunning()
    {
        if (EventWaitHandle.TryOpenExisting(ExitEventName, out var ev))
            using (ev) ev.Set();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            var others = Process.GetProcessesByName("Coolant").Where(p => p.Id != Environment.ProcessId).ToList();
            bool any = others.Count > 0;
            foreach (var p in others) p.Dispose();
            if (!any) return true;
            Thread.Sleep(500);
        }
        return false;
    }

    [STAThread]
    private static void Main(string[] args)
    {
        // Modo vigilante: proceso aparte, sin interfaz (ver Hardware/FanWatchdog.cs).
        if (args.Length == 2 && args[0] == FanWatchdog.Argument && int.TryParse(args[1], out int parentPid))
        {
            Environment.ExitCode = FanWatchdog.Run(parentPid);
            return;
        }

        // Órdenes del instalador (Coolant-Setup.exe), sin interfaz:
        //   --exit            cierra la instancia en marcha de forma limpia (ventiladores a automático) y espera a que
        //                     terminen ella y su vigilante; necesario antes de actualizar o desinstalar.
        //   --autostart on|off  crea o borra la tarea de inicio con Windows (la misma que la opción del menú).
        if (args.Length >= 1 && args[0] == ExitArgument)
        {
            Environment.ExitCode = ExitRunning() ? 0 : 1;
            return;
        }
        if (args.Length == 2 && args[0] == "--autostart")
        {
            // Aquí no hay ventana para la pregunta que hace la opción del menú: desde una carpeta que cualquier programa
            // puede escribir, la tarea (que arranca Coolant como administrador sin UAC) directamente no se crea.
            string? err = args[1] != "on" ? Autostart.Disable()
                : Autostart.ExeInUserWritableFolder ? $"{Autostart.ExePath} no está en Program Files: no se crea la tarea"
                : Autostart.Enable();
            if (err is not null) FanWatchdog.Log($"instalador: inicio con Windows {args[1]}: {err}");
            Environment.ExitCode = err is null || args[1] == "off" ? 0 : 1; // "off" sin tarea no es un error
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
        // El evento de salida existe desde el principio (TrayContext abre este mismo): así el instalador puede pedir salir
        // también durante la espera de arranque y mientras WMI se prepara.
        using var exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);

        ApplicationConfiguration.Initialize();

        // Al iniciar sesión, los servicios de Acer también le preguntan cosas al controlador embebido. Los dos cuelgues
        // del EC del 2026-12-08 pasaron en los primeros minutos tras encender, con Coolant arrancando con Windows (y
        // consultas de 0,5-2,6 s, cuando lo normal son ~11 ms). Por si acaso, desde la tarea de inicio Coolant espera
        // antes de hablar con el firmware. Los ventiladores siguen en automático (manda el firmware) mientras tanto.
        bool showRequested = false;
        if (startInTray)
        {
            FanWatchdog.Log($"coolant: arranque con Windows: espero {AutostartDelay.TotalSeconds:F0} s antes de hablar con el firmware");
            var wait = StartupWait.Run(AutostartDelay, exitSignal, showSignal); // con icono en la bandeja y "Salir"
            if (wait.ExitRequested)
            {
                FanWatchdog.Log("coolant: salida pedida durante la espera de arranque (no se llegó a hablar con el firmware)");
                return;
            }
            showRequested = wait.ShowRequested;
            startup.Restart(); // la espera no es tiempo de arranque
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
            Application.Run(new TrayContext(wmi, battery, startup, showWindow: !startInTray || showRequested, showSignal));
        }
    }
}
