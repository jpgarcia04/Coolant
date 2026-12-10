namespace Coolant.Hardware;

/// <summary>
/// Cuándo hay que volver a automático en modo manual según las temperaturas. Sin hardware ni WinForms, para poder
/// probarlo (tests/FanCurve.Tests). Lo usa FanGuard.CheckTemperatures en cada lectura.
/// </summary>
public sealed class ManualTempCheck
{
    public const int MaxCpuTemp = 90;
    public const int MaxGpuTemp = 85;
    /// <summary>Lecturas seguidas sin una temperatura (el firmware la devuelve con error) antes de volver a automático.</summary>
    public const int UnknownReadsToAuto = 2;

    public enum Result { Ok, TooHot, Unknown }

    private int _unknownReads;

    public void Reset() => _unknownReads = 0;

    /// <summary>
    /// TooHot si una temperatura conocida llega a su límite (aunque falte la otra). Unknown si falta alguna en
    /// <see cref="UnknownReadsToAuto"/> lecturas seguidas: antes una temperatura desconocida contaba como 0 °C y el límite
    /// no saltaba nunca. Con <paramref name="ecSuspected"/> (EcHangDetector) una temperatura desconocida no cuenta: con el
    /// EC colgado, automático puede ser "parados" (visto el 2026-12-08), igual que la curva con HoldSpeed.
    /// </summary>
    public Result Check(int? cpuTemp, int? gpuTemp, bool ecSuspected)
    {
        if (cpuTemp >= MaxCpuTemp || gpuTemp >= MaxGpuTemp) // con null, la comparación es false
        {
            _unknownReads = 0;
            return Result.TooHot;
        }
        if ((cpuTemp is not null && gpuTemp is not null) || ecSuspected)
        {
            _unknownReads = 0;
            return Result.Ok;
        }
        if (++_unknownReads < UnknownReadsToAuto) return Result.Ok; // una sola puede ser un fallo puntual
        _unknownReads = 0;
        return Result.Unknown;
    }
}
