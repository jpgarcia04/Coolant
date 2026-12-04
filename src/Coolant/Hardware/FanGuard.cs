using System.Diagnostics;
using Microsoft.Win32;

namespace Coolant.Hardware;

/// <summary>
/// Garantiza que los ventiladores vuelven a automático:
///   - al salir de la app (normal, por excepción no controlada o al cerrar sesión / apagar);
///   - si en modo manual la CPU o la GPU superan un límite de temperatura.
/// Limitación conocida: si se mata el proceso (Administrador de tareas), no hay código que corra.
/// Para eso hará falta un vigilante aparte (pendiente, ver docs/estado.md).
/// </summary>
public sealed class FanGuard : IDisposable
{
    public const int MaxCpuTempManual = 90;
    public const int MaxGpuTempManual = 85;

    private readonly AcerWmi _wmi;
    private int _restored;

    public bool ManualActive { get; private set; }

    public FanGuard(AcerWmi wmi)
    {
        _wmi = wmi;
        AppDomain.CurrentDomain.ProcessExit += OnExit;
        AppDomain.CurrentDomain.UnhandledException += OnExit;
        Application.ThreadException += OnThreadException;
        SystemEvents.SessionEnding += OnExit;
    }

    public bool SetManual(int percent)
    {
        bool ok = _wmi.SetFanMode(FanMode.Manual) && _wmi.SetFanSpeed(percent);
        if (!ok) { RestoreAuto(); return false; }
        ManualActive = true;
        Interlocked.Exchange(ref _restored, 0);
        return true;
    }

    public bool SetSpeed(int percent) => ManualActive && _wmi.SetFanSpeed(percent);

    public bool RestoreAuto()
    {
        bool ok;
        try { ok = _wmi.SetFanMode(FanMode.Auto); }
        catch (Exception ex) { Debug.WriteLine(ex); ok = false; }
        if (ok) ManualActive = false;
        return ok;
    }

    /// <summary>Llamar en cada lectura. Devuelve true si tuvo que volver a auto por temperatura.</summary>
    public bool CheckTemperatures(SensorSnapshot s)
    {
        if (!ManualActive) return false;
        if ((s.CpuTemp ?? 0) < MaxCpuTempManual && (s.GpuTemp ?? 0) < MaxGpuTempManual) return false;
        RestoreAuto();
        return true;
    }

    private void OnExit(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _restored, 1) == 1) return;
        if (ManualActive) RestoreAuto();
    }

    private void OnThreadException(object? sender, ThreadExceptionEventArgs e)
    {
        OnExit(sender, e);
        MessageBox.Show($"Error inesperado. Los ventiladores han vuelto a automático.\n\n{e.Exception.Message}",
            "Coolant", MessageBoxButtons.OK, MessageBoxIcon.Error);
        Application.Exit();
    }

    public void Dispose()
    {
        OnExit(this, EventArgs.Empty);
        AppDomain.CurrentDomain.ProcessExit -= OnExit;
        AppDomain.CurrentDomain.UnhandledException -= OnExit;
        Application.ThreadException -= OnThreadException;
        SystemEvents.SessionEnding -= OnExit;
    }
}
