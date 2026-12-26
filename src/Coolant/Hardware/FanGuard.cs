using System.Diagnostics;
using Microsoft.Win32;

namespace Coolant.Hardware;

/// <summary>
/// Garantiza que los ventiladores vuelven a automático:
///   - al salir de la app (normal, por excepción no controlada o al cerrar sesión / apagar);
///   - si en modo manual el firmware deja de dar una temperatura (sin ella no se puede vigilar);
///   - si en el límite de temperatura no se pueden poner los ventiladores al 100 %.
/// En el límite (CPU 90 °C o GPU 85 °C) los pone al 100 % en manual, no en automático: en Equilibrado, automático
/// es ~54 % a esas temperaturas (ver <see cref="ManualTempCheck"/>). Al bajar, vuelve a la velocidad que había.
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
    private bool _unknownModeLogged;
    private bool _closing; // Coolant se cierra por un error: ya no se pone nada en manual
    // Última velocidad pedida (manual o curva), para volver a ella al bajar del límite. -1 = no se sabe (AdoptManual).
    private int _cpuPercent = -1, _gpuPercent = -1;

    public bool ManualActive { get; private set; }

    /// <summary>En el límite de temperatura: los ventiladores van al 100 % y las velocidades nuevas esperan a que baje.</summary>
    public bool AtLimit => ManualActive && _tempCheck.AtLimit;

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
        if (_closing) return false;
        bool ok;
        try { ok = _wmi.SetFanMode(FanMode.Manual) && _wmi.SetFanSpeeds(cpuPercent, gpuPercent); }
        catch (Exception ex) { FanWatchdog.LogError("ventiladores: no se pudo pasar a manual", ex); ok = false; }
        if (!ok)
        {
            // Si tampoco vuelve a automático, puede haberse quedado en manual a medias: se vigila como si lo estuviera.
            if (!RestoreAuto()) AdoptManual();
            return false;
        }
        ManualActive = true;
        _autoReads = 0;
        _tempCheck.Reset();
        (_cpuPercent, _gpuPercent) = (cpuPercent, gpuPercent);
        Interlocked.Exchange(ref _restored, 0);
        FanWatchdog.EnsureRunning(); // por si Coolant muere sin poder volver a auto
        return true;
    }

    /// <summary>
    /// Los ventiladores están (o pueden estar) en manual y no se pudieron devolver a automático: se vigilan como si los
    /// hubiera puesto esta sesión (límites de temperatura, vuelta a automático al salir y vigilante).
    /// </summary>
    public void AdoptManual()
    {
        ManualActive = true;
        _autoReads = 0;
        _tempCheck.Reset();
        (_cpuPercent, _gpuPercent) = (-1, -1);
        Interlocked.Exchange(ref _restored, 0);
        FanWatchdog.EnsureRunning();
    }

    public bool SetSpeed(int percent) => SetSpeeds(percent, percent);

    /// <summary>
    /// En el límite de temperatura no escribe: apunta la velocidad y la pone al bajar del límite (los ventiladores siguen
    /// al 100 %). Devuelve true, porque la petición queda aceptada.
    /// </summary>
    public bool SetSpeeds(int cpuPercent, int gpuPercent)
    {
        if (!ManualActive || _closing) return false;
        FanWatchdog.EnsureRunning(); // si se cerró por inactividad o lo mataron, se relanza
        if (_tempCheck.AtLimit)
        {
            (_cpuPercent, _gpuPercent) = (cpuPercent, gpuPercent);
            return true;
        }
        if (!TrySetSpeeds(cpuPercent, gpuPercent, "cambiar la velocidad")) return false;
        (_cpuPercent, _gpuPercent) = (cpuPercent, gpuPercent);
        return true;
    }

    /// <summary>
    /// Llamar en cada lectura: si el firmware ya está en automático (lo hizo el vigilante, NitroSense u
    /// otro programa), Coolant deja de considerarse en manual. Devuelve true si cambió. Si el firmware no dice el modo, no
    /// se supone nada: se sigue vigilando la temperatura.
    /// </summary>
    public bool SyncWithFirmware(SensorSnapshot s)
    {
        if (!ManualActive || FanModeReply.IsManual(s.FanModes))
        {
            _autoReads = 0;
            _unknownModeLogged = false;
            return false;
        }
        if (FanModeReply.IsUnknown(s.FanModes))
        {
            if (!_unknownModeLogged) FanWatchdog.Log("ventiladores: el firmware no dice en qué modo están; se siguen vigilando");
            _unknownModeLogged = true;
            return false;
        }
        _unknownModeLogged = false;
        // Dos lecturas seguidas, para no soltar el manual por una lectura rara justo tras cambiarlo.
        if (++_autoReads < 2) return false;
        _autoReads = 0;
        ManualActive = false;
        _tempCheck.Reset();
        return true;
    }

    public bool RestoreAuto()
    {
        bool ok;
        try { ok = _wmi.SetFanMode(FanMode.Auto); }
        catch (Exception ex) { FanWatchdog.LogError("ventiladores: no se pudo volver a automático", ex); ok = false; }
        if (ok) { ManualActive = false; _tempCheck.Reset(); }
        return ok;
    }

    /// <summary>
    /// Llamar en cada lectura, en manual o curva (ver <see cref="ManualTempCheck"/>): al llegar al límite pone los
    /// ventiladores al 100 % y, si el firmware no deja, vuelve a automático; al bajar del límite vuelve a la velocidad
    /// pedida; sin temperatura, a automático. Tras TooHot, <see cref="AtLimit"/> dice si el 100 % se puso.
    /// </summary>
    public ManualTempCheck.Result CheckTemperatures(SensorSnapshot s, bool ecSuspected = false)
    {
        if (!ManualActive)
        {
            _tempCheck.Reset();
            return ManualTempCheck.Result.Ok;
        }
        var result = _tempCheck.Check(s.CpuTemp, s.GpuTemp, ecSuspected);
        switch (result)
        {
            case ManualTempCheck.Result.TooHot:
                if (!TrySetSpeeds(100, 100, "poner los ventiladores al 100 % en el límite"))
                {
                    _tempCheck.Reset(); // si tampoco vuelve a automático, la siguiente lectura lo intenta otra vez
                    RestoreAuto();
                }
                break;
            case ManualTempCheck.Result.Cooled:
                // Sin velocidad conocida (manual heredado al arrancar) se queda al 100 %: es el lado seguro.
                if (_cpuPercent >= 0 && !TrySetSpeeds(_cpuPercent, _gpuPercent, "volver a la velocidad de antes del límite"))
                    RestoreAuto();
                break;
            case ManualTempCheck.Result.Unknown:
                RestoreAuto();
                break;
        }
        return result;
    }

    private bool TrySetSpeeds(int cpuPercent, int gpuPercent, string what)
    {
        try
        {
            FanWatchdog.EnsureRunning();
            if (_wmi.SetFanSpeeds(cpuPercent, gpuPercent)) return true;
            FanWatchdog.Log($"ventiladores: el firmware no dejó {what}");
        }
        catch (Exception ex) { FanWatchdog.LogError($"ventiladores: no se pudo {what}", ex); }
        return false;
    }

    private void OnExit(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _restored, 1) == 1) return;
        if (ManualActive) RestoreAuto();
    }

    private void OnThreadException(object? sender, ThreadExceptionEventArgs e)
    {
        _closing = true; // con el aviso abierto sigue habiendo lecturas: que la curva no vuelva a poner el manual
        OnExit(sender, e); // primero los ventiladores; después, contarlo
        LogCrash("error inesperado en la interfaz, Coolant se cierra", e.Exception);
        string fans = ManualActive
            ? "No he podido devolver los ventiladores a automático; al cerrar, el vigilante lo intentará otra vez."
            : "Los ventiladores están en automático.";
        MessageBox.Show($"Error inesperado. {fans}\n\n{e.Exception.Message}\n\n" +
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
