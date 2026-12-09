using System.Diagnostics;
using Microsoft.Win32;

namespace Coolant.Hardware;

/// <summary>
/// Garantiza que los ventiladores vuelven a automático:
///   - al salir de la app (normal, por excepción no controlada o al cerrar sesión / apagar);
///   - si en modo manual la CPU o la GPU superan un límite de temperatura;
///   - si en modo manual el firmware deja de dar una temperatura (sin ella no se puede vigilar).
/// Si se mata el proceso (Administrador de tareas) no corre código de Coolant: eso lo cubre FanWatchdog,
/// un proceso aparte que se lanza al pasar a manual.
/// </summary>
public sealed class FanGuard : IDisposable
{
    public const int MaxCpuTempManual = ManualTempCheck.MaxCpuTemp;
    public const int MaxGpuTempManual = ManualTempCheck.MaxGpuTemp;

    private readonly AcerWmi _wmi;
    private readonly ManualTempCheck _tempCheck = new();
    private int _restored;
    private int _autoReads;

    public bool ManualActive { get; private set; }

    public FanGuard(AcerWmi wmi)
    {
        _wmi = wmi;
        AppDomain.CurrentDomain.ProcessExit += OnExit;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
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

    /// <summary>
    /// Los ventiladores ya estaban en manual al arrancar y no se pudieron devolver a automático: se vigilan como si los
    /// hubiera puesto esta sesión (límites de temperatura, vuelta a automático al salir y vigilante).
    /// </summary>
    public void AdoptManual()
    {
        ManualActive = true;
        Interlocked.Exchange(ref _restored, 0);
        FanWatchdog.EnsureRunning();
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
        catch (Exception ex) { FanWatchdog.LogError("ventiladores: no se pudo volver a automático", ex); ok = false; }
        if (ok) ManualActive = false;
        return ok;
    }

    /// <summary>
    /// Llamar en cada lectura. Si en manual hay que volver a automático (temperatura alta, o el firmware no da una
    /// temperatura; ver <see cref="ManualTempCheck"/>), lo hace y devuelve el motivo.
    /// </summary>
    public ManualTempCheck.Result CheckTemperatures(SensorSnapshot s, bool ecSuspected = false)
    {
        if (!ManualActive)
        {
            _tempCheck.Reset();
            return ManualTempCheck.Result.Ok;
        }
        var result = _tempCheck.Check(s.CpuTemp, s.GpuTemp, ecSuspected);
        if (result != ManualTempCheck.Result.Ok) RestoreAuto();
        return result;
    }

    private void OnExit(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _restored, 1) == 1) return;
        if (ManualActive) RestoreAuto();
    }

    private void OnThreadException(object? sender, ThreadExceptionEventArgs e)
    {
        OnExit(sender, e); // primero los ventiladores; después, contarlo
        LogCrash("error inesperado en la interfaz, Coolant se cierra", e.Exception);
        MessageBox.Show($"Error inesperado. Los ventiladores han vuelto a automático.\n\n{e.Exception.Message}\n\n" +
                        $"Los detalles están en {FanWatchdog.LogPath}",
            "Coolant", MessageBoxButtons.OK, MessageBoxIcon.Error);
        Application.Exit();
    }

    private void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        OnExit(sender, e);
        LogCrash("error no controlado, Coolant se cierra", e.ExceptionObject as Exception);
    }

    /// <summary>Apunta el fallo con su traza. Nunca lanza: aquí ya se está saliendo por un error.</summary>
    private static void LogCrash(string what, Exception? ex)
    {
        try
        {
            if (ex is null) FanWatchdog.Log($"coolant: {what}");
            else FanWatchdog.LogError($"coolant: {what}", ex);
        }
        catch { }
    }

    public void Dispose()
    {
        OnExit(this, EventArgs.Empty);
        AppDomain.CurrentDomain.ProcessExit -= OnExit;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        Application.ThreadException -= OnThreadException;
        SystemEvents.SessionEnding -= OnExit;
    }
}
