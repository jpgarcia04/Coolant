using System.Text.Json;
using System.Text.Json.Serialization;

namespace Coolant.Hardware;

/// <summary>Regla de perfil por app: si alguno de sus procesos está en marcha (y, si se pide, consume CPU), se sugiere su perfil.</summary>
public sealed record AppRule(string Name, IReadOnlyList<string> Processes, PerformanceProfile Profile, double MinCpuPercent)
{
    /// <summary>¿Coincide este nombre de proceso (en minúsculas, sin .exe)? "*" al final = empieza por.</summary>
    public bool Matches(string process)
    {
        foreach (var p in Processes)
        {
            if (p.EndsWith('*') ? process.StartsWith(p[..^1], StringComparison.Ordinal) : process == p) return true;
        }
        return false;
    }

    /// <summary>Nombre de proceso normalizado: minúsculas y sin ".exe" (como Process.ProcessName).</summary>
    public static string Normalize(string name)
    {
        name = name.Trim().ToLowerInvariant();
        return name.EndsWith(".exe", StringComparison.Ordinal) ? name[..^4] : name;
    }
}

/// <summary>Perfil que Coolant sugiere y por qué. Kind agrupa las sugerencias para poder descartarlas un rato.</summary>
public sealed record ProfileSuggestion(PerformanceProfile Profile, string Kind, string Reason);

/// <summary>
/// Sugerencias de perfil (decisión del 2026-12-08: Coolant no cambia el perfil solo, solo sugiere, de forma discreta).
/// Sin WMI ni Windows dentro, para probarlo sin el portátil. No consulta el firmware: usa lo que Coolant ya lee
/// (uso de CPU de Windows, temperatura de la GPU, batería de Windows y el perfil que lee con la ventana abierta).
///
/// Por orden de prioridad:
///   1. Regla del usuario: un proceso de una regla lleva <see cref="StartDelay"/> en marcha (con su uso mínimo, si lo tiene)
///      y el perfil es otro → el de la regla.
///   2. Batería bajando rápido: sin cargador, la carga baja al menos <see cref="DrainPerHour"/> % por hora medida en
///      <see cref="DrainWindow"/>, y no se está en Eco → Eco.
///   3. Carga baja en Rendimiento: CPU media por debajo de <see cref="LowCpu"/> % durante <see cref="LowWindow"/> y la
///      GPU en reposo o fría (máx. por debajo de <see cref="LowGpuTemp"/> °C) → Equilibrado. No si hay una regla de
///      Rendimiento en marcha.
/// Si el usuario cambia el perfil a mano, no se sugiere nada durante <see cref="ManualQuiet"/>. Descartar una sugerencia la
/// esconde <see cref="DismissFor"/> (la misma: mismo tipo y perfil).
/// </summary>
public sealed class ProfileAdvisor
{
    public static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan LowWindow = TimeSpan.FromMinutes(5);
    public const double LowCpu = 15;
    public const int LowGpuTemp = 55;
    // Con la sugerencia ya a la vista hace falta pasar de aquí para quitarla: sin margen, con la CPU rondando el 15 %
    // aparecía y desaparecía cada pocos segundos (visto en el portátil de JP el 2026-12-22).
    public const double LowCpuKeep = 18;
    public const int LowGpuTempKeep = 58;
    public static readonly TimeSpan DrainWindow = TimeSpan.FromMinutes(10);
    public const double DrainPerHour = 20;
    public static readonly TimeSpan ManualQuiet = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan DismissFor = TimeSpan.FromMinutes(30);

    private readonly int _cpuCount;
    private readonly Dictionary<string, DateTime> _seen = new();             // regla → desde cuándo coincide sin cortes
    private readonly Dictionary<int, TimeSpan> _lastCpu = new();            // pid → tiempo de CPU en la lectura anterior
    private readonly Queue<(DateTime T, double Cpu, int? Gpu)> _load = new(); // uso de CPU y temperatura de GPU
    private readonly Queue<(DateTime T, int Pct)> _battery = new();          // % de batería, solo sin cargador
    private readonly Dictionary<(string, PerformanceProfile), DateTime> _dismissed = new();
    private DateTime? _lastTick, _manualAt;
    private AppRule? _activeRule;
    private bool _lowLoad; // la carga baja ya se cumplía en la lectura anterior

