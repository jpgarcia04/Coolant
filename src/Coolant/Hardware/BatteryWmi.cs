using System.Management;

namespace Coolant.Hardware;

/// <summary>
/// Límite de carga ("modo salud", 80 %) por la clase WMI BatteryControl
/// (GUID 79772EC5-04B1-4BFD-843C-61E7F77B6CC9), la que usa Acer Care Center.
/// Escritura probada en el ANV15-51 el 2026-12-04 (scripts/escritura/07-probar-bateria.ps1).
/// Solo toca el modo salud (máscara 0x01), nunca la calibración.
/// </summary>
public sealed class BatteryWmi : IDisposable
{
    private readonly ManagementObject _instance;

    private BatteryWmi(ManagementObject instance) => _instance = instance;

    public static BatteryWmi? TryOpen()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM BatteryControl");
            foreach (ManagementObject mo in searcher.Get())
                return new BatteryWmi(mo);
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            FanWatchdog.LogError("wmi: no se pudo abrir BatteryControl", ex);
        }
        return null;
    }

    // Las dos van por el mismo cerrojo que AcerGamingFunction (AcerWmi.FirmwareGate): desde la 1.1 los sensores se
    // leen en otro hilo, y sin él cambiar el límite podía coincidir con una lectura (dos consultas al EC a la vez).

    /// <summary>true = límite del 80 % activo; null si el firmware no lo soporta o falla.</summary>
    public bool? GetLimit80()
    {
        lock (AcerWmi.FirmwareGate)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                using var inParams = _instance.GetMethodParameters("GetBatteryHealthControlStatus");
                inParams["uBatteryNo"] = (byte)1;
                inParams["uFunctionQuery"] = (byte)1;
                inParams["uReserved"] = new byte[] { 0, 0 };
                using var outParams = _instance.InvokeMethod("GetBatteryHealthControlStatus", inParams, null);

                byte list = Convert.ToByte(outParams["uFunctionList"]);
                if ((list & 0x01) == 0) return null;
                var status = (byte[])outParams["uFunctionStatus"];
                return status.Length > 0 && status[0] != 0;
            }
            finally { CallStats.Record("GetBatteryHealthControlStatus", t0); }
        }
    }

    /// <summary>Activa o desactiva el límite. El éxito se comprueba releyendo el estado.</summary>
    public bool SetLimit80(bool on)
    {
        lock (AcerWmi.FirmwareGate)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                using var inParams = _instance.GetMethodParameters("SetBatteryHealthControl");
                inParams["uBatteryNo"] = (byte)1;
                inParams["uFunctionMask"] = (byte)0x01; // solo modo salud
                inParams["uFunctionStatus"] = (byte)(on ? 1 : 0);
                inParams["uReservedIn"] = new byte[] { 0, 0, 0, 0, 0 };
                using var _ = _instance.InvokeMethod("SetBatteryHealthControl", inParams, null);
            }
            finally { CallStats.Record("SetBatteryHealthControl", t0); }
        }
        return GetLimit80() == on;
    }

    public void Dispose() => _instance.Dispose();
}
