using System.Management;

namespace Coolant.Hardware;

/// <summary>
/// Acceso a la clase WMI AcerGamingFunction (GUID 7A4DDFE7-5B5D-40B4-8595-4408E0CC7F56).
/// Formatos de bits documentados en docs/viabilidad.md (fuente: drivers/platform/x86/acer-wmi.c).
/// Escrituras permitidas (probadas con OK de JP el 2026-12-04, ver docs/estado.md):
///   - perfil: SetGamingMiscSetting índice 0x0B
///   - ventiladores: SetGamingFanBehavior (auto/manual) y SetGamingFanSpeed (30-100 %)
/// Cualquier otra escritura necesita antes un script de prueba con reversión y el OK de JP.
/// </summary>
public sealed class AcerWmi : IDisposable
{
    private const string Namespace = @"root\WMI";
    private const string ClassName = "AcerGamingFunction";

    private readonly ManagementObject _instance;

    private AcerWmi(ManagementObject instance) => _instance = instance;

    /// <summary>Devuelve null si la clase no existe (otro portátil, o sin permisos de administrador).</summary>
    public static AcerWmi? TryOpen()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(Namespace, $"SELECT * FROM {ClassName}");
            foreach (ManagementObject mo in searcher.Get())
                return new AcerWmi(mo);
        }
        catch (ManagementException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    private ulong Get(string method, uint input)
    {
        if (!method.StartsWith("Get", StringComparison.Ordinal))
            throw new InvalidOperationException($"{method} no es un método de lectura.");

        using var inParams = _instance.GetMethodParameters(method);
        inParams["gmInput"] = input;
        using var outParams = _instance.InvokeMethod(method, inParams, null);
        return Convert.ToUInt64(outParams["gmOutput"]);
    }

    /// <summary>Bitmap de sensores soportados (sensor N soportado si el bit N-1 está a 1).</summary>
    public ushort GetSupportedSensors()
    {
        ulong o = Get("GetGamingSysInfo", 0x0000);
        return (ushort)((o >> 24) & 0xFFFF);
    }

    /// <summary>Lectura de un sensor; null si el firmware devuelve error.</summary>
    public int? ReadSensor(Sensor sensor)
    {
        ulong o = Get("GetGamingSysInfo", 0x0001u | ((uint)sensor << 8));
        if ((o & 0xFF) != 0) return null;
        return (int)((o >> 8) & 0xFFFF);
    }

    public PerformanceProfile? GetProfile()
    {
        ulong o = Get("GetGamingMiscSetting", 0x0B);
        if ((o & 0xFF) != 0) return null;
        return (PerformanceProfile)((o >> 8) & 0xFF);
    }

    public byte? GetSupportedProfiles()
    {
        ulong o = Get("GetGamingMiscSetting", 0x0A);
        if ((o & 0xFF) != 0) return null;
        return (byte)((o >> 8) & 0xFF);
    }

    public (FanMode Cpu, FanMode Gpu) GetFanModes()
    {
        ulong o = Get("GetGamingFanBehavior", 0x9); // bit0 CPU | bit3 GPU
        return ((FanMode)((o >> 8) & 0x3), (FanMode)((o >> 14) & 0x3));
    }

    // ---------------------------------------------------------------- escrituras

    private const ushort FanBitmapBoth = 0x9; // bit0 CPU | bit3 GPU
    public const int MinManualFanPercent = 30;

    private bool Set(string method, ulong input)
    {
        if (method is not ("SetGamingMiscSetting" or "SetGamingFanBehavior" or "SetGamingFanSpeed"))
            throw new InvalidOperationException($"{method} no está en la lista de escrituras probadas.");

        using var inParams = _instance.GetMethodParameters(method);
        inParams["gmInput"] = input;
        using var outParams = _instance.InvokeMethod(method, inParams, null);
        return (Convert.ToUInt64(outParams["gmOutput"]) & 0xFF) == 0;
    }

    /// <summary>Cambia el perfil si el firmware lo anuncia como soportado. Devuelve false si lo rechaza.</summary>
    public bool SetProfile(PerformanceProfile profile)
    {
        byte? supported = GetSupportedProfiles();
        if (supported is null || (supported.Value & (1 << (int)profile)) == 0) return false;
        return Set("SetGamingMiscSetting", 0x0Bul | ((ulong)profile << 8));
    }

    /// <summary>Modo de ambos ventiladores. Auto es la reversión segura.</summary>
    public bool SetFanMode(FanMode mode)
    {
        if (mode is not (FanMode.Auto or FanMode.Manual))
            throw new ArgumentOutOfRangeException(nameof(mode), "Solo auto o manual (los probados).");
        ulong input = FanBitmapBoth | ((ulong)mode << 16) | ((ulong)mode << 22);
        return Set("SetGamingFanBehavior", input);
    }

    /// <summary>Velocidad manual de ambos ventiladores, limitada a 30-100 %.</summary>
    public bool SetFanSpeed(int percent) => SetFanSpeeds(percent, percent);

    /// <summary>Velocidad manual de cada ventilador por separado (para las curvas), limitada a 30-100 %.</summary>
    public bool SetFanSpeeds(int cpuPercent, int gpuPercent)
    {
        cpuPercent = Math.Clamp(cpuPercent, MinManualFanPercent, 100);
        gpuPercent = Math.Clamp(gpuPercent, MinManualFanPercent, 100);
        bool cpu = Set("SetGamingFanSpeed", 0x01ul | ((ulong)cpuPercent << 8));
        bool gpu = Set("SetGamingFanSpeed", 0x04ul | ((ulong)gpuPercent << 8));
        return cpu && gpu;
    }

    public SensorSnapshot ReadAll() => new(
        CpuTemp: ReadSensor(Sensor.CpuTemperature),
        GpuTemp: ReadSensor(Sensor.GpuTemperature),
        CpuFanRpm: ReadSensor(Sensor.CpuFanSpeed),
        GpuFanRpm: ReadSensor(Sensor.GpuFanSpeed),
        Profile: GetProfile(),
        FanModes: GetFanModes());

    public void Dispose() => _instance.Dispose();
}

public enum Sensor : byte
{
    CpuTemperature = 0x01,
    CpuFanSpeed = 0x02,
    ExternalTemperature = 0x03,
    GpuFanSpeed = 0x06,
    GpuTemperature = 0x0A,
}

public enum PerformanceProfile : byte
{
    Quiet = 0x00,
    Balanced = 0x01,
    Performance = 0x04,
    Turbo = 0x05, // no soportado en el ANV15-51
    Eco = 0x06,
}

public enum FanMode : byte
{
    Unknown = 0,
    Auto = 1,
    Max = 2,
    Manual = 3,
}

public readonly record struct SensorSnapshot(
    int? CpuTemp, int? GpuTemp, int? CpuFanRpm, int? GpuFanRpm, PerformanceProfile? Profile,
    (FanMode Cpu, FanMode Gpu) FanModes);
