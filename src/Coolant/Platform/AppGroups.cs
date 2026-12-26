namespace Coolant.Platform;

/// <summary>Un proceso tal como lo da Windows en una muestra (Platform/ProcessTable.cs). Sin abrir el proceso.</summary>
/// <param name="Name">Nombre de la imagen, como "brave.exe".</param>
/// <param name="CreateTime">Hora de creación (100 ns): con el pid identifica el proceso aunque Windows reutilice el pid.</param>
/// <param name="CpuTime">Tiempo de CPU acumulado, usuario + núcleo (100 ns).</param>
/// <param name="PrivateBytes">Conjunto de trabajo privado: la columna «Memoria» del Administrador de tareas.</param>
/// <param name="Handles">Identificadores abiertos (para ver fugas, como la de los servicios de Acer del 2026-12-08).</param>
public readonly record struct ProcSample(int Pid, int ParentPid, string Name, int Session, long CreateTime, long CpuTime,
    long PrivateBytes, int Handles = 0);

/// <summary>Una fila de la pestaña Procesos: una app con todos sus procesos sumados, como «Claude (13)».</summary>
public sealed record AppGroup(string Key, string Name, int Count, double Cpu, long PrivateBytes, double? Gpu, bool HasWindow,
    long Handles = 0, string? Path = null, double? DedicatedGpu = null);

/// <summary>Un proceso vigilado aunque esté escondido (servicios de Acer, wlanext.exe): ya tuvieron fugas en este portátil.</summary>
public sealed record WatchedProc(string Name, long PrivateBytes, long Handles, int Count);

/// <summary>Resultado de una muestra: las apps (ordenadas por el criterio pedido) y lo que se escondió por ser del sistema.</summary>
public sealed record AppSnapshot(IReadOnlyList<AppGroup> Apps, double HiddenCpu, long HiddenBytes, int HiddenCount, bool CpuReady,
    IReadOnlyList<WatchedProc>? Watched = null);

public enum AppSort { Cpu, Memory, Gpu }

