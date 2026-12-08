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
    /// <summary>Último modo de ventiladores elegido por JP: "Auto", "Manual" o "Curve".</summary>
    public string FanMode { get; set; } = "Auto";
    public int FanPercent { get; set; } = 60;
    public string? FanCurve { get; set; }
    /// <summary>
    /// Volver a poner ese modo al arrancar Coolant y al volver de la suspensión (manual; la curva ya se reanudaba).
    /// Desactivado por defecto: es una escritura en un momento nuevo y se activa a mano tras probarla.
    /// </summary>
    public bool RestoreFanMode { get; set; }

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
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
