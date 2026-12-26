namespace Coolant.Hardware;

/// <summary>
/// Aplica una curva propia: en cada lectura calcula el % de cada ventilador según su temperatura y lo
/// fija en modo manual a través de FanGuard (así siguen valiendo sus límites, la vuelta a auto al salir
/// y el vigilante).
///   - Sube como mucho 10 puntos por lectura (de golpe a partir de 80 °C CPU / 75 °C GPU, por seguridad)
///     y baja como mucho 3, para que los picos cortos de la CPU no hagan bombear al ventilador.
///     (Recomendación de docs/curvas.md, sección 6.)
///   - Solo escribe si el cambio es de 2 puntos o más (menos escrituras WMI).
///   - En el límite de temperatura FanGuard pone el 100 % y guarda lo que pide la curva hasta que baja (la curva sigue
///     calculando). Si FanGuard o el vigilante vuelven a automático, la curva queda en pausa y se reanuda sola cuando
///     la CPU y la GPU bajan 10 °C por debajo de sus límites.
///   - Si falta una temperatura, vuelve a automático (pausa).
///   - Con <see cref="HoldSpeed"/> (EC sospechoso de estar colgado, ver EcHangDetector) nunca baja la velocidad ni
///     se reanuda desde la pausa: las temperaturas que da el firmware no son fiables.
/// </summary>
public sealed class FanCurveController
{
    private const int MaxStepDown = 3;
    private const int MaxStepUp = 10;
    private const int CpuHotTemp = 80;
    private const int GpuHotTemp = 75;
    private const int MinChange = 2;
    private const int ResumeMargin = 10;

    private readonly FanGuard _fans;

    public CurveSet? Active { get; private set; }
    public bool Paused { get; private set; }
    public int CpuPercent { get; private set; }
    public int GpuPercent { get; private set; }
    /// <summary>No bajar nunca la velocidad (ni reanudar): las temperaturas del firmware no son fiables.</summary>
    public bool HoldSpeed { get; set; }

    public FanCurveController(FanGuard fans) => _fans = fans;

    public enum Change { None, Paused, Resumed, Failed }

    public bool Start(CurveSet set, SensorSnapshot s)
    {
        if (s.CpuTemp is not int cpuT || s.GpuTemp is not int gpuT) return false;
        int cpu = set.Cpu.Evaluate(cpuT), gpu = set.Gpu.Evaluate(gpuT);
        if (!(_fans.ManualActive ? _fans.SetSpeeds(cpu, gpu) : _fans.SetManual(cpu, gpu))) return false;
        Active = set;
        Paused = false;
        (CpuPercent, GpuPercent) = (cpu, gpu);
        return true;
    }

    /// <summary>Pausa en silencio (por ejemplo, antes de dormir); se reanuda sola cuando haga fresco.</summary>
    public void Pause()
    {
        if (Active is not null) Paused = true;
    }

    /// <summary>Cambia la curva activa sin escribir nada: la siguiente lectura ya usa la nueva (con los pasos de siempre).</summary>
    public void Replace(CurveSet set)
    {
        if (Active is not null) Active = set;
    }

    public void Stop()
    {
        Active = null;
        Paused = false;
    }

    /// <summary>Llamar en cada lectura, después de FanGuard.SyncWithFirmware y CheckTemperatures.</summary>
    public Change Tick(SensorSnapshot s)
    {
        if (Active is not { } set) return Change.None;

        if (s.CpuTemp is not int cpuT || s.GpuTemp is not int gpuT)
        {
            // Con el EC sospechoso, automático podría ser "parados" (2026-12-08): se queda la velocidad actual.
            if (HoldSpeed && _fans.ManualActive) return Change.None;
            if (_fans.ManualActive) _fans.RestoreAuto();
            if (Paused) return Change.None;
            Paused = true;
            return Change.Paused;
        }

        if (!_fans.ManualActive)
        {
            if (!Paused)
            {
                Paused = true;
                return Change.Paused;
            }
            if (HoldSpeed) return Change.None; // "hace fresco" saldría de un sensor que no es fiable
            bool cool = cpuT < FanGuard.MaxCpuTempManual - ResumeMargin && gpuT < FanGuard.MaxGpuTempManual - ResumeMargin;
            if (!cool) return Change.None;
            if (!Start(set, s)) return Change.None; // se reintenta en la siguiente lectura
            return Change.Resumed;
        }
        Paused = false; // si no se pudo volver a automático, siguen en manual y la curva vuelve a mandar

        int cpu = Next(CpuPercent, set.Cpu.Evaluate(cpuT), cpuT >= CpuHotTemp);
        int gpu = Next(GpuPercent, set.Gpu.Evaluate(gpuT), gpuT >= GpuHotTemp);
        if (Math.Abs(cpu - CpuPercent) < MinChange && Math.Abs(gpu - GpuPercent) < MinChange) return Change.None;

        if (!_fans.SetSpeeds(cpu, gpu))
        {
            _fans.RestoreAuto();
            Stop();
            return Change.Failed;
        }
        (CpuPercent, GpuPercent) = (cpu, gpu);
        return Change.None;
    }

    private int Next(int current, int target, bool hot) =>
        target >= current
            ? (hot ? target : Math.Min(target, current + MaxStepUp))
            : HoldSpeed ? current : Math.Max(target, current - MaxStepDown);
}