    public IReadOnlyList<AppRule> Rules { get; set; } = [];

    public ProfileAdvisor(int cpuCount) => _cpuCount = Math.Max(1, cpuCount);

    /// <summary>Suspensión o NitroSense abierto: se olvida lo medido (el hueco no cuenta).</summary>
    public void Pause()
    {
        _seen.Clear();
        _lastCpu.Clear();
        _load.Clear();
        _battery.Clear();
        _lowLoad = false;
        _lastTick = null;
        _activeRule = null;
    }

    /// <summary>El usuario cambió el perfil a mano (botón de Coolant, o aplicando una sugerencia).</summary>
    public void ManualChange(DateTime now) => _manualAt = now;

    public void Dismiss(ProfileSuggestion s, DateTime now) => _dismissed[(s.Kind, s.Profile)] = now + DismissFor;

    /// <summary>Procesos de una lectura (cada 2 s con la ventana abierta, cada 10 s cerrada).</summary>
    /// <param name="processes">Procesos en marcha: nombre normalizado → pids.</param>
    /// <param name="cpuTime">Tiempo de CPU acumulado de un pid (null si no se puede leer). Solo para reglas con uso mínimo.</param>
    public void SampleProcesses(DateTime now, IReadOnlyDictionary<string, List<int>> processes, Func<int, TimeSpan?> cpuTime)
    {
        double elapsed = _lastTick is DateTime last ? (now - last).TotalSeconds : 0;
        _lastTick = now;

        var cpuNow = new Dictionary<int, TimeSpan>();
        _activeRule = null;
        foreach (var rule in Rules)
        {
            if (!IsRunning(rule, processes, cpuTime, cpuNow, elapsed)) { _seen.Remove(rule.Name); continue; }
            if (!_seen.TryGetValue(rule.Name, out var since)) _seen[rule.Name] = since = now;
            if (_activeRule is null && now - since >= StartDelay) _activeRule = rule;
        }
        _lastCpu.Clear();
        foreach (var kv in cpuNow) _lastCpu[kv.Key] = kv.Value;
    }

    /// <summary>Carga de una lectura.</summary>
    /// <param name="cpuLoad">Uso total de CPU de Windows en %, o null.</param>
    /// <param name="gpuTemp">Temperatura de la GPU (0 = NVIDIA apagada), o null.</param>
    /// <param name="batteryPct">% de batería sin cargador; null si está enchufado o no hay batería.</param>
    public void SampleLoad(DateTime now, double? cpuLoad, int? gpuTemp, int? batteryPct)
    {
        if (cpuLoad is double c) _load.Enqueue((now, c, gpuTemp));
        while (_load.Count > 0 && now - _load.Peek().T > LowWindow) _load.Dequeue();

        if (batteryPct is int b) _battery.Enqueue((now, b));
        else _battery.Clear(); // enchufado: se empieza de cero al desenchufar
        while (_battery.Count > 1 && now - _battery.Peek().T > DrainWindow + TimeSpan.FromMinutes(5)) _battery.Dequeue();
    }

    /// <summary>Qué sugerir ahora con el perfil actual (null si no se sabe el perfil o no hay nada que sugerir).</summary>
    public ProfileSuggestion? Suggest(DateTime now, PerformanceProfile? current)
    {
        if (current is not PerformanceProfile cur) return null;
        if (cur != PerformanceProfile.Performance) _lowLoad = false;
        if (_manualAt is DateTime m && now - m < ManualQuiet) return null;
        foreach (var k in _dismissed.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList()) _dismissed.Remove(k);

        ProfileSuggestion? s = null;
        if (_activeRule is { } rule)
        {
            // Con una regla en marcha solo cuenta la regla: no se sugiere bajar mientras juegas.
            if (rule.Profile != cur) s = new(rule.Profile, "regla:" + rule.Name, $"{rule.Name} abierto");
        }
        else if (cur != PerformanceProfile.Eco && DrainRate(now) is double rate && rate >= DrainPerHour)
            s = new(PerformanceProfile.Eco, "bateria", $"batería bajando {rate:F0} %/h");
        else if (cur == PerformanceProfile.Performance && LowLoad(now) is double avg)
            s = new(PerformanceProfile.Balanced, "carga", $"carga baja ({avg:F0} % de CPU en {LowWindow.TotalMinutes:F0} min)");

        return s is not null && !_dismissed.ContainsKey((s.Kind, s.Profile)) ? s : null;
    }

