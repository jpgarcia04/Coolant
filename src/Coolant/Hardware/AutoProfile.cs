using System.Text.Json;
using System.Text.Json.Serialization;

namespace Coolant.Hardware;

/// <summary>Regla de perfil por app: si alguno de sus procesos está en marcha (y, si se pide, consume CPU), su perfil.</summary>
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

/// <summary>Perfil puesto por una regla: cuál, el que había antes (al que se vuelve) y si JP lo cambió a mano después.</summary>
public sealed record AutoProfileSession(string Rule, PerformanceProfile Applied, PerformanceProfile Previous, bool Overridden = false);

/// <summary>
/// Perfil automático por app, con reglas que pone JP (docs/propuestas/asesor-y-mcp.md, decisión del 2026-12-08).
/// Sin lógica de Windows ni WMI dentro (se pasan como funciones), para poder probarlo sin el portátil.
///
///   - Una regla se activa cuando alguno de sus procesos lleva <see cref="StartDelay"/> seguidos en marcha (y, si la
///     regla tiene uso mínimo, consumiendo al menos ese % de la CPU total). Se mira el proceso en marcha, no la ventana
///     en primer plano: Ollama, Docker o una compilación cargan desde segundo plano.
///   - Si coinciden varias, gana la primera de la lista.
///   - <see cref="EndDelay"/> después de que no quede ninguna regla en marcha, vuelve al perfil de antes. Si mientras
///     tanto arranca otra regla, se pasa a su perfil sin perder el "de antes".
///   - Como mucho un cambio automático cada <see cref="MinGap"/> (la vuelta al desactivar o al salir no espera).
///   - No pisa un cambio manual: si JP cambia el perfil (en Coolant o fuera, p. ej. NitroSense), la sesión queda
///     "anulada": no se vuelve a tocar el perfil hasta que se cierre la app, y al cerrarla tampoco se restaura.
///   - Antes de escribir siempre se lee el perfil actual (1 consulta). Fuera de eso no consulta el firmware.
/// La única escritura es SetProfile (SetGamingMiscSetting 0x0B), la misma de los botones, probada el 2026-12-04.
/// </summary>
public sealed class AutoProfile
{
    public static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan EndDelay = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan MinGap = TimeSpan.FromMinutes(2);

    private readonly Func<PerformanceProfile?> _getProfile;
    private readonly Func<PerformanceProfile, bool> _setProfile;
    private readonly int _cpuCount;
    private readonly Dictionary<string, DateTime> _seen = new();       // regla → desde cuándo coincide sin cortes
    private readonly Dictionary<int, TimeSpan> _lastCpu = new();      // pid → tiempo de CPU en la lectura anterior
    private DateTime? _lastTick, _goneSince, _lastChange;
    // Tras una suspensión, el firmware o el servicio de Acer pueden dejar otro perfil (visto el 2026-12-08: Rendimiento
    // puesto por la regla → Equilibrado al abrir la tapa). Eso no es un cambio manual: se vuelve a aplicar la regla.
    // Durante SleepGrace tras despertar, un perfil distinto no cuenta como manual (el servicio puede tardar en pisarlo).
    public static readonly TimeSpan SleepGrace = TimeSpan.FromSeconds(90);
    private DateTime? _graceUntil;
    private bool _reapply;
    private DateTime? _observedAt; // última lectura del perfil con la ventana abierta (para no repetirla en Tick)

    public IReadOnlyList<AppRule> Rules { get; set; } = [];
    public AutoProfileSession? Session { get; private set; }

    /// <summary>Uso de CPU (% de la máquina) de cada regla con uso mínimo, de la última lectura. Para el registro.</summary>
    public IReadOnlyDictionary<string, double> LastCpu => _cpuByRule;
    private readonly Dictionary<string, double> _cpuByRule = new();

    public AutoProfile(Func<PerformanceProfile?> getProfile, Func<PerformanceProfile, bool> setProfile, int cpuCount)
    {
        _getProfile = getProfile;
        _setProfile = setProfile;
        _cpuCount = Math.Max(1, cpuCount);
    }

    /// <summary>Qué pasó en una lectura, para el registro y el aviso.</summary>
    public sealed record Event(string Message, bool Warning = false);

    /// <summary>Retoma una sesión guardada (Coolant se cerró o se colgó con un perfil puesto por una regla).</summary>
    public void Resume(AutoProfileSession session) => Session = session;

    /// <summary>
    /// Suspensión, NitroSense abierto: se olvidan los tiempos (el hueco no cuenta como "seguido") pero se conserva la
    /// sesión, para volver al perfil de antes cuando toque.
    /// </summary>
    public void Pause()
    {
        _seen.Clear();
        _lastCpu.Clear();
        _cpuByRule.Clear();
        _lastTick = null;
        _goneSince = null;
    }

