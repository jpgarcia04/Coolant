// Copias mínimas de tipos de src/Coolant/Hardware/AcerWmi.cs, para no arrastrar WMI a las pruebas. Si cambian allí, cambiar aquí.
namespace Coolant.Hardware
{
    public enum PerformanceProfile : byte { Quiet = 0, Balanced = 1, Performance = 4, Turbo = 5, Eco = 6 }
    public enum FanMode : byte { Unknown = 0, Auto = 1, Max = 2, Manual = 3 }
    public readonly record struct SensorSnapshot(
        int? CpuTemp, int? GpuTemp, int? CpuFanRpm, int? GpuFanRpm, PerformanceProfile? Profile,
        (FanMode Cpu, FanMode Gpu) FanModes);
}