    /// <summary>% por hora que baja la batería, si hay al menos DrainWindow de muestras sin cargador.</summary>
    private double? DrainRate(DateTime now)
    {
        if (_battery.Count < 2) return null;
        var first = _battery.Peek();
        var lastB = _battery.Last();
        double hours = (lastB.T - first.T).TotalHours;
        if (lastB.T - first.T < DrainWindow || hours <= 0) return null;
        return (first.Pct - lastB.Pct) / hours;
    }

    /// <summary>CPU media si la carga fue baja todo LowWindow (con muestras que lo cubran), o null.</summary>
    private double? LowLoad(DateTime now)
    {
        if (_load.Count < 3 || now - _load.Peek().T < LowWindow - TimeSpan.FromSeconds(15))
        {
            _lowLoad = false;
            return null;
        }
        double avg = _load.Average(l => l.Cpu);
        int gpuMax = _load.Max(l => l.Gpu ?? 0);
        _lowLoad = avg < (_lowLoad ? LowCpuKeep : LowCpu) && gpuMax < (_lowLoad ? LowGpuTempKeep : LowGpuTemp);
        return _lowLoad ? avg : null;
    }

    private bool IsRunning(AppRule rule, IReadOnlyDictionary<string, List<int>> processes, Func<int, TimeSpan?> cpuTime,
        Dictionary<int, TimeSpan> cpuNow, double elapsed)
    {
        bool present = false;
        double cpuSeconds = 0;
        foreach (var (name, pids) in processes)
        {
            if (!rule.Matches(name)) continue;
            present = true;
            if (rule.MinCpuPercent <= 0) return true;
            foreach (int pid in pids)
            {
                if (!cpuNow.TryGetValue(pid, out var t))
                {
                    if (cpuTime(pid) is not TimeSpan read) continue;
                    cpuNow[pid] = t = read;
                }
                if (_lastCpu.TryGetValue(pid, out var before) && t >= before) cpuSeconds += (t - before).TotalSeconds;
            }
        }
        if (!present || rule.MinCpuPercent <= 0) return present;
        if (elapsed <= 0) return false; // primera lectura: aún no se sabe el uso
        return cpuSeconds / (elapsed * _cpuCount) * 100 >= rule.MinCpuPercent;
    }
}

/// <summary>
/// Reglas en %LOCALAPPDATA%\Coolant\perfiles-por-app.json, editable a mano (se recarga solo al guardarlo).
/// Formato: { "reglas": [ { "nombre": "EA FC", "procesos": ["FC26.exe"], "perfil": "Rendimiento", "usoMinimo": 0 } ] }
/// </summary>
public static class AppRuleStore
{
    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Coolant", "perfiles-por-app.json");

    private const string Template = """
        {
          // Sugerencias de perfil por app. Coolant NUNCA cambia el perfil solo: cuando alguno de los procesos de una
          // regla lleva 20 s en marcha y el perfil es otro, sugiere el de la regla en el módulo Perfil de la ventana
          // (lo aplicas tú con un clic). Si coinciden varias reglas, gana la primera.
          //
          //   procesos:  nombre del .exe, con o sin ".exe" (míralo en el Administrador de tareas, pestaña Detalles).
          //              Un "*" al final significa "empieza por" (p. ej. "FC2*" vale para FC25, FC26...).
          //   perfil:    Eco, Silencioso, Equilibrado o Rendimiento.
          //   usoMinimo: opcional, % de la CPU total (todos los núcleos) que tienen que gastar esos procesos para
          //              contar. Úsalo con programas que se quedan abiertos sin hacer nada (Ollama, Docker, Java):
          //              con 0, basta con que estén abiertos.
          //
          // Al guardar este archivo, Coolant lo vuelve a leer solo.
          "reglas": [
            { "nombre": "EA FC", "procesos": ["FC2*"], "perfil": "Rendimiento" }
            // , { "nombre": "Compilar", "procesos": ["java", "javac", "gradle*", "dotnet", "MSBuild"], "perfil": "Rendimiento", "usoMinimo": 25 }
          ]
        }

        """;