    /// <summary>
    /// Vuelta de la suspensión: el próximo perfil distinto que se lea no cuenta como cambio manual, y si la regla sigue
    /// en marcha se vuelve a aplicar (sin esperar los 2 min entre cambios).
    /// </summary>
    public void ResumedFromSleep(DateTime now)
    {
        Pause();
        _graceUntil = Session is { Overridden: false } ? now + SleepGrace : null;
    }

    private bool InGrace(DateTime now)
    {
        if (_graceUntil is DateTime g && now < g) return true;
        _graceUntil = null;
        return false;
    }

    /// <summary>Tras la suspensión: si el perfil ya no es el de la regla, se apunta como el actual para volver a aplicarla.</summary>
    private Event? AfterSleep(PerformanceProfile current)
    {
        if (Session is not { Overridden: false } s || current == s.Applied) return null;
        Session = s with { Applied = current };
        _reapply = true;
        return new Event($"tras la suspensión el perfil volvió a {current} (no fue a mano); vuelvo a aplicar {s.Rule} si sigue en marcha");
    }

    /// <summary>JP cambió el perfil a mano desde Coolant.</summary>
    public Event? ManualChange(PerformanceProfile profile)
    {
        if (Session is not { Overridden: false } s || profile == s.Applied) return null;
        Session = s with { Overridden = true };
        return new Event($"perfil cambiado a mano durante {s.Rule}: no lo toco hasta que se cierre");
    }

    /// <summary>Perfil leído en una lectura normal (ventana abierta): si no es el que puso la regla, alguien lo cambió.</summary>
    public Event? Observe(PerformanceProfile? profile, DateTime now)
    {
        if (profile is not PerformanceProfile p) return null;
        _observedAt = now;
        if (InGrace(now)) return AfterSleep(p);
        if (Session is not { Overridden: false } s || p == s.Applied) return null;
        Session = s with { Overridden = true };
        return new Event($"el perfil cambió fuera de la regla {s.Rule} (ahora {p}): no lo toco hasta que se cierre");
    }

    /// <summary>
    /// Desactivar la función o salir de Coolant: vuelve ya al perfil de antes (si la regla lo había cambiado y nadie lo
    /// tocó después). Es la reversión.
    /// </summary>
    public Event? Stop(string why)
    {
        var s = Session;
        Pause();
        if (s is null) return null;
        Session = null;
        return Restore(s, why);
    }

    /// <param name="processes">Procesos en marcha: nombre normalizado → pids.</param>
    /// <param name="cpuTime">Tiempo de CPU acumulado de un pid (null si no se puede leer). Solo se pide para las reglas con uso mínimo.</param>
    public Event? Tick(IReadOnlyDictionary<string, List<int>> processes, Func<int, TimeSpan?> cpuTime, DateTime now)
    {
        double elapsed = _lastTick is DateTime last ? (now - last).TotalSeconds : 0;
        _lastTick = now;
        var cpuNow = new Dictionary<int, TimeSpan>();
        _cpuByRule.Clear();

        AppRule? candidate = null;
        bool anyRunning = false;
        foreach (var rule in Rules)
        {
            bool match = IsRunning(rule, processes, cpuTime, cpuNow, elapsed, out bool present);
            anyRunning |= present && match;
            if (!match) { _seen.Remove(rule.Name); continue; }
            if (!_seen.TryGetValue(rule.Name, out var since)) _seen[rule.Name] = since = now;
            if (candidate is null && now - since >= StartDelay) candidate = rule;
        }
        _lastCpu.Clear();
        foreach (var kv in cpuNow) _lastCpu[kv.Key] = kv.Value;

        bool canChange = _lastChange is not DateTime lc || now - lc >= MinGap;

        if (candidate is not null)
        {
            _goneSince = null;
            Event? sleepEvent = null;
            if (InGrace(now) && Session is { Overridden: false } ss && ss.Applied == candidate.Profile
                && (_observedAt is not DateTime oa || now - oa > TimeSpan.FromSeconds(15)))
            {
                // Con la ventana cerrada no se lee el perfil en cada lectura: se lee una vez aquí.
                PerformanceProfile? now0;
                try { now0 = _getProfile(); }
                catch (Exception) { now0 = null; }
                if (now0 is PerformanceProfile cur) sleepEvent = AfterSleep(cur);
            }
            if (Session is { } s && (s.Overridden || s.Applied == candidate.Profile))
            {
                if (s.Rule != candidate.Name) Session = s with { Rule = candidate.Name };
                return sleepEvent;
            }
            if (!canChange && !_reapply) return sleepEvent;
            _reapply = false;
            var applied = Apply(candidate, now);
            return sleepEvent is null ? applied : applied is null ? sleepEvent : applied with { Message = sleepEvent.Message + "; " + applied.Message };
        }

        if (Session is null) return null;
        if (anyRunning) { _goneSince = null; return null; } // otra regla arrancando: esperar a que cumpla sus 20 s
        _goneSince ??= now;
        if (now - _goneSince < EndDelay || !canChange) return null;
        var ended = Session;
        Session = null;
        _goneSince = null;
        var ev = Restore(ended, $"{ended.Rule} cerrado", ignoreMismatch: InGrace(now));
        if (ev is { Warning: false } && !ended.Overridden && ended.Previous != ended.Applied) _lastChange = now;
        return ev;
    }

