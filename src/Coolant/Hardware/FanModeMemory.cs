namespace Coolant.Hardware;

/// <summary>
/// Cuándo es seguro volver a poner el modo de ventiladores recordado (al arrancar o al volver de la suspensión).
/// Sin interfaz ni hardware, para poder probarlo. Volver a ponerlo es la misma escritura que los botones (manual o
/// curva, con FanGuard y el vigilante), pero en un momento nuevo, así que solo se hace con todo en calma:
///   - nada de NitroSense abierto ni suspensión;
///   - el EC no parece colgado (con el EC colgado, las temperaturas no valen);
///   - las dos temperaturas se leen y están 10 °C por debajo de los límites de FanGuard (como al reanudar la curva);
///   - Coolant no controla ya los ventiladores.
/// </summary>
public static class FanModeMemory
{
    public const int Margin = 10;

    public enum Verdict { Restore, Wait, Skip }

    /// <summary>Restore: ya; Wait: probar más tarde (calor, falta una lectura); Skip: no hay nada que poner.</summary>
    /// <param name="cpuLimit">Límite de FanGuard para la CPU (FanGuard.MaxCpuTempManual).</param>
    /// <param name="gpuLimit">Límite de FanGuard para la GPU (FanGuard.MaxGpuTempManual).</param>
    public static Verdict Check(string savedMode, bool alreadyControlling, bool busy, bool ecSuspected, int? cpuTemp, int? gpuTemp,
                                int cpuLimit, int gpuLimit)
    {
        if (savedMode is not ("Manual" or "Curve") || alreadyControlling) return Verdict.Skip;
        if (busy || ecSuspected) return Verdict.Wait;
        if (cpuTemp is not int c || gpuTemp is not int g) return Verdict.Wait;
        // GPU a 0 °C = NVIDIA apagada (Optimus): no es una temperatura, pero tampoco es calor.
        bool cool = c < cpuLimit - Margin && g < gpuLimit - Margin;
        return cool ? Verdict.Restore : Verdict.Wait;
    }
}
