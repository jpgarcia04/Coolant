namespace Coolant;

/// <summary>Icono propio (Assets/coolant.ico, generado con tools/make-icon.py), incrustado en el ensamblado.</summary>
internal static class AppIcon
{
    private const string Resource = "Coolant.Assets.coolant.ico";

    /// <summary>Para la bandeja: el tamaño pequeño del sistema (16 px al 100 %, 20 al 125 %, 24 al 150 %).</summary>
    public static Icon Small { get; } = Load(SystemInformation.SmallIconSize);

    /// <summary>Para la barra de título y Alt+Tab.</summary>
    public static Icon Large { get; } = Load(SystemInformation.IconSize);

    private static Icon Load(Size size)
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream(Resource);
        return stream is null ? SystemIcons.Application : new Icon(stream, size);
    }
}
