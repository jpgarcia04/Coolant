using System.Globalization;
using System.Runtime.InteropServices;

namespace Coolant.UI;

/// <summary>
/// Números para la interfaz. La app va con InvariantGlobalization (sin datos de cultura, para no gastar memoria), y con
/// ella "N0" escribe "4,350", que en España se lee como cuatro coma treinta y cinco. Las rpm van sin separador de miles
/// (4350, como recomienda la RAE con cuatro cifras y como ya hacía el Historial) y los decimales llevan el separador de
/// la configuración regional de Windows (coma en España, punto en México), leído con una llamada a Windows.
/// </summary>
internal static class Num
{
    private static readonly NumberFormatInfo Format = new()
    {
        NumberDecimalSeparator = UserDecimalSeparator(),
        NumberGroupSeparator = "",
    };

    /// <summary>Entero sin separador de miles: 4350.</summary>
    public static string Int(double value) => Math.Round(value).ToString("F0", CultureInfo.InvariantCulture);

    /// <summary>Un decimal con el separador del usuario: 15,8 (o 15.8).</summary>
    public static string Dec1(double value) => value.ToString("F1", Format);

    /// <summary>Dos decimales con el separador del usuario: 1,25.</summary>
    public static string Dec2(double value) => value.ToString("F2", Format);

    private static string UserDecimalSeparator()
    {
        var buffer = new char[8];
        int n = GetLocaleInfoEx(null, LocaleSDecimal, buffer, buffer.Length); // cuenta el \0 final
        return n > 1 ? new string(buffer, 0, n - 1) : ",";
    }

    private const uint LocaleSDecimal = 0x0E;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetLocaleInfoEx(string? localeName, uint lcType, char[] data, int dataLength);
}
