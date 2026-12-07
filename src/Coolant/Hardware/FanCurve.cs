using System.Text.Json;
using System.Text.Json.Serialization;

namespace Coolant.Hardware;

/// <summary>Curva temperatura (°C) → velocidad (%), con interpolación lineal entre puntos.</summary>
public sealed class FanCurve
{
    public IReadOnlyList<(int Temp, int Percent)> Points { get; }

    public FanCurve(IEnumerable<(int Temp, int Percent)> points)
    {
        // Normaliza: ordena por temperatura, limita valores y obliga a que no baje al subir la temperatura.
        var list = points
            .Select(p => (Temp: Math.Clamp(p.Temp, 20, 100), Percent: Math.Clamp(p.Percent, AcerWmi.MinManualFanPercent, 100)))
            .OrderBy(p => p.Temp)
            .ToList();
        if (list.Count < 2) throw new ArgumentException("Una curva necesita al menos 2 puntos.");
        for (int i = 1; i < list.Count; i++)
            if (list[i].Percent < list[i - 1].Percent) list[i] = (list[i].Temp, list[i - 1].Percent);
        Points = list;
    }

    public int Evaluate(int temp)
    {
        if (temp <= Points[0].Temp) return Points[0].Percent;
        for (int i = 1; i < Points.Count; i++)
        {
            var (t1, p1) = Points[i];
            if (temp > t1) continue;
            var (t0, p0) = Points[i - 1];
            if (t1 == t0) return p1;
            return p0 + (int)Math.Round((p1 - p0) * (temp - t0) / (double)(t1 - t0));
        }
        return Points[^1].Percent;
    }
}

/// <summary>Un juego de curvas con nombre: el ventilador de la CPU sigue a la CPU y el de la GPU a la GPU.</summary>
public sealed record CurveSet(string Name, FanCurve Cpu, FanCurve Gpu);

/// <summary>
/// Curvas guardadas en %LOCALAPPDATA%\Coolant\curvas.json. Si no existe, se crea con los preajustes,
/// para que JP pueda editarlas con cualquier editor de texto. Si el archivo está mal, se usan los preajustes.
/// </summary>
public static class CurveStore
{
    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Coolant", "curvas.json");

    // Valores de partida, no medidos: hay que ajustarlos en el portátil. Todas llegan al 100 % antes
    // de los límites de FanGuard (CPU 90 °C, GPU 85 °C), que siguen activos y vuelven a automático.
    public static IReadOnlyList<CurveSet> Presets { get; } =
    [
        new("Silenciosa",
            new([(55, 30), (70, 40), (80, 60), (86, 80), (89, 100)]),
            new([(50, 30), (62, 40), (72, 60), (79, 80), (83, 100)])),
        new("Equilibrada",
            new([(50, 30), (65, 45), (75, 60), (82, 80), (87, 100)]),
            new([(45, 30), (58, 45), (68, 60), (75, 80), (80, 100)])),
        new("Agresiva",
            new([(45, 40), (60, 55), (70, 75), (78, 90), (83, 100)]),
            new([(40, 40), (52, 55), (62, 75), (70, 90), (76, 100)])),
    ];

    private static readonly JsonSerializerOptions Json = new() { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>Devuelve las curvas y, si algo falla, un mensaje para mostrar (y se usan los preajustes).</summary>
    public static (IReadOnlyList<CurveSet> Sets, string? Error) Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                Save(Presets);
                return (Presets, null);
            }
            var file = JsonSerializer.Deserialize<Dictionary<string, CurveFile>>(File.ReadAllText(FilePath), Json)
                       ?? throw new InvalidDataException("archivo vacío");
            var sets = file.Select(kv => new CurveSet(kv.Key, ToCurve(kv.Value.Cpu), ToCurve(kv.Value.Gpu))).ToList();
            return sets.Count > 0 ? (sets, null) : (Presets, "curvas.json no tiene ninguna curva");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or InvalidDataException or ArgumentException or NullReferenceException)
        {
            return (Presets, $"curvas.json no es válido ({ex.Message}); uso los preajustes");
        }
    }

    private static void Save(IEnumerable<CurveSet> sets)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        // A mano en vez de WriteIndented, para que cada curva quede en una línea y sea fácil de editar.
        var sb = new System.Text.StringBuilder("{\n");
        var list = sets.ToList();
        for (int i = 0; i < list.Count; i++)
        {
            sb.Append($"  {JsonSerializer.Serialize(list[i].Name)}: {{\n");
            sb.Append($"    \"cpu\": {Points(list[i].Cpu)},\n");
            sb.Append($"    \"gpu\": {Points(list[i].Gpu)}\n");
            sb.Append(i < list.Count - 1 ? "  },\n" : "  }\n");
        }
        sb.Append("}\n");
        File.WriteAllText(FilePath, sb.ToString());

        static string Points(FanCurve c) => "[" + string.Join(", ", c.Points.Select(p => $"[{p.Temp}, {p.Percent}]")) + "]";
    }

    private static FanCurve ToCurve(int[][] points) => new(points.Select(p =>
        p.Length == 2 ? (p[0], p[1]) : throw new InvalidDataException("cada punto es [temperatura, porcentaje]")));

    // Formato del archivo: { "Equilibrada": { "cpu": [[50, 30], [65, 45], ...], "gpu": [...] }, ... }
    public sealed record CurveFile(
        [property: JsonPropertyName("cpu")] int[][] Cpu,
        [property: JsonPropertyName("gpu")] int[][] Gpu);
}
