namespace Coolant.UI;

/// <summary>
/// Franja de temperatura para el color de la gota de la bandeja. Solo se enseña con la ventana cerrada (con ella abierta
/// la gota vuelve a la normal). Usa las temperaturas que Coolant ya lee: ninguna consulta nueva al firmware.
/// Lógica pura, sin WinForms, para poder probarla (tests/FanEditor.Tests).
/// </summary>
public sealed class TrayHeat
{
    public enum Level { Normal, Warm, Hot, Critical, Alert }

    // Umbrales de subida (Templada, Caliente, Muy caliente). FanGuard pone los ventiladores al 100 % a 90 °C (CPU) y 85 °C (GPU),
    // así que la última franja avisa justo antes.
    private static readonly int[] CpuUp = [70, 80, 87];
    private static readonly int[] GpuUp = [65, 75, 82];

    /// <summary>Para bajar de franja hay que quedar 3 °C por debajo del umbral: sin parpadeo en el borde.</summary>
    public const int Margin = 3;

    /// <summary>
    /// Media de las 2 últimas lecturas (20 s con la ventana cerrada, 4 s con curva o manual): una ráfaga suelta de 90 °C
    /// de la CPU no pone la gota roja.
    /// </summary>
    private const int Samples = 2;

    private readonly Queue<int> _cpu = new(), _gpu = new();

    public Level Current { get; private set; }

    /// <summary>Añade una lectura. <paramref name="alert"/>: EC colgado o error de lectura. Devuelve si cambió la franja.</summary>
    public bool Update(int? cpuTemp, int? gpuTemp, bool alert)
    {
        Push(_cpu, cpuTemp);
        Push(_gpu, gpuTemp);
        var before = Current;
        if (alert) Current = Level.Alert;
        else
        {
            var basis = before == Level.Alert ? Level.Normal : before;
            Current = (Level)Math.Max((int)Band(_cpu, CpuUp, basis), (int)Band(_gpu, GpuUp, basis));
        }
        return Current != before;
    }

    /// <summary>Sin datos (NitroSense abierto, suspensión): vuelve a la gota normal.</summary>
    public void Reset()
    {
        _cpu.Clear();
        _gpu.Clear();
        Current = Level.Normal;
    }

    private static void Push(Queue<int> q, int? value)
    {
        if (value is not { } v) { q.Clear(); return; } // sin temperatura no se recuerda la vieja
        q.Enqueue(v);
        while (q.Count > Samples) q.Dequeue();
    }

    private static Level Band(Queue<int> q, int[] up, Level current)
    {
        if (q.Count == 0) return Level.Normal;
        double avg = q.Average();
        int raw = up.Count(t => avg >= t);
        if (raw >= (int)current) return (Level)raw;
        int withMargin = up.Count(t => avg >= t - Margin); // bajando: solo si queda claramente por debajo
        return (Level)Math.Min((int)current, withMargin);
    }
}
