namespace Coolant.Hardware;

/// <summary>
/// Detecta cuando el controlador embebido (EC) parece colgado, sin consultas nuevas: solo cruza lo que Coolant
/// ya lee del firmware con el uso de CPU que da Windows.
///
/// Pasó el 2026-12-08: el firmware marcaba la CPU a 25 °C con un 69 % de uso y los ventiladores a 0 rpm, también
/// en NitroSense, hasta un apagado completo. FanGuard (límites 90/85 °C) no se entera, porque lee ese mismo sensor.
///
/// Señales (cada una debe durar <see cref="Sustain"/> seguidos para disparar):
///   - Temperatura imposible: CPU por debajo de <see cref="ColdCpuTemp"/> °C con el uso medio por encima de
///     <see cref="BusyCpuUse"/> %. Con carga, una CPU de portátil sana no baja de 50-60 °C en segundos.
///     O por debajo de <see cref="ImpossibleCpuTemp"/> °C con cualquier uso: encendida, esta CPU no baja de ~40 °C ni
///     en reposo. Segundo cuelgue (2026-12-08 21:30): CPU 25 °C con 4 % de uso y la GPU a 59 °C; la primera regla no
///     saltó porque pedía uso alto.
///   - Ventiladores parados: los dos a 0 rpm con la CPU al <see cref="FansBusyCpuUse"/> % o más, la CPU a
///     <see cref="FansHotCpuTemp"/> °C o más o la GPU a <see cref="FansHotGpuTemp"/> °C o más, o con Coolant
///     mandando una velocidad (manual o curva, mínimo 30 %). Las RPM solo se leen con la ventana abierta, así que
///     esta señal solo existe entonces.
/// Se da por resuelto cuando la señal que lo disparó se normaliza dos lecturas seguidas: la CPU vuelve a
/// <see cref="ClearCpuTemp"/> °C o más (no basta con que baje el uso: el sensor seguiría mal) y, si fueron los
/// ventiladores, vuelven a girar.
/// </summary>
public sealed class EcHangDetector
{
    public const int ColdCpuTemp = 35;
    public const int ImpossibleCpuTemp = 30;
    public const int ClearCpuTemp = 40;
    public const double BusyCpuUse = 40;
    public const double FansBusyCpuUse = 50;
    public const int FansHotCpuTemp = 75;
    public const int FansHotGpuTemp = 70;
    public static readonly TimeSpan Sustain = TimeSpan.FromSeconds(30);
    private const int ClearReads = 2;

    [Flags]
    public enum Signal { None = 0, ColdCpu = 1, FansStopped = 2 }

    public enum Change { None, Suspected, Cleared }

    private DateTime? _coldSince, _fansSince;
    private int _okReads;

    /// <summary>Señales que dispararon la sospecha actual (None si no hay sospecha).</summary>
    public Signal Active { get; private set; }
    public bool Suspected => Active != Signal.None;
    /// <summary>Descripción corta de la última sospecha (para el aviso y el registro).</summary>
    public string Reason { get; private set; } = "";

    /// <param name="cpuUse">Uso medio de la CPU desde la lectura anterior (Windows), o null si no se sabe.</param>
    /// <param name="fansCommanded">Coolant ha puesto los ventiladores en manual (fijo o curva).</param>
    public Change Update(SensorSnapshot s, double? cpuUse, bool fansCommanded, DateTime now)
    {
        bool cold = s.CpuTemp is int ct && (ct < ImpossibleCpuTemp || ct < ColdCpuTemp && cpuUse >= BusyCpuUse);
        bool rpmKnown = s.CpuFanRpm is not null && s.GpuFanRpm is not null;
        bool stopped = rpmKnown && s.CpuFanRpm == 0 && s.GpuFanRpm == 0 &&
                       (fansCommanded || cpuUse >= FansBusyCpuUse || s.CpuTemp >= FansHotCpuTemp || s.GpuTemp >= FansHotGpuTemp);

        _coldSince = cold ? _coldSince ?? now : null;
        _fansSince = stopped ? _fansSince ?? now : null;

        if (!Suspected)
        {
            var fired = Signal.None;
            if (_coldSince is { } c && now - c >= Sustain) fired |= Signal.ColdCpu;
            if (_fansSince is { } f && now - f >= Sustain) fired |= Signal.FansStopped;
            if (fired == Signal.None) return Change.None;
            Active = fired;
            _okReads = 0;
            string use = cpuUse is double u ? $"{u:F0} %" : "?";
            Reason = (fired.HasFlag(Signal.ColdCpu) ? $"CPU a {s.CpuTemp} °C con {use} de uso" : "") +
                     (fired == (Signal.ColdCpu | Signal.FansStopped) ? " y " : "") +
                     (fired.HasFlag(Signal.FansStopped) ? $"ventiladores a 0 rpm (CPU {Fmt(s.CpuTemp)} °C, {use} de uso)" : "");
            return Change.Suspected;
        }

        // Ya sospechoso: puede sumarse la otra señal, y solo se resuelve cuando se normalizan las que hay.
        if (stopped && _fansSince is { } f2 && now - f2 >= Sustain) Active |= Signal.FansStopped;
        bool tempOk = s.CpuTemp is int t && t >= ClearCpuTemp;
        bool fansOk = rpmKnown && (s.CpuFanRpm > 0 || s.GpuFanRpm > 0);
        bool ok = (!Active.HasFlag(Signal.ColdCpu) || tempOk) && (!Active.HasFlag(Signal.FansStopped) || fansOk);
        if (!ok) { _okReads = 0; return Change.None; }
        if (++_okReads < ClearReads) return Change.None;
        Active = Signal.None;
        _okReads = 0;
        return Change.Cleared;
    }

    /// <summary>Tras suspender o una pausa larga, se empieza de cero (los intervalos ya no son seguidos).</summary>
    public void ResetTimers()
    {
        _coldSince = null;
        _fansSince = null;
    }

    private static string Fmt(int? v) => v?.ToString() ?? "–";
}