    private bool IsRunning(AppRule rule, IReadOnlyDictionary<string, List<int>> processes, Func<int, TimeSpan?> cpuTime,
        Dictionary<int, TimeSpan> cpuNow, double elapsed, out bool present)
    {
        present = false;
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
        // Primera lectura (sin anterior con la que comparar): aún no se sabe el uso, no cuenta.
        if (elapsed <= 0) return false;
        double pct = cpuSeconds / (elapsed * _cpuCount) * 100;
        _cpuByRule[rule.Name] = pct;
        return pct >= rule.MinCpuPercent;
    }

    private Event? Apply(AppRule rule, DateTime now)
    {
        var current = _getProfile();
        if (current is null)
        {
            _lastChange = now; // reintentar dentro de MinGap, sin insistir en cada lectura
            return new Event($"perfil auto: no se pudo leer el perfil actual; no aplico {rule.Name}", Warning: true);
        }
        if (Session is { } s && current != s.Applied)
        {
            // Lo cambió alguien entre medias (fuera de Coolant): se respeta.
            Session = s with { Overridden = true, Rule = rule.Name };
            return new Event($"perfil auto: el perfil cambió a mano ({current}); no aplico {rule.Name}");
        }
        var previous = Session?.Previous ?? current.Value;
        if (current == rule.Profile)
        {
            Session = new AutoProfileSession(rule.Name, rule.Profile, previous);
            return null; // ya estaba en ese perfil: nada que escribir
        }
        _lastChange = now;
        bool ok;
        try { ok = _setProfile(rule.Profile); }
        catch (Exception) { ok = false; }
        if (!ok) return new Event($"perfil auto: el firmware rechazó {rule.Profile} para {rule.Name}", Warning: true);
        Session = new AutoProfileSession(rule.Name, rule.Profile, previous);
        return new Event($"perfil auto: {rule.Name} en marcha → {rule.Profile} (antes {previous})");
    }

    /// <param name="ignoreMismatch">Recién despertado: el perfil pudo cambiarlo el firmware, no JP; se vuelve igual al de antes.</param>
    private Event? Restore(AutoProfileSession s, string why, bool ignoreMismatch = false)
    {
        if (s.Overridden) return new Event($"perfil auto: {why}; el perfil se cambió a mano, lo dejo como está");
        if (s.Previous == s.Applied && !ignoreMismatch) return null;
        PerformanceProfile? current;
        try { current = _getProfile(); }
        catch (Exception) { current = null; }
        if (current is null) return new Event($"perfil auto: {why}; no se pudo leer el perfil, no lo toco", Warning: true);
        if (current == s.Previous) return null;
        if (current != s.Applied && !ignoreMismatch) return new Event($"perfil auto: {why}; el perfil ya no es {s.Applied} (es {current}), lo dejo");
        bool ok;
        try { ok = _setProfile(s.Previous); }
        catch (Exception) { ok = false; }
        return ok
            ? new Event($"perfil auto: {why} → vuelve {s.Previous}")
            : new Event($"perfil auto: {why}; el firmware rechazó volver a {s.Previous}", Warning: true);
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
          // Perfil automático por app. Se activa en la ventana (módulo Perfil, "Por app") o en el menú del icono.
          // Cuando alguno de los procesos de una regla lleva 20 s en marcha, Coolant pone su perfil; 60 s después de
          // que se cierre, vuelve al de antes. Si cambias el perfil a mano mientras tanto, Coolant no lo toca más
          // hasta que se cierre la app. Si coinciden varias reglas, gana la primera.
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
        catch (JsonException ex) { return ([], $"perfiles-por-app.json no es válido (línea {ex.LineNumber + 1}); el perfil por app queda sin reglas"); }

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
            if (err is not null) return ([], $"perfiles-por-app.json: la regla \"{name}\" {err}; el perfil por app queda sin reglas");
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
