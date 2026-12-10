using System.Text.Json;

namespace Coolant;

/// <summary>Ajustes de Coolant en %LOCALAPPDATA%\Coolant\settings.json. Si el archivo falta o está mal, valores por defecto.</summary>
internal sealed class Settings
{
    public bool NitroKeyEnabled { get; set; }
    public uint? NitroKeyScan { get; set; }
    public bool NitroKeyExtended { get; set; }
    /// <summary>Animación de la gota al abrir Coolant (no al arrancar en la bandeja con Windows).</summary>
    public bool StartupAnimation { get; set; } = true;
    /// <summary>Sugerencias de perfil en el módulo Perfil (nunca cambian el perfil solas).</summary>
    public bool ProfileSuggestions { get; set; } = true;
    /// <summary>
    /// Último modo de ventiladores elegido por el usuario: "Auto", "Manual" o "Curve". Solo para enseñarlo en la ventana: no se
    /// vuelve a poner solo al arrancar (retirado el 2026-12-08 tras el segundo cuelgue del EC).
    /// </summary>
    public string FanMode { get; set; } = "Auto";
    public int FanPercent { get; set; } = 60;
    public string? FanCurve { get; set; }
    /// <summary>Caja negra: anotar cada 10 s lo que ya se lee (historial.bin, 48 h, ~270 KB).</summary>
    public bool BlackBox { get; set; } = true;
    /// <summary>Con la ventana cerrada, la gota de la bandeja cambia de color con la temperatura (UI/TrayHeat.cs).</summary>
    public bool TrayHeatIcon { get; set; } = true;
    /// <summary>
    /// En un modelo en el que no se ha probado el control manual (ver Hardware/ModelSupport.cs), el usuario aceptó usar
    /// el modo Manual y las curvas igualmente.
    /// </summary>
    public bool UntestedModelFanControl { get; set; }

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Coolant", "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new Settings()
                : new Settings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Settings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            Platform.AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
