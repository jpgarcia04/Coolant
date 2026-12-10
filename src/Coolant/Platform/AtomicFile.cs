using System.Text;

namespace Coolant.Platform;

/// <summary>
/// Escribe un archivo entero sin dejarlo nunca a medias: primero en un .tmp al lado y luego lo cambia por el bueno de una
/// vez. Si se va la luz o Windows corta el proceso justo entonces, queda el archivo de antes entero. Con una escritura
/// directa quedaba un JSON cortado, y al arrancar se descartaba sin avisar (ajustes por defecto y curva personalizada
/// perdida).
/// </summary>
internal static class AtomicFile
{
    public static void WriteAllText(string path, string contents)
    {
        string tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(contents));
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }
}
