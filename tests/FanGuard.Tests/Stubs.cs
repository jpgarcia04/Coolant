// Lo mínimo de WMI, Windows Forms y Windows para compilar FanGuard.cs fuera de Windows. Los tipos copiados de
// src/Coolant/Hardware/AcerWmi.cs tienen que cambiar si cambian allí.
namespace Coolant.Hardware
{
    public enum PerformanceProfile : byte { Quiet = 0, Balanced = 1, Performance = 4, Turbo = 5, Eco = 6 }
    public enum FanMode : byte { Unknown = 0, Auto = 1, Max = 2, Manual = 3 }
    public readonly record struct SensorSnapshot(
        int? CpuTemp, int? GpuTemp, int? CpuFanRpm, int? GpuFanRpm, PerformanceProfile? Profile,
        (FanMode Cpu, FanMode Gpu) FanModes);

    /// <summary>Firmware falso: apunta las escrituras y deja simular que las rechaza o que lanza un error.</summary>
    public sealed class AcerWmi
    {
        public const int MinManualFanPercent = 30;
        public List<string> Writes { get; } = [];
        public bool RejectAuto, RejectManual, RejectSpeed, Throw;

        public bool SetFanMode(FanMode mode)
        {
            if (Throw) throw new FirmwareBusyException("ocupado");
            if (mode == FanMode.Auto ? RejectAuto : RejectManual) return false;
            Writes.Add(mode == FanMode.Auto ? "auto" : "manual");
            return true;
        }

        public bool SetFanSpeeds(int cpu, int gpu)
        {
            if (Throw) throw new FirmwareBusyException("ocupado");
            if (RejectSpeed) return false;
            Writes.Add($"{cpu}/{gpu}");
            return true;
        }
    }

    public static class FanWatchdog
    {
        public static int Launches;
        public static string LogPath => "coolant.log";
        public static void EnsureRunning() => Launches++;
        public static void Log(string line) { }
        public static void LogError(string what, Exception ex) { }
    }
}

namespace Microsoft.Win32
{
    public sealed class SessionEndingEventArgs : EventArgs;
    public delegate void SessionEndingEventHandler(object? sender, SessionEndingEventArgs e);
    public static class SystemEvents
    {
        public static event SessionEndingEventHandler? SessionEnding;
        public static void End() => SessionEnding?.Invoke(null, new SessionEndingEventArgs());
    }
}

public sealed class ThreadExceptionEventArgs(Exception ex) : EventArgs { public Exception Exception => ex; }
public delegate void ThreadExceptionEventHandler(object? sender, ThreadExceptionEventArgs e);
public static class Application
{
    public static event ThreadExceptionEventHandler? ThreadException;
    public static void Crash() => ThreadException?.Invoke(null, new ThreadExceptionEventArgs(new InvalidOperationException("prueba")));
    public static void Exit() { }
}
public enum MessageBoxButtons { OK }
public enum MessageBoxIcon { Error }
public static class MessageBox
{
    public static string Last = "";
    /// <summary>Lo que pasa mientras el aviso está abierto.</summary>
    public static Action? WhileOpen;
    public static void Show(string text, string title, MessageBoxButtons buttons, MessageBoxIcon icon) { Last = text; WhileOpen?.Invoke(); }
}
