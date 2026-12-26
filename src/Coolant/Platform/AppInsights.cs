namespace Coolant.Platform;

/// <summary>Una fuga sospechosa: lo que creció la memoria o los identificadores en los últimos minutos.</summary>
public sealed record LeakInfo(long GrowthBytes, long GrowthHandles, double Minutes);

/// <summary>
/// Fugas: lo que el Administrador de tareas no dice. Guarda, por app (y por proceso vigilado), una muestra cada 30 s de
/// los últimos 10 min y avisa si la memoria privada o los identificadores crecen sin parar los 10 min (sin ruido: JP solo quiere verlo si hay un problema). Así se habría
/// visto el 2026-12-08 lo de wlanext.exe (7 GB) y los servicios de Acer (millones de identificadores). Sin llamadas al
/// sistema: usa lo que ya trae cada lectura de la pestaña. Se prueba en tests/AppGroups.Tests.
/// </summary>
public sealed class LeakWatch
{
    public const double SpacingSeconds = 30, MinMinutes = 10; // 10 min seguidos creciendo: cargar pestañas o un juego no llega
    private const int Keep = 21; // 10 min a una muestra cada 30 s
    public const long MinGrowthBytes = 300L * 1024 * 1024;
    public const long MinGrowthHandles = 20_000;

    private readonly Dictionary<string, List<(double T, long Bytes, long Handles)>> _hist = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LeakInfo> _leaks = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _gone = new();

    public IReadOnlyDictionary<string, LeakInfo> Leaks => _leaks;

    /// <param name="now">Segundos de un reloj monótono.</param>
    public void Update(double now, IEnumerable<(string Key, long Bytes, long Handles)> items)
    {
        foreach (var (key, bytes, handles) in items)
        {
            if (!_hist.TryGetValue(key, out var h)) _hist[key] = h = new List<(double, long, long)>(Keep);
            if (h.Count > 0 && now - h[^1].T < SpacingSeconds) continue;
            h.Add((now, bytes, handles));
            if (h.Count > Keep) h.RemoveAt(0);
            var leak = Evaluate(h);
            if (leak is null) _leaks.Remove(key); else _leaks[key] = leak;
        }
        // Lo que lleva 2 min sin aparecer (cerrado, o ya no sale en la lista) se olvida.
        _gone.Clear();
        foreach (var (key, h) in _hist) if (now - h[^1].T > 120) _gone.Add(key);
        foreach (var key in _gone) { _hist.Remove(key); _leaks.Remove(key); }
    }

    /// <summary>Crece en casi todas las muestras (≥80 % de los pasos, sin bajadas grandes) durante ≥10 min y bastante.</summary>
    private static LeakInfo? Evaluate(List<(double T, long Bytes, long Handles)> h)
    {
        if (h.Count < 3) return null;
        double minutes = (h[^1].T - h[0].T) / 60;
        if (minutes < MinMinutes - .01) return null;
        long gb = Grows(h, x => x.Bytes, MinGrowthBytes, .30);
        long gh = Grows(h, x => x.Handles, MinGrowthHandles, .50);
        return gb > 0 || gh > 0 ? new LeakInfo(gb, gh, minutes) : null;
    }

    private static long Grows(List<(double T, long Bytes, long Handles)> h, Func<(double T, long Bytes, long Handles), long> v,
        long minAbs, double minRel)
    {
        long first = v(h[0]), last = v(h[^1]), growth = last - first;
        if (growth < Math.Max(minAbs, (long)(first * minRel))) return 0;
        int up = 0;
        for (int i = 1; i < h.Count; i++)
        {
            long d = v(h[i]) - v(h[i - 1]);
            if (d > 0) up++;
            else if (-d > growth / 4) return 0; // una bajada grande: se liberó, no es una fuga
        }
        return up >= .8 * (h.Count - 1) ? growth : 0;
    }
}

/// <summary>
/// Quién calienta el portátil: con la CPU o la GPU calientes, la app que más la está usando. El Administrador de tareas
/// no sabe nada de temperaturas. Con margen para que no parpadee: se enciende a 75 °C (CPU) o 70 °C (GPU) y se apaga
/// 5 °C por debajo.
/// </summary>
public sealed class HeatCulprit
{
    public const int CpuHot = 75, GpuHot = 70, Margin = 5;
    // La app tiene que llevarse un buen trozo: ≥15 % del equipo y al menos un tercio del uso total. Con 8 % salía
    // «Calentando: Ollama · CPU 9 %» con la CPU al 43 % (visto por JP el 2026-12-16): eso no es «la que calienta».
    public const double MinCpuShare = 15, MinGpuShare = 15, MinOfTotal = 1 / 3.0;
    private bool _cpuHot, _gpuHot;

    public sealed record Result(string Key, string Name, bool Gpu, double Share, double Temp);

    // La temperatura es la de la NVIDIA: lo que una app gasta en la gráfica integrada no la calienta.
    private static double? HeatGpu(AppGroup a) => a.DedicatedGpu ?? a.Gpu;

    /// <param name="cpuTotal">Uso total de CPU del equipo (%), como el Inicio; null si no se sabe.</param>
    /// <param name="gpuTotal">Uso total de la GPU (%); null si no se sabe.</param>
    public Result? Update(IReadOnlyList<AppGroup> apps, double? cpuTemp, double? gpuTemp, double? cpuTotal = null, double? gpuTotal = null)
    {
        double needCpu = Math.Max(MinCpuShare, (cpuTotal ?? 0) * MinOfTotal), needGpu = Math.Max(MinGpuShare, (gpuTotal ?? 0) * MinOfTotal);
        _cpuHot = cpuTemp is double c && (c >= CpuHot || _cpuHot && c >= CpuHot - Margin);
        _gpuHot = gpuTemp is double g && g > 0 && (g >= GpuHot || _gpuHot && g >= GpuHot - Margin);
        if (_gpuHot)
        {
            AppGroup? top = null;
            double most = 0;
            foreach (var a in apps) if (HeatGpu(a) is double v && v >= needGpu && v > most) (top, most) = (a, v);
            if (top is not null) return new Result(top.Key, top.Name, true, most, gpuTemp!.Value);
        }
        if (_cpuHot)
        {
            AppGroup? top = null;
            foreach (var a in apps) if (a.Cpu >= needCpu && (top is null || a.Cpu > top.Cpu)) top = a;
            if (top is not null) return new Result(top.Key, top.Name, false, top.Cpu, cpuTemp!.Value);
        }
        return null;
    }
}
