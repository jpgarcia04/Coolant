using Coolant.UI;

namespace Coolant;

/// <summary>Icono propio (Assets/coolant.ico, generado con tools/make-icon.py), incrustado en el ensamblado.</summary>
internal static class AppIcon
{
    private const string Resource = "Coolant.Assets.coolant.ico";

    /// <summary>Para la bandeja: el tamaño pequeño del sistema (16 px al 100 %, 20 al 125 %, 24 al 150 %).</summary>
    public static Icon Small { get; } = Load(Resource, SystemInformation.SmallIconSize);

    /// <summary>Para la barra de título y Alt+Tab.</summary>
    public static Icon Large { get; } = Load(Resource, SystemInformation.IconSize);

    // Gotas de color de la bandeja: cada una se carga la primera vez que se enseña (unos KB) y se queda.
    private static readonly Lazy<Icon> Warm = Tray("warm"), Hot = Tray("hot"), Critical = Tray("critical"), Alert = Tray("alert");

    /// <summary>La gota de la bandeja para una franja de temperatura (<see cref="TrayHeat"/>).</summary>
    public static Icon ForHeat(TrayHeat.Level level) => level switch
    {
        TrayHeat.Level.Warm => Warm.Value,
        TrayHeat.Level.Hot => Hot.Value,
        TrayHeat.Level.Critical => Critical.Value,
        TrayHeat.Level.Alert => Alert.Value,
        _ => Small,
    };

    private static Lazy<Icon> Tray(string name) => new(() => Load($"Coolant.Assets.coolant-{name}.ico", SystemInformation.SmallIconSize));

    private static Icon Load(string resource, Size size)
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream(resource);
        return stream is null ? SystemIcons.Application : new Icon(stream, size);
    }
}
