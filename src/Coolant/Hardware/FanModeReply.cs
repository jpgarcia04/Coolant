namespace Coolant.Hardware;

/// <summary>Interpreta la respuesta de GetGamingFanBehavior. Sin WMI, para poder probarlo (tests/FanGuard.Tests).</summary>
public static class FanModeReply
{
    /// <summary>
    /// El byte bajo es el estado (0 = bien), como en las demás lecturas. Con error, los bits de modo no valen nada: antes se
    /// leían igual, salía un 0 y se tomaba por "ya no está en manual", con lo que se dejaba de vigilar.
    /// </summary>
    public static (FanMode Cpu, FanMode Gpu) Decode(ulong output) => (output & 0xFF) != 0
        ? (FanMode.Unknown, FanMode.Unknown)
        : ((FanMode)((output >> 8) & 0x3), (FanMode)((output >> 14) & 0x3));

    public static bool IsManual((FanMode Cpu, FanMode Gpu) modes) => modes.Cpu == FanMode.Manual || modes.Gpu == FanMode.Manual;

    /// <summary>El firmware no dice en qué modo está ninguno de los dos: no se puede dar por hecho que sea automático.</summary>
    public static bool IsUnknown((FanMode Cpu, FanMode Gpu) modes) => modes is { Cpu: FanMode.Unknown, Gpu: FanMode.Unknown };
}
