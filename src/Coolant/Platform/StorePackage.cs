using System.Runtime.InteropServices;
using System.Xml;

namespace Coolant.Platform;

/// <summary>
/// Nombre e icono de las apps de la Microsoft Store (paquetes MSIX en C:\Program Files\WindowsApps). Su ejecutable no
/// dice cómo se llama la app (WhatsApp: «WhatsApp.Root») y a veces no trae icono: los dos están en el AppxManifest.xml
/// del paquete, igual que los lee el menú Inicio. La carpeta del paquete se saca de la ruta del exe, sin abrir el
/// proceso. Se lee una vez por paquete y se guarda.
/// </summary>
internal static class StorePackage
{
    internal sealed record Info(string? Name, string? Logo);

    private static readonly Dictionary<string, Info?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>null si el exe no es de un paquete de la Store o no se pudo leer su manifiesto.</summary>
    public static Info? Of(string exePath)
    {
        string? root = PackageRoot(exePath);
        if (root is null) return null;
        if (!Cache.TryGetValue(root, out var info))
        {
            try { info = Read(root); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or ArgumentException) { info = null; }
            Cache[root] = info;
        }
        return info;
    }

    public static void Clear() => Cache.Clear();

    /// <summary>C:\Program Files\WindowsApps\&lt;nombre completo del paquete&gt;, o null.</summary>
    internal static string? PackageRoot(string exePath)
    {
        const string Marker = @"\WindowsApps\";
        int i = exePath.IndexOf(Marker, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        int start = i + Marker.Length;
        int end = exePath.IndexOf('\\', start);
        return end > start ? exePath[..end] : null;
    }

    private static Info? Read(string root)
    {
        string manifest = Path.Combine(root, "AppxManifest.xml");
        if (!File.Exists(manifest)) return null;
        string? identity = null, pkgName = null, appName = null, logo = null;
        using (var r = XmlReader.Create(manifest, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
        {
            while (r.Read())
            {
                if (r.NodeType != XmlNodeType.Element) continue;
                switch (r.LocalName)
                {
                    case "Identity": identity ??= r.GetAttribute("Name"); break;
                    case "DisplayName" when pkgName is null: pkgName = r.ReadElementContentAsString().Trim(); break;
                    case "VisualElements" when appName is null:
                        appName = r.GetAttribute("DisplayName");
                        logo = r.GetAttribute("Square44x44Logo") ?? r.GetAttribute("Square150x150Logo");
                        break;
                }
            }
        }
        string fullName = Path.GetFileName(root);
        string? name = Resolve(appName, fullName, identity) ?? Resolve(pkgName, fullName, identity);
        return new Info(name, logo is null ? null : BestLogo(Path.Combine(root, logo)));
    }

    /// <summary>Los nombres pueden ser «ms-resource:Clave»: se traducen con SHLoadIndirectString, como hace el Explorador.</summary>
    private static unsafe string? Resolve(string? value, string fullName, string? identity)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!value.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return value.Trim();
        if (identity is null) return null;
        string key = value["ms-resource:".Length..];
        string uri = key.StartsWith("//") ? "ms-resource:" + key
            : key.StartsWith('/') ? $"ms-resource://{identity}{key}"
            : $"ms-resource://{identity}/Resources/{key}";
        char* buf = stackalloc char[256];
        if (SHLoadIndirectString($"@{{{fullName}?{uri}}}", buf, 256, IntPtr.Zero) != 0) return null;
        var s = new string(buf).Trim();
        return s.Length is > 0 and <= 60 ? s : null;
    }

    /// <summary>
    /// El logo del manifiesto («Assets\AppList.png») no existe tal cual: hay variantes con calificadores
    /// (AppList.targetsize-32.png, AppList.scale-200.png…). Se elige la más cercana a 32 px, mejor sin placa de fondo.
    /// </summary>
    internal static string? BestLogo(string logo)
    {
        if (File.Exists(logo)) return logo;
        string? dir = Path.GetDirectoryName(logo);
        if (dir is null || !Directory.Exists(dir)) return null;
        string stem = Path.GetFileNameWithoutExtension(logo), ext = Path.GetExtension(logo);
        string? best = null; int bestScore = int.MinValue;
        foreach (var f in Directory.EnumerateFiles(dir, stem + ".*" + ext))
        {
            string q = Path.GetFileNameWithoutExtension(f)[stem.Length..].ToLowerInvariant();
            if (q.Contains("contrast") || q.Contains("lightunplated")) continue;
            int score = 0;
            var m = System.Text.RegularExpressions.Regex.Match(q, @"targetsize-(\d+)");
            if (m.Success) score = 100 - Math.Abs(int.Parse(m.Groups[1].Value) - 32);
            else if ((m = System.Text.RegularExpressions.Regex.Match(q, @"scale-(\d+)")).Success)
                score = 50 - Math.Abs(int.Parse(m.Groups[1].Value) * 44 / 100 - 32);
            if (q.Contains("unplated")) score += 10;
            if (score > bestScore) { bestScore = score; best = f; }
        }
        return best;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern unsafe int SHLoadIndirectString(string pszSource, char* pszOutBuf, int cchOutBuf, IntPtr ppvReserved);
}
