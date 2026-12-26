using System.Diagnostics;

namespace Coolant.Hardware;

/// <summary>
/// Vigilante de ventiladores: un segundo proceso (Coolant.exe --watchdog &lt;pid&gt;) que Coolant lanza al
/// pasar a modo manual. Cubre lo que FanGuard no puede cubrir desde dentro de Coolant:
///   - si Coolant muere sin ejecutar código (lo matan, o se cae de golpe) con los ventiladores en manual,
///     el vigilante los vuelve a automático;
///   - si Coolant se cuelga (deja de "latir" 15 s), el vigilante vuelve a automático.
/// Para no cargar el firmware, mientras Coolant late solo consulta el modo de los ventiladores cada 10 s.
/// Solo usa la escritura de vuelta a automático (SetGamingFanBehavior modo 1), la reversión ya probada.
/// Se cierra solo tras 30 s seguidos en automático; Coolant lo vuelve a lanzar si hace falta.
/// Limitación: "Finalizar árbol de procesos" en el Administrador de tareas mata también al vigilante.
/// </summary>
public static class FanWatchdog
{
    public const string Argument = "--watchdog";
    private const int PollMs = 2000;
    private const int IdleExitMs = 30_000;

    /// <summary>Punto de entrada del proceso vigilante. Devuelve el código de salida.</summary>
    public static int Run(int parentPid)
    {
        Process? parent;
        try { parent = Process.GetProcessById(parentPid); }
        catch (ArgumentException) { parent = null; } // ya no existe

        var wmi = AcerWmi.TryOpen();
        if (wmi is null) { Log("vigilante: no se pudo abrir AcerGamingFunction"); return 2; }

        using var heartbeat = new EventWaitHandle(false, EventResetMode.AutoReset, HeartbeatName);
        using (wmi)
        using (parent)
        {
            Log($"vigilante: iniciado, vigilando a Coolant (PID {parentPid})");
            // Para no sumar consultas al firmware, el vigilante casi no llama a WMI mientras Coolant late:
            // solo mira el modo de los ventiladores cada CheckEveryMs (para saber si puede cerrarse) o si
            // Coolant muere o deja de latir.
            var lastBeat = DateTime.UtcNow;
            var lastCheck = DateTime.MinValue;
            var autoSince = (DateTime?)null;
            while (true)
            {
                var before = DateTime.UtcNow;
                bool parentGone = parent is null || parent.WaitForExit(PollMs);
                if (!parentGone && (DateTime.UtcNow - before).TotalMilliseconds > PollMs + 8000)
                {
                    // Hueco largo: el portátil estuvo suspendido. Esperamos a que Windows y Acer terminen de
                    // despertar antes de volver a llamar a WMI (igual que Coolant).
                    Log("vigilante: reanudación detectada; espera de 8 s");
                    if (parent!.WaitForExit(8000)) parentGone = true;
                    lastBeat = DateTime.UtcNow;
                }

                var now = DateTime.UtcNow;
                if (heartbeat.WaitOne(0)) lastBeat = now;
                bool stale = (now - lastBeat).TotalMilliseconds > StaleMs;
                if (!parentGone && !stale && (now - lastCheck).TotalMilliseconds < CheckEveryMs) continue;
                lastCheck = now;

                bool manual;
                try
                {
                    // Si el firmware contesta con error no se sabe el modo: cuenta como manual, para no cerrarse creyendo
                    // que ya está en automático.
                    var modes = wmi.GetFanModes();
                    manual = FanModeReply.IsManual(modes) || FanModeReply.IsUnknown(modes);
                }
                catch (Exception ex)
                {
                    // Si no podemos leer, lo seguro es pedir automático igualmente.
                    Log($"vigilante: error de lectura ({ex.Message}); se pide automático por si acaso");
                    TryRestore(wmi, "error de lectura");
                    if (parentGone) return 1;
                    continue;
                }

                if (parentGone)
                {
                    if (manual) TryRestore(wmi, "Coolant se cerró con los ventiladores en manual");
                    Log("vigilante: Coolant ya no está; fin");
                    return 0;
                }

                if (stale && manual)
                {
                    // Coolant sigue vivo pero no late (colgado): nadie aplica la curva ni mira la temperatura.
                    TryRestore(wmi, $"Coolant no responde desde hace {(now - lastBeat).TotalSeconds:F0} s");
                }

                autoSince = manual ? null : autoSince ?? now;
                if (autoSince is { } since && (now - since).TotalMilliseconds >= IdleExitMs)
                {
                    Log("vigilante: 30 s en automático; fin");
                    return 0;
                }
            }
        }
    }

