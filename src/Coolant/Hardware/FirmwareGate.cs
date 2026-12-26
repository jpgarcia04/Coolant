namespace Coolant.Hardware;

/// <summary>El firmware sigue ocupado con otra consulta y no se ha llegado a hacer esta.</summary>
public sealed class FirmwareBusyException(string message) : Exception(message);

/// <summary>
/// Una sola consulta al firmware a la vez en todo el proceso (Coolant lee en un hilo aparte y escribe desde la interfaz).
/// Cada consulta la ejecuta el EC, así que AcerWmi y BatteryWmi (otra clase WMI, el mismo EC por detrás) comparten este
/// cerrojo. La espera tiene límite: si una consulta no vuelve, las demás fallan con <see cref="FirmwareBusyException"/> en
/// vez de dejar congelada la ventana o el cierre de Coolant. No corta la consulta atascada (WMI no lo permite) ni manda
/// otra encima. Sin WMI dentro, para poder probarlo (tests/FanGuard.Tests).
/// </summary>
public static class FirmwareGate
{
    /// <summary>Lo que se espera a que termine la consulta en marcha. La más lenta vista en el ANV15-51 tardó 2,65 s.</summary>
    public const int WaitMs = 4000;
    /// <summary>Si la consulta en marcha lleva más que esto, se da por atascada y ya no se espera nada.</summary>
    public const int StuckMs = 10_000;

    private static readonly object Gate = new();
    private static long _heldSince; // marca de Stopwatch; 0 = libre

    public static Lease Enter() => Enter(WaitMs, StuckMs);

    internal static Lease Enter(int waitMs, int stuckMs)
    {
        long since = Volatile.Read(ref _heldSince);
        bool stuck = since != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(since).TotalMilliseconds > stuckMs;
        if (!Monitor.TryEnter(Gate, stuck ? 0 : waitMs))
            throw new FirmwareBusyException("El firmware no responde: hay otra consulta en marcha que no termina.");
        Volatile.Write(ref _heldSince, System.Diagnostics.Stopwatch.GetTimestamp());
        return new Lease();
    }

    public readonly struct Lease : IDisposable
    {
        public void Dispose()
        {
            Volatile.Write(ref _heldSince, 0);
            Monitor.Exit(Gate);
        }
    }
}
