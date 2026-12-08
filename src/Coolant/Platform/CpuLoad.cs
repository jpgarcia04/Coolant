using System.Runtime.InteropServices;

namespace Coolant.Platform;

/// <summary>
/// Uso total de la CPU entre dos llamadas, con GetSystemTimes (una llamada al sistema, sin WMI ni contadores).
/// Es la media de todo el intervalo, no un instante: con lecturas cada 10 s, un pico corto no lo dispara.
/// </summary>
internal sealed class CpuLoad
{
    private long _idle, _kernel, _user;

    /// <summary>% de uso desde la llamada anterior; null la primera vez o si falla.</summary>
    public double? Sample()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user)) return null;
        long di = idle - _idle, dt = kernel - _kernel + user - _user; // kernel incluye idle
        double? use = _kernel != 0 && dt > 0 ? Math.Clamp(100.0 * (dt - di) / dt, 0, 100) : null;
        (_idle, _kernel, _user) = (idle, kernel, user);
        return use;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}