    private static readonly JsonSerializerOptions Json = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    private sealed class FileModel
    {
        [JsonPropertyName("reglas")] public List<RuleModel>? Rules { get; set; }
    }

    private sealed class RuleModel
    {
        [JsonPropertyName("nombre")] public string? Name { get; set; }
        [JsonPropertyName("procesos")] public List<string>? Processes { get; set; }
        [JsonPropertyName("perfil")] public string? Profile { get; set; }
        [JsonPropertyName("usoMinimo")] public double MinCpu { get; set; }
    }

    /// <summary>Crea el archivo con la plantilla si no existe. Devuelve un error para mostrar, o null.</summary>
    public static string? EnsureExists()
    {
        try
        {
            if (File.Exists(FilePath)) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, Template.Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
    }

    /// <summary>Lee las reglas. Si el archivo está mal, ninguna regla y un mensaje (no se aplica nada a medias).</summary>
    public static (IReadOnlyList<AppRule> Rules, string? Error) Load(byte supportedProfiles)
    {
        try
        {
            if (!File.Exists(FilePath)) return ([], null);
            return Parse(File.ReadAllText(FilePath), supportedProfiles);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ([], $"perfiles-por-app.json no se pudo leer ({ex.Message})");
        }
    }

    public static (IReadOnlyList<AppRule> Rules, string? Error) Parse(string json, byte supportedProfiles)
    {
        FileModel? file;
        try { file = JsonSerializer.Deserialize<FileModel>(json, Json); }
        catch (JsonException ex) { return ([], $"perfiles-por-app.json no es válido (línea {ex.LineNumber + 1}); las sugerencias por app quedan sin reglas"); }

        var rules = new List<AppRule>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int i = 0;
        foreach (var r in file?.Rules ?? [])
        {
            i++;
            string name = string.IsNullOrWhiteSpace(r.Name) ? $"Regla {i}" : r.Name.Trim();
            var procs = (r.Processes ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(AppRule.Normalize)
                .Where(p => p is not ("" or "*")).Distinct().ToList();
            string? err = null;
            if (procs.Count == 0) err = "no tiene procesos";
            else if (ParseProfile(r.Profile) is not PerformanceProfile p) err = $"perfil \"{r.Profile}\" desconocido (Eco, Silencioso, Equilibrado o Rendimiento)";
            else if ((supportedProfiles & (1 << (int)p)) == 0) err = $"este portátil no tiene el perfil {r.Profile}";
            else if (r.MinCpu is < 0 or > 100) err = "usoMinimo tiene que estar entre 0 y 100";
            else if (!names.Add(name)) err = "nombre repetido";
            if (err is not null) return ([], $"perfiles-por-app.json: la regla \"{name}\" {err}; las sugerencias por app quedan sin reglas");
            rules.Add(new AppRule(name, procs, ParseProfile(r.Profile)!.Value, r.MinCpu));
        }
        return (rules, null);
    }

    private static PerformanceProfile? ParseProfile(string? s) => s?.Trim().ToLowerInvariant() switch
    {
        "eco" => PerformanceProfile.Eco,
        "silencioso" or "quiet" => PerformanceProfile.Quiet,
        "equilibrado" or "balanced" => PerformanceProfile.Balanced,
        "rendimiento" or "performance" => PerformanceProfile.Performance,
        "turbo" => PerformanceProfile.Turbo,
        _ => null,
    };
}
