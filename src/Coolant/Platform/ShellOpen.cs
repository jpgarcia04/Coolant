using System.Diagnostics;
using Coolant.Hardware;

namespace Coolant.Platform;

/// <summary>
/// Abrir una web o una carpeta desde Coolant, que corre como administrador. Con ShellExecute, el navegador (el programa
/// que el usuario tenga asociado a https, que cualquier programa del usuario puede cambiar) arrancaría también como
/// administrador. Por eso se le pasa al Explorador, por su ruta completa como en el resto de Coolant: explorer.exe nunca
/// se queda elevado (le pasa la orden al Explorador del escritorio o se relanza sin elevar), así que lo que abre, lo abre
/// sin elevar. Ver https://devblogs.microsoft.com/oldnewthing/20220524-00/?p=106682.
/// </summary>
internal static class ShellOpen
{
    private static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>Abre una dirección https fija de Coolant (nunca una que venga de fuera). false si no se pudo.</summary>
    public static bool Url(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && Run($"\"{uri.AbsoluteUri}\"");

    /// <summary>Abre una carpeta en el Explorador. false si no existe o no se pudo.</summary>
    public static bool Folder(string path) => Directory.Exists(path) && Run($"\"{Path.GetFullPath(path)}\"");

    private static bool Run(string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Explorer, args) { UseShellExecute = false })?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            FanWatchdog.LogError($"coolant: no se pudo abrir {args}", ex);
            return false;
        }
    }
}
