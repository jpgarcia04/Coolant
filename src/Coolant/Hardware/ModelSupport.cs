using Microsoft.Win32;

namespace Coolant.Hardware;

/// <summary>
/// Modelos en los que se ha probado el control manual de ventiladores (modo Manual y curvas, con los ids 0x01 CPU y
/// 0x04 GPU y la máscara 0x9). Otros Acer con la misma interfaz WMI pueden funcionar, pero los ids o el número de
/// ventiladores pueden cambiar: ahí Manual y las curvas quedan bloqueados hasta que el usuario los activa sabiendo lo que
/// hace (TrayContext.ConfirmFanControlOnUntestedModel). Sensores, perfiles y batería no dependen de esto: se adaptan a lo
/// que anuncia el firmware.
/// Para añadir un modelo hay que probarlo entero con los scripts de scripts/escritura (ver CONTRIBUTING.md).
/// </summary>
public static class ModelSupport
{
    private static readonly string[] TestedFanControl = ["ANV15-51"];

    /// <summary>
    /// Nombre del modelo según la BIOS ("Nitro ANV15-51"), el mismo que da Win32_ComputerSystem.Model. Se lee del
    /// registro: no es una consulta al firmware ni a WMI. null si no se puede leer.
    /// </summary>
    public static string? ModelName { get; } = ReadModel();

    public static bool FanControlTested =>
        ModelName is { } model && TestedFanControl.Any(t => model.Contains(t, StringComparison.OrdinalIgnoreCase));

    private static string? ReadModel()
    {
        try
        {
            var value = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", null) as string;
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
