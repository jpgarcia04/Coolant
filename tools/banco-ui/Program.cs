using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;

namespace BancoUi;

// Uso: BancoUi.exe --wpf | --wpf-segoe | --winforms  [--auto]
// --wpf-segoe: igual que --wpf pero con Segoe UI en vez de Unbounded/Manrope (para aislar el coste de las fuentes).
// --wpf-vacia: una ventana WPF con un solo texto (¿el retraso es de WPF en este equipo o de nuestra pantalla?).
// --winforms-dibujo: el Inicio de la maqueta en WinForms dibujado a mano (GDI+), el plan B si WPF no cabe.
// --wpf-sw:    la pantalla completa pintada por software, sin GPU (¿el retraso es de la GPU o su controlador?).
// Abre la ventana, mide y a los 20 s escribe una línea en %LOCALAPPDATA%\Coolant\banco-ui.txt y sale.
// Con --auto no muestra el resumen al final (lo usa medir.ps1).
internal static class Program
{
    public static readonly Stopwatch SinceMain = Stopwatch.StartNew();
    public static bool Auto;

    [STAThread]
    private static int Main(string[] args)
    {
        Auto = Array.IndexOf(args, "--auto") >= 0;
        // Si algo falla, que quede escrito para que medir.ps1 lo enseñe.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Coolant");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "banco-ui-error.txt"), $"{DateTime.Now:s} {string.Join(" ", args)}\n{e.ExceptionObject}\n\n");
        };
        if (Array.IndexOf(args, "--winforms-dibujo") >= 0) RunWinFormsDrawn();
        else if (Array.IndexOf(args, "--winforms") >= 0) RunWinForms();
        else RunWpf(args);
        return 0;
    }

    // Métodos separados para que el modo WinForms no cargue WPF y al revés.
    [MethodImpl(MethodImplOptions.NoInlining)] private static void RunWinForms() => WinFormsBaseline.Run();
    [MethodImpl(MethodImplOptions.NoInlining)] private static void RunWinFormsDrawn() => WinFormsDrawn.Run();
    [MethodImpl(MethodImplOptions.NoInlining)] private static void RunWpf(string[] args) => WpfHome.Run(args);
}

/// <summary>Calendario común: primer fotograma → 5 s → 15 s (cierra la ventana) → 20 s (mide, guarda y sale).</summary>
internal sealed class Metrics
{
    private readonly string _mode;
    private double _procMs, _mainMs, _cpuPct, _builtMs, _loadedMs;
    private long _priv5, _ws5, _priv15, _ws15, _privClosed, _wsClosed;
    private TimeSpan _cpu5;
    private DateTime _wall5;

    public Metrics(string mode) => _mode = mode;

    /// <summary>Marca cuándo terminó de construirse la ventana (antes de mostrarla).</summary>
    public void Built() => _builtMs = Program.SinceMain.Elapsed.TotalMilliseconds;
    /// <summary>Marca cuándo terminó la maquetación (Loaded), antes del primer pintado.</summary>
    public void LaidOut() => _loadedMs = Program.SinceMain.Elapsed.TotalMilliseconds;

    public void FirstFrame()
    {
        _mainMs = Program.SinceMain.Elapsed.TotalMilliseconds;
        using var p = Process.GetCurrentProcess();
        _procMs = (DateTime.Now - p.StartTime).TotalMilliseconds;
    }

    /// <summary>Se llama una vez por segundo desde el primer fotograma. Devuelve qué hacer.</summary>
    public Step Tick(int second)
    {
        using var p = Process.GetCurrentProcess();
        p.Refresh();
        switch (second)
        {
            case 5:
                (_priv5, _ws5) = (p.PrivateMemorySize64, p.WorkingSet64);
                (_cpu5, _wall5) = (p.TotalProcessorTime, DateTime.UtcNow);
                return Step.None;
            case 15:
                (_priv15, _ws15) = (p.PrivateMemorySize64, p.WorkingSet64);
                double wall = (DateTime.UtcNow - _wall5).TotalMilliseconds;
                _cpuPct = (p.TotalProcessorTime - _cpu5).TotalMilliseconds / (wall * Environment.ProcessorCount) * 100;
                return Step.CloseWindow;
            case 20:
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                p.Refresh();
                (_privClosed, _wsClosed) = (p.PrivateMemorySize64, p.WorkingSet64);
                return Step.Finish;
            default:
                return Step.None;
        }
    }

    public string Save()
    {
        static string Mb(long b) => (b / 1048576.0).ToString("F1", CultureInfo.InvariantCulture);
        static string N(double v) => v.ToString("F1", CultureInfo.InvariantCulture);
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Coolant");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "banco-ui.txt");
        string header = File.Exists(file) ? "" :
            "fecha;modo;ventana_creada_ms;maquetada_ms;arranque_proceso_ms;arranque_main_ms;privada_abierta_mb;ws_abierta_mb;privada_15s_mb;ws_15s_mb;cpu_abierta_pct;privada_cerrada_mb;ws_cerrada_mb\n";
        string line = string.Join(";", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), _mode, _builtMs.ToString("F0", CultureInfo.InvariantCulture), _loadedMs.ToString("F0", CultureInfo.InvariantCulture),
            _procMs.ToString("F0", CultureInfo.InvariantCulture), _mainMs.ToString("F0", CultureInfo.InvariantCulture),
            Mb(_priv5), Mb(_ws5), Mb(_priv15), Mb(_ws15), N(_cpuPct), Mb(_privClosed), Mb(_wsClosed));
        File.AppendAllText(file, header + line + "\n");
        return $"Modo: {_mode}\n" +
               $"Arranque: {_procMs:F0} ms desde que arranca el proceso ({_mainMs:F0} ms desde Main; ventana construida a los {_builtMs:F0} ms)\n" +
               $"Con la ventana abierta: {Mb(_priv15)} MB privados, {Mb(_ws15)} MB working set, CPU {N(_cpuPct)} %\n" +
               $"Con la ventana cerrada: {Mb(_privClosed)} MB privados, {Mb(_wsClosed)} MB working set\n\n" +
               $"Guardado en {file}";
    }
}

internal enum Step { None, CloseWindow, Finish }

/// <summary>Datos simulados, parecidos a "Navegando" en la maqueta.</summary>
internal sealed class SimData
{
    private readonly Random _r = new(7);
    public double Cpu = 56, Gpu = 46, CpuUse = 22, GpuUse = 10, Ram = 62, CpuRpm = 3450, GpuRpm = 2800;
    private double N(double k) => (_r.NextDouble() - .5) * k;
    public void Step()
    {
        Cpu += (58 - Cpu) * .1 + N(1.2);
        Gpu += (47 - Gpu) * .1 + N(.7);
        CpuUse = Math.Clamp(CpuUse + (24 - CpuUse) * .3 + N(10), 1, 100);
        GpuUse = Math.Clamp(GpuUse + (11 - GpuUse) * .3 + N(6), 0, 100);
        Ram += (63 - Ram) * .05 + N(.4);
        CpuRpm = 506 + 73 * (30 + (Cpu - 50) * 1.2) + N(40);
        GpuRpm = 492 + 67.6 * (30 + (Gpu - 45) * 1.2) + N(40);
    }
}
