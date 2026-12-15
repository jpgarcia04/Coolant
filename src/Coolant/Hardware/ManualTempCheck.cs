namespace Coolant.Hardware;

/// <summary>
/// Qué hacer en modo manual (fijo o curva) según las temperaturas. Sin hardware ni WinForms, para poder probarlo
/// (tests/FanCurve.Tests). Lo usa FanGuard.CheckTemperatures en cada lectura.
///
/// En el límite (CPU 90 °C o GPU 85 °C) los ventiladores pasan al 100 % en manual y se quedan así hasta que la CPU baja
/// de 80 °C y la GPU de 75 °C. Antes se volvía a automático, pero en Equilibrado el firmware de Acer pone ~54-56 % con
/// la CPU a 90-99 °C (registro 12, 2026-12-08; ver docs/curvas.md): la protección bajaba los ventiladores justo en el
/// pico. Automático queda para cuando no hay temperatura o la escritura del 100 % falla.
/// </summary>
public sealed class ManualTempCheck
{
    public const int MaxCpuTemp = 90;
    public const int MaxGpuTemp = 85;
    /// <summary>Margen para salir del 100 %: CPU por debajo de 80 °C y GPU por debajo de 75 °C.</summary>
    public const int ReleaseMargin = 10;
    public const int ReleaseCpuTemp = MaxCpuTemp - ReleaseMargin;
    public const int ReleaseGpuTemp = MaxGpuTemp - ReleaseMargin;
    /// <summary>Lecturas seguidas sin una temperatura (el firmware la devuelve con error) antes de volver a automático.</summary>
    public const int UnknownReadsToAuto = 2;

    /// <summary>
    /// Ok: nada que hacer. TooHot: se acaba de llegar al límite (poner el 100 %). Hold: sigue en el límite (dejar el
    /// 100 %). Cooled: ya bajó (volver a la velocidad de antes). Unknown: falta una temperatura (volver a automático).
    /// </summary>
    public enum Result { Ok, TooHot, Hold, Cooled, Unknown }

    private int _unknownReads;

    /// <summary>En el límite: los ventiladores deberían estar al 100 %.</summary>
    public bool AtLimit { get; private set; }

    /// <summary>Al salir de manual, o si no se pudo poner el 100 % (así la siguiente lectura lo vuelve a intentar).</summary>
    public void Reset()
    {
        _unknownReads = 0;
        AtLimit = false;
    }

    /// <summary>
    /// Con <paramref name="ecSuspected"/> (EcHangDetector) una temperatura desconocida no cuenta (con el EC colgado,
    /// automático puede ser "parados", visto el 2026-12-08) y tampoco se sale del 100 %: el fresco vendría de un sensor
    /// que no es fiable. Una temperatura alta manda siempre, aunque falte la otra (con null, la comparación es false).
    /// </summary>
    public Result Check(int? cpuTemp, int? gpuTemp, bool ecSuspected)
    {
        if (cpuTemp >= MaxCpuTemp || gpuTemp >= MaxGpuTemp)
        {
            _unknownReads = 0;
            if (AtLimit) return Result.Hold;
            AtLimit = true;
            return Result.TooHot;
        }
        bool known = cpuTemp is not null && gpuTemp is not null;
        if (!known && !ecSuspected)
        {
            if (++_unknownReads < UnknownReadsToAuto) return AtLimit ? Result.Hold : Result.Ok; // puede ser un fallo puntual
            Reset();
            return Result.Unknown;
        }
        _unknownReads = 0;
        if (!AtLimit) return Result.Ok;
        if (!ecSuspected && known && cpuTemp < ReleaseCpuTemp && gpuTemp < ReleaseGpuTemp)
        {
            AtLimit = false;
            return Result.Cooled;
        }
        return Result.Hold;
    }
}
