using System.Diagnostics;
using Microsoft.Win32;

namespace Coolant.Hardware;

/// <summary>
/// Garantiza que los ventiladores vuelven a automático:
///   - al salir de la app (normal, por excepción no controlada o al cerrar sesión / apagar);
///   - si en modo manual la CPU o la GPU superan un límite de temperatura.
/// Si se mata el proceso (Administrador de tareas) no corre código de Coolant: eso lo cubre FanWatchdog,
/// un proceso aparte que se lanza al pasar a manual.
/// </summary>
public sealed class FanGuard : IDisposable
{
    public const int MaxCpuTempManual = 90;
    public const int MaxGpuTempManual = 85;

    private readonly AcerWmi _wmi;
    private int _restored;
    private int _autoReads;

    public bool ManualActive { get; private set; }

    public FanGuard(AcerWmi wmi)
    {
        _wmi = wmi;
        AppDomain.CurrentDomain.ProcessExit += OnExit;
        AppDomain.CurrentDomain.UnhandledException += OnExit;
        Application.ThreadException += OnThreadException;
        SystemEvents.SessionEnding += OnExit;
    }

    public bool SetManual(int percent) => SetManual(percent, percent);

    public bool SetManual(int cpuPercent, int gpuPercent)
    {
        bool ok = _wmi.SetFanMode(FanMode.Manual) && _wmi.SetFanSpeeds(cpuPercent, gpuPercent);
        if (!ok) { RestoreAuto(); return false; }
        ManualActive = true;
        Interlocked.Exchange(ref _restored, 0);
        FanWatchdog.EnsureRunning(); // por si Coolant muere sin poder volver a auto
        return true;
    }

    public bool SetSpeed(int percent) => SetSpeeds(percent, percent);

    public bool SetSpeeds(int cpuPercent, int gpuPercent)
    {
        if (!ManualActive) return false;
        FanWatchdog.EnsureRunning(); // si se cerró por inactividad o lo mataron, se relanza
        return _wmi.SetFanSpeeds(cpuPercent, gpuPercent);
    }

    /// <summary>
    /// Llamar en cada lectura: si el firmware ya está en automático (lo hizo el vigilante, NitroSense u
    /// otro programa), Coolant deja de considerarse en manual. Devuelve true si cambió.
    /// </summary>
    public bool SyncWithFirmware(SensorSnapshot s)
    {
        if (!ManualActive || s.FanModes.Cpu == FanMode.Manual || s.FanModes.Gpu == FanMode.Manual)
        {
            _autoReads = 0;
            return false;
        }
        // Dos lecturas seguidas, para no soltar el manual por una lectura rara justo tras cambiarlo.
        if (++_autoReads < 2) return false;
        _autoReads = 0;
        ManualActive = false;
        return true;
    }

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
