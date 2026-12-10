// Copias mínimas de tipos de src/Coolant/Hardware, para no arrastrar WMI ni WinForms a las pruebas. Si cambian allí,
// cambiar aquí (MinManualFanPercent se comprueba contra el código en Program.cs).
namespace Coolant.Hardware
{
    public enum PerformanceProfile : byte { Quiet = 0, Balanced = 1, Performance = 4, Turbo = 5, Eco = 6 }
    public enum FanMode : byte { Unknown = 0, Auto = 1, Max = 2, Manual = 3 }
    public readonly record struct SensorSnapshot(
        int? CpuTemp, int? GpuTemp, int? CpuFanRpm, int? GpuFanRpm, PerformanceProfile? Profile,
        (FanMode Cpu, FanMode Gpu) FanModes);

    public static class AcerWmi
    {
        public const int MinManualFanPercent = 30;
    }

    /// <summary>FanGuard falso: apunta las escrituras y deja simular fallos y vueltas a automático.</summary>
    public sealed class FanGuard
    {
        public const int MaxCpuTempManual = ManualTempCheck.MaxCpuTemp;
        public const int MaxGpuTempManual = ManualTempCheck.MaxGpuTemp;

        public bool ManualActive { get; private set; }
        public bool FailWrites { get; set; }
        public List<string> Writes { get; } = [];

        public bool SetManual(int cpuPercent, int gpuPercent)
        {
            if (FailWrites) { RestoreAuto(); return false; } // como el de verdad: si falla, automático
            ManualActive = true;
            Writes.Add($"manual {cpuPercent}/{gpuPercent}");
            return true;
        }

        public bool SetSpeeds(int cpuPercent, int gpuPercent)
        {
            if (!ManualActive || FailWrites) return false;
            Writes.Add($"velocidad {cpuPercent}/{gpuPercent}");
            return true;
        }

        public bool RestoreAuto()
        {
            ManualActive = false;
            Writes.Add("auto");
            return true;
        }

        /// <summary>Como si el vigilante o el límite de temperatura hubieran vuelto a automático por su cuenta.</summary>
        public void TripToAuto() => ManualActive = false;
    }
}