    /// <summary>Coolant lo activa en cada lectura; el vigilante lo usa para saber si Coolant sigue respondiendo.</summary>
    public const string HeartbeatName = @"Local\Coolant.Heartbeat";
    private const int StaleMs = 15_000;
    private const int CheckEveryMs = 10_000;

    private static void TryRestore(AcerWmi wmi, string reason)
    {
        for (int i = 0; i < 3; i++)
        {
            try
            {
                if (wmi.SetFanMode(FanMode.Auto))
                {
                    var m = wmi.GetFanModes();
                    Log($"vigilante: ventiladores a automático ({reason}); estado leído: CPU {m.Cpu}, GPU {m.Gpu}");
                    return;
                }
            }
            catch (Exception ex) { Log($"vigilante: fallo al pedir automático: {ex.Message}"); }
            Thread.Sleep(500);
        }
        Log($"vigilante: NO se pudo volver a automático tras 3 intentos ({reason})");
    }

    // ------------------------------------------------------------- lado de Coolant

    private static Process? _child;

    /// <summary>Lanza el vigilante si no está ya corriendo. Lo llama FanGuard al pasar a manual.</summary>
    public static void EnsureRunning()
    {
        try
        {
            if (_child is { HasExited: false }) return;
            _child?.Dispose();
            string exe = Environment.ProcessPath ?? Application.ExecutablePath;
            // Coolant ya es administrador: el hijo hereda la elevación sin aviso de UAC.
            _child = Process.Start(new ProcessStartInfo(exe, $"{Argument} {Environment.ProcessId}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
        catch (Exception ex) { LogError("coolant: no se pudo lanzar el vigilante", ex); }
    }

    // ------------------------------------------------------------- registro

    public static string LogPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Coolant", "coolant.log");

    /// <summary>
    /// El registro anterior. Al pasar de <see cref="MaxLogBytes"/>, coolant.log se renombra a este (pisando el de antes):
    /// así, justo después de un problema, lo que pasó antes sigue ahí aunque el registro acabe de rotar.
    /// </summary>
    public static string OldLogPath { get; } = Path.ChangeExtension(LogPath, ".old.log");

    private const long MaxLogBytes = 256 * 1024;

    private static bool? _bomChecked;

    private static bool HasUtf8Bom(string path)
    {
        if (_bomChecked is bool known) return known; // se mira una vez por proceso
        try
        {
            using var f = File.OpenRead(path);
            Span<byte> b = stackalloc byte[3];
            _bomChecked = f.Read(b) == 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
        }
        catch (IOException) { _bomChecked = true; }
        return _bomChecked.Value;
    }

    private static readonly object LogGate = new(); // la lectura del firmware va en otro hilo y también apunta aquí

    public static void Log(string line)
    {
        lock (LogGate)
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            var info = new FileInfo(LogPath);
            if (info.Exists && !HasUtf8Bom(LogPath))
            {
                info.Delete(); // registro muy viejo, sin BOM: se vería con las tildes rotas
                _bomChecked = true; // el archivo nuevo se crea con BOM
            }
            else if (info.Exists && info.Length > MaxLogBytes)
            {
                // El vigilante (otro proceso) escribe en el mismo archivo; si lo rota él a la vez, aquí salta una
                // IOException y esta línea se pierde, nada más.
                File.Move(LogPath, OldLogPath, overwrite: true);
                _bomChecked = true;
            }
            // UTF-8 con BOM (solo se escribe al crear el archivo): Get-Content de Windows PowerShell 5.1
            // lee sin BOM como ANSI y muestra las tildes rotas.
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Environment.ProcessId}] {line}{Environment.NewLine}",
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Apunta un error con su traza completa. En Release, Debug.WriteLine no llega a ningún sitio, y sin la traza un
    /// informe de fallo no se puede diagnosticar.
    /// </summary>
    public static void LogError(string what, Exception ex) => Log($"{what}: {ex}");
}
