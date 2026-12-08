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
    /// <summary>Perfil automático por app (reglas en perfiles-por-app.json). Desactivado por defecto: lo activa JP.</summary>
    public bool AutoProfileEnabled { get; set; }
    /// <summary>Perfil puesto por una regla y aún sin devolver: si Coolant se cierra o se cuelga, al volver se restaura igual.</summary>
    public Hardware.AutoProfileSession? AutoProfileSession { get; set; }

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