/// <summary>
/// Agrupa los procesos por app y esconde los de Windows, para la pestaña Procesos. Sin llamadas al sistema: recibe la
/// muestra y unas funciones para lo que sí las necesita (ventanas, ruta del ejecutable), así que se prueba sin Windows
/// (tests/AppGroups.Tests).
///
/// Cifras, como el Administrador de tareas:
///   - CPU: tiempo de CPU del proceso entre dos muestras / (tiempo transcurrido × procesadores lógicos).
///   - Memoria: conjunto de trabajo privado.
///   - GPU: el motor más ocupado del proceso (de los mismos contadores que ya lee <see cref="SystemStats"/>).
///   La app suma sus procesos.
///
/// Agrupar: cada proceso sube por sus padres hasta uno con ventana visible (la app: Brave, Claude, un juego) o hasta
/// que el padre sea del escritorio o una consola (explorer, svchost, cmd, powershell...). Así los procesos de ayuda
/// cuentan para su app (los renderizadores de Brave, el language_server de Antigravity), un juego lanzado desde Steam es
/// su propia fila (tiene ventana) y un servidor lanzado desde una terminal también. Las raíces con el mismo ejecutable
/// se juntan en una fila.
///
/// Esconder: los servicios (sesión 0: Defender, Windows Update, TiWorker, Secure System...), una lista de procesos del
/// escritorio de Windows (dwm, ctfmon, SearchHost...) y lo que esté en la carpeta de Windows y no tenga ventana. Lo
/// demás sin ventana (en segundo plano, como Ollama o un servidor de desarrollo) solo sale si consume de verdad.
/// </summary>
public sealed class AppGrouper
{
    // Del escritorio de Windows: nunca son "una app que estás usando", aunque tengan ventana.
    private static readonly HashSet<string> HiddenNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "secure system", "registry", "memory compression", "idle", "dwm.exe", "csrss.exe", "winlogon.exe",
        "fontdrvhost.exe", "sihost.exe", "taskhostw.exe", "ctfmon.exe", "runtimebroker.exe", "dllhost.exe",
        "conhost.exe", "smartscreen.exe", "applicationframehost.exe", "searchhost.exe", "searchindexer.exe",
        "searchprotocolhost.exe", "searchfilterhost.exe", "startmenuexperiencehost.exe", "shellexperiencehost.exe",
        "shellhost.exe", "textinputhost.exe", "lockapp.exe", "widgets.exe", "widgetservice.exe",
        "securityhealthsystray.exe", "backgroundtaskhost.exe", "systemsettingsbroker.exe", "useroobebroker.exe",
        "crossdeviceresume.exe", "crossdeviceservice.exe", "wmiprvse.exe", "audiodg.exe", "svchost.exe",
        "userinit.exe", "wininit.exe", "services.exe", "lsass.exe", "smss.exe", "msmpeng.exe", "nissrv.exe",
        "mpdefendercoreservice.exe", "tiworker.exe", "trustedinstaller.exe", "musnotifyicon.exe", "gamebarpresencewriter.exe",
    };

    // No se sube por encima de estos: lo que lanzan es otra app (o un servidor, si es una consola).
    private static readonly HashSet<string> StopParents = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "svchost.exe", "services.exe", "wininit.exe", "winlogon.exe", "userinit.exe", "smss.exe",
        "csrss.exe", "sihost.exe", "taskhostw.exe", "runtimebroker.exe", "dllhost.exe", "cmd.exe", "powershell.exe",
        "pwsh.exe", "windowsterminal.exe", "openconsole.exe", "conhost.exe", "wsl.exe", "wslhost.exe", "bash.exe",
    };

    /// <summary>Sin ventana, sale si pasa de esto (y se esconde al bajar de <see cref="BackgroundHideCpu"/> y la mitad de RAM).</summary>
    public const double BackgroundShowCpu = 2;
    public const double BackgroundHideCpu = .5;
    public const long BackgroundShowBytes = 200L * 1024 * 1024;

    private readonly int _cpuCount;
    private readonly string _windowsDir;
    private Dictionary<(int, long), long> _prevCpu = new(), _nextCpu = new();
    private long _prevWall = -1;
    private readonly HashSet<string> _backgroundShown = new(StringComparer.OrdinalIgnoreCase);

    // Reutilizados entre muestras (sin basura cada 2 s).
    private readonly Dictionary<int, int> _index = new();
    private readonly List<int> _root = new();
    private readonly List<int> _chain = new();
    private readonly Dictionary<string, Acc> _groups = new(StringComparer.OrdinalIgnoreCase);

    private sealed class Acc
    {
        public string RootName = "";
        public int RootPid, WindowPid;
        public long RootCreate;
        public int Count;
        public double Cpu, Gpu, DedicatedGpu;
        public bool AnyGpu, HasWindow;
        public long Bytes, Handles;
    }

    /// <param name="windowsDir">Carpeta de Windows, como "C:\Windows".</param>
    public AppGrouper(int cpuCount, string windowsDir)
    {
        _cpuCount = Math.Max(1, cpuCount);
        _windowsDir = windowsDir.TrimEnd('\\') + "\\";
    }

    /// <param name="wall">Reloj monótono en unidades de 100 ns (para el tiempo entre muestras).</param>
    /// <param name="hasWindow">¿El proceso tiene una ventana de app visible?</param>
    /// <param name="path">Ruta del ejecutable (null si no se pudo leer). Solo se pide para las raíces que pueden salir.</param>
    /// <param name="displayName">Nombre para enseñar: (ruta del ejecutable, pid con ventana o 0) → descripción del ejecutable o,
    /// si es genérica («Electron»), el título de su ventana; null = el nombre del archivo.</param>
    /// <param name="gpuByPid">% de GPU por proceso, si lo hay (su motor más ocupado, de cualquier GPU).</param>
    /// <param name="dedicatedGpuByPid">Lo mismo, solo de la GPU que mide la temperatura (la NVIDIA), para saber quién la calienta.</param>
    public AppSnapshot Update(IReadOnlyList<ProcSample> procs, long wall, Func<int, bool> hasWindow,
        Func<ProcSample, string?> path, Func<string, int, string?> displayName, IReadOnlyDictionary<int, double>? gpuByPid,
        AppSort sort, int max, IReadOnlyDictionary<int, double>? dedicatedGpuByPid = null)
    {
        double elapsed = _prevWall < 0 ? 0 : wall - _prevWall;
        bool cpuReady = elapsed > 0;
        _prevWall = wall;

        _index.Clear();
        for (int i = 0; i < procs.Count; i++) _index[procs[i].Pid] = i;
        _root.Clear();
        for (int i = 0; i < procs.Count; i++) _root.Add(-2); // -2 = sin calcular
        var windows = new bool[procs.Count];
        for (int i = 0; i < procs.Count; i++) windows[i] = procs[i].Session != 0 && hasWindow(procs[i].Pid);

        _nextCpu.Clear();
        _groups.Clear();
        _watched.Clear();
        double hiddenCpu = 0;
        long hiddenBytes = 0;
        int hiddenCount = 0;
        for (int i = 0; i < procs.Count; i++)
        {
            var p = procs[i];
            if (p.Pid == 0) continue; // «Proceso inactivo del sistema»: su tiempo de CPU es el tiempo libre, no consumo
            _nextCpu[(p.Pid, p.CreateTime)] = p.CpuTime;
            if (IsWatched(p.Name))
            {
                _watched.TryGetValue(p.Name, out var w);
                _watched[p.Name] = (w.Bytes + p.PrivateBytes, w.Handles + p.Handles, w.Count + 1);
            }
            double cpu = 0;
            if (cpuReady && _prevCpu.TryGetValue((p.Pid, p.CreateTime), out long before) && p.CpuTime >= before)
                cpu = 100.0 * (p.CpuTime - before) / (elapsed * _cpuCount);

            if (p.Pid == 4 || p.Session == 0 || HiddenNames.Contains(p.Name) && Root(procs, windows, i) == i)
            {
                hiddenCpu += cpu; hiddenBytes += p.PrivateBytes; hiddenCount++;
                continue;
            }
            var r = procs[Root(procs, windows, i)];
            string key = r.Name;
            if (!_groups.TryGetValue(key, out var g)) _groups[key] = g = new Acc { RootName = r.Name, RootPid = r.Pid, RootCreate = r.CreateTime };
            g.Count++;
            g.Cpu += cpu;
            g.Bytes += p.PrivateBytes;
            g.Handles += p.Handles;
            if (windows[i] && !g.HasWindow) { g.HasWindow = true; g.WindowPid = p.Pid; }
            if (gpuByPid is not null && gpuByPid.TryGetValue(p.Pid, out double gpu)) { g.Gpu += gpu; g.AnyGpu = true; }
            if (dedicatedGpuByPid is not null) g.DedicatedGpu += dedicatedGpuByPid.GetValueOrDefault(p.Pid);
        }
        (_prevCpu, _nextCpu) = (_nextCpu, _prevCpu);

        var apps = new List<AppGroup>();
        foreach (var (key, g) in _groups)
        {
            var root = new ProcSample(g.RootPid, 0, g.RootName, 1, g.RootCreate, 0, 0);
            string? exe = path(root);
            bool inWindows = exe is not null && (exe.StartsWith(_windowsDir, StringComparison.OrdinalIgnoreCase));
            bool systemApps = exe is not null && exe.Contains(@"\SystemApps\", StringComparison.OrdinalIgnoreCase);
            bool show;
            if (systemApps || inWindows && !g.HasWindow) show = false;
            else if (g.HasWindow) show = true;
            else
            {
                // En segundo plano: con histéresis, para que no aparezca y desaparezca cada 2 s.
                bool was = _backgroundShown.Contains(key);
                show = was
                    ? !cpuReady || g.Cpu >= BackgroundHideCpu || g.Bytes >= BackgroundShowBytes / 2
                    : g.Cpu >= BackgroundShowCpu || g.Bytes >= BackgroundShowBytes;
            }
            if (!g.HasWindow && !(systemApps || inWindows))
            {
                if (show) _backgroundShown.Add(key); else _backgroundShown.Remove(key);
            }
            if (!show)
            {
                hiddenCpu += g.Cpu; hiddenBytes += g.Bytes; hiddenCount += g.Count;
                continue;
            }
            string name = (exe is null ? null : displayName(exe, g.WindowPid)) is { Length: > 0 } d ? d : Pretty(g.RootName);
            apps.Add(new AppGroup(key, name, g.Count, g.Cpu, g.Bytes, g.AnyGpu ? Math.Min(100, g.Gpu) : null, g.HasWindow, g.Handles, exe,
                dedicatedGpuByPid is null ? null : Math.Min(100, g.DedicatedGpu)));
        }
        // Los que ya no existen dejan de contar como "mostrados".
        _backgroundShown.RemoveWhere(k => !_groups.ContainsKey(k));

        Comparison<AppGroup> by = sort switch
        {
            AppSort.Cpu => (a, b) => b.Cpu.CompareTo(a.Cpu) is var c && c != 0 ? c : b.PrivateBytes.CompareTo(a.PrivateBytes),
            AppSort.Gpu => (a, b) => (b.Gpu ?? -1).CompareTo(a.Gpu ?? -1) is var c && c != 0 ? c : b.PrivateBytes.CompareTo(a.PrivateBytes),
            _ => (a, b) => b.PrivateBytes.CompareTo(a.PrivateBytes),
        };
        apps.Sort(by);
        if (apps.Count > max) apps.RemoveRange(max, apps.Count - max);
        var watched = _watched.Select(kv => new WatchedProc(kv.Key, kv.Value.Bytes, kv.Value.Handles, kv.Value.Count))
            .OrderByDescending(w => w.Handles).ToList();
        return new AppSnapshot(apps, hiddenCpu, hiddenBytes, hiddenCount, cpuReady, watched);
    }

    private readonly Dictionary<string, (long Bytes, long Handles, int Count)> _watched = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Servicios y procesos de Acer, y la extensión Wi-Fi de Intel (wlanext.exe): tuvieron fugas el 2026-12-08.</summary>
    public static bool IsWatched(string name) =>
        name.StartsWith("acer", StringComparison.OrdinalIgnoreCase) || name.Equals("wlanext.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>Raíz del proceso i (índice en la muestra), memorizada.</summary>
    private int Root(IReadOnlyList<ProcSample> procs, bool[] windows, int i)
    {
        // Iterativo, con límite: un ciclo de pids reutilizados no puede colgarlo.
        var chain = _chain;
        chain.Clear();
        int cur = i;
        for (int steps = 0; steps < 64; steps++)
        {
            if (_root[cur] >= 0) { cur = _root[cur]; break; }
            chain.Add(cur);
            var p = procs[cur];
            if (windows[cur]) break;
            if (!_index.TryGetValue(p.ParentPid, out int pi) || pi == cur) break;
            var parent = procs[pi];
            // El padre de verdad: misma sesión y creado antes (si no, Windows reutilizó su pid).
            if (parent.Session != p.Session || parent.CreateTime > p.CreateTime || parent.Pid is 0 or 4) break;
            if (StopParents.Contains(parent.Name)) break;
            cur = pi;
        }
        foreach (int c in chain) _root[c] = cur;
        return cur;
    }

    /// <summary>"brave.exe" → "Brave" (si el ejecutable no tiene descripción).</summary>
    public static string Pretty(string image)
    {
        string n = image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? image[..^4] : image;
        return n.Length == 0 ? image : char.ToUpperInvariant(n[0]) + n[1..];
    }
}
