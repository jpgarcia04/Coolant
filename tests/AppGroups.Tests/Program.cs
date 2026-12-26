using Coolant.Platform;

static class T
{
    static int fails = 0;
    static void Check(bool c, string m) { Console.WriteLine((c ? "ok   " : "FAIL ") + m); if (!c) fails++; }

    const long MB = 1024 * 1024;
    const long Sec = 10_000_000; // 100 ns

    // Escena parecida a la captura de JP del Administrador de tareas.
    sealed class Scene
    {
        public readonly List<ProcSample> P = new();
        public readonly HashSet<int> Windows = new();
        public readonly Dictionary<int, string> Paths = new();
        int nextPid = 1000;
        long t = 1;
        public int Add(string name, int parent, int session = 1, long mb = 10, bool window = false, string? path = null, long cpu = 0)
        {
            int pid = nextPid += 4;
            P.Add(new ProcSample(pid, parent, name, session, t++, cpu, mb * MB));
            if (window) Windows.Add(pid);
            Paths[pid] = path ?? $@"C:\Program Files\{name}\{name}";
            return pid;
        }
        public void Cpu(int pid, long add)
        {
            int i = P.FindIndex(p => p.Pid == pid);
            P[i] = P[i] with { CpuTime = P[i].CpuTime + add };
        }
        public void Mem(int pid, long mb)
        {
            int i = P.FindIndex(p => p.Pid == pid);
            P[i] = P[i] with { PrivateBytes = mb * MB };
        }
        public AppSnapshot Run(AppGrouper g, long wall, AppSort sort = AppSort.Memory, int max = 15, IReadOnlyDictionary<int, double>? gpu = null) =>
            g.Update(P, wall, Windows.Contains, s => Paths.GetValueOrDefault(s.Pid), (path, _) => path.EndsWith("claude.exe") ? "Claude" : null, gpu, sort, max);
    }

    static AppGroup? Find(AppSnapshot s, string key) => s.Apps.FirstOrDefault(a => a.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    static void Main()
    {
        var sc = new Scene();
        // Sistema
        sc.P.Add(new ProcSample(0, 0, "Idle", 0, 0, 0, 0));
        sc.P.Add(new ProcSample(4, 0, "System", 0, 0, 0, 1 * MB));
        sc.P.Add(new ProcSample(140, 4, "Secure System", 0, 0, 0, 56 * MB));
        int svc = sc.Add("services.exe", 4, session: 0);
        sc.Add("MsMpEng.exe", svc, session: 0, mb: 243);
        int wu = sc.Add("svchost.exe", svc, session: 0, mb: 79);
        sc.Add("TiWorker.exe", svc, session: 0, mb: 306);
        sc.Add("SystemUsageReportSvc_QueryRunner.exe", svc, session: 0, mb: 161);
        int dcom = sc.Add("svchost.exe", svc, session: 0);
        int winlogon = sc.Add("winlogon.exe", 999, path: @"C:\Windows\System32\winlogon.exe");
        sc.Add("dwm.exe", winlogon, mb: 816, window: true, path: @"C:\Windows\System32\dwm.exe");
        int explorer = sc.Add("explorer.exe", 999, mb: 130, path: @"C:\Windows\explorer.exe");
        sc.Add("ctfmon.exe", explorer, mb: 20, path: @"C:\Windows\System32\ctfmon.exe");
        sc.Add("PhoneExperienceHost.exe", dcom, mb: 30, window: true, path: @"C:\Windows\SystemApps\Phone\PhoneExperienceHost.exe");
        // Apps
        int claude = sc.Add("claude.exe", explorer, mb: 200, window: true, path: @"C:\Users\jp\AppData\Local\claude\claude.exe");
        for (int i = 0; i < 12; i++) sc.Add("claude.exe", claude, mb: 68);
        int brave = sc.Add("brave.exe", explorer, mb: 300, window: true);
        for (int i = 0; i < 10; i++) sc.Add("brave.exe", brave, mb: 46);
        int anti = sc.Add("Antigravity.exe", explorer, mb: 150, window: true);
        int ls = sc.Add("language_server.exe", anti, mb: 131);
        int pwsh = sc.Add("pwsh.exe", anti, mb: 40);
        int node = sc.Add("node.exe", pwsh, mb: 300);
        int whatsapp = sc.Add("WhatsApp.Root.exe", dcom, mb: 530, window: true);
        int steam = sc.Add("steam.exe", explorer, mb: 60);
        int web = sc.Add("steamwebhelper.exe", steam, mb: 40, window: true);
        for (int i = 0; i < 6; i++) sc.Add("steamwebhelper.exe", web, mb: 20);
        int fc = sc.Add("fc26.exe", steam, mb: 4000, window: true);
        int ollama = sc.Add("ollama.exe", explorer, mb: 3000);
        int tray = sc.Add("OneDrive.exe", explorer, mb: 80);
        // Pid reutilizado: el "padre" se creó después que el hijo, así que no es su padre.
        var orphanParent = sc.Add("brave.exe", explorer, mb: 1, window: false);
        sc.P.Add(new ProcSample(77777, orphanParent, "helper.exe", 1, 0, 0, 250 * MB));
        sc.Paths[77777] = @"C:\Tools\helper.exe";

        var g = new AppGrouper(12, @"C:\Windows");
        var s1 = sc.Run(g, 0);
        Check(!s1.CpuReady, "primera muestra: la CPU aún no está lista");
        Check(Find(s1, "claude.exe")?.Count == 13, "Claude agrupa sus 13 procesos: " + Find(s1, "claude.exe")?.Count);
        Check(Find(s1, "claude.exe")?.Name == "Claude", "nombre de la descripción del ejecutable");
        Check(Find(s1, "claude.exe")?.PrivateBytes == (200 + 12 * 68) * MB, "Claude suma la memoria privada");
        Check(Find(s1, "brave.exe")?.Count == 12, "Brave junta sus raíces con el mismo ejecutable: " + Find(s1, "brave.exe")?.Count);
        Check(Find(s1, "language_server.exe") is null && Find(s1, "Antigravity.exe")?.Count == 3,
            "language_server y la consola integrada cuentan para Antigravity");
        Check(Find(s1, "Antigravity.exe")?.PrivateBytes == (150 + 131 + 40) * MB, "Antigravity suma el language_server");
        Check(Find(s1, "node.exe") is { HasWindow: false }, "un servidor lanzado desde una consola es su propia fila (300 MB, en segundo plano)");
        Check(Find(s1, "WhatsApp.Root.exe")?.Count == 1, "WhatsApp (padre en otra sesión) es su propia app");
        Check(Find(s1, "fc26.exe")?.Count == 1, "un juego lanzado desde Steam es su propia fila");
        Check(Find(s1, "steamwebhelper.exe")?.Count == 7, "Steam Client WebHelper (7)");
        Check(Find(s1, "steam.exe") is null, "steam.exe sin ventana y ligero no sale");
        Check(Find(s1, "ollama.exe") is { HasWindow: false }, "Ollama en segundo plano con 3 GB sí sale");
        Check(Find(s1, "OneDrive.exe") is null, "OneDrive en la bandeja y ligero no sale");
        foreach (var hidden in new[] { "dwm.exe", "MsMpEng.exe", "svchost.exe", "TiWorker.exe", "SystemUsageReportSvc_QueryRunner.exe",
                                       "Secure System", "System", "ctfmon.exe", "explorer.exe", "winlogon.exe", "PhoneExperienceHost.exe" })
            Check(Find(s1, hidden) is null, "escondido: " + hidden);
        Check(Find(s1, "helper.exe") is not null && Find(s1, "brave.exe")?.Count == 12, "pid reutilizado: el hijo no se pega al proceso nuevo");
        Check(s1.HiddenBytes >= (56 + 243 + 306 + 161 + 816) * MB, "lo escondido suma lo del sistema");
        Check(s1.Apps[0].Key == "fc26.exe", "orden por memoria: el juego primero");

        // Explorer con una ventana abierta sí sale (como en la captura).
        sc.Windows.Add(explorer);
        var s1b = new AppGrouper(12, @"C:\Windows");
        Check(Find(sc.Run(s1b, 0), "explorer.exe") is not null, "Explorador con ventana sale");
        sc.Windows.Remove(explorer);

        // CPU entre dos muestras, como el Administrador de tareas: tiempo / (transcurrido × 12 procesadores)
        sc.Cpu(claude, (long)(2.4 * Sec));      // 2,4 s de CPU en 2 s con 12 lógicos = 10 %
        sc.Cpu(claude + 4, (long)(0.48 * Sec)); // + 2 %
        sc.Cpu(fc, 6 * Sec);                    // 25 %
        sc.Cpu(steam, (long)(0.24 * Sec));      // 1 % de steam.exe cuenta para... su propia fila escondida
        int idleIdx = sc.P.FindIndex(p => p.Pid == 0);
        sc.P[idleIdx] = sc.P[idleIdx] with { CpuTime = 20 * Sec }; // 2 s × 12 procesadores sin hacer nada = 83 %
        var gpu = new Dictionary<int, double> { [fc] = 80, [claude] = 3, [claude + 8] = 2 };
        var s2 = sc.Run(g, 2 * Sec, AppSort.Cpu, gpu: gpu);
        Check(s2.CpuReady, "segunda muestra: CPU lista");
        Check(s2.HiddenCpu < 5, "el proceso inactivo no cuenta como CPU escondida: " + s2.HiddenCpu);
        Check(Math.Abs((Find(s2, "claude.exe")?.Cpu ?? 0) - 12) < 0.01, "CPU de Claude = 12 %: " + Find(s2, "claude.exe")?.Cpu);
        Check(Math.Abs((Find(s2, "fc26.exe")?.Cpu ?? 0) - 25) < 0.01, "CPU del juego = 25 %");
        Check(s2.Apps[0].Key == "fc26.exe" && s2.Apps[1].Key == "claude.exe", "orden por CPU");
        Check(Find(s2, "fc26.exe")?.Gpu == 80 && Find(s2, "claude.exe")?.Gpu == 5, "GPU por app suma sus procesos");
        Check(Find(s2, "brave.exe")?.Gpu is null, "sin dato de GPU: null (se ve «—»)");
        var s2g = sc.Run(new AppGrouper(12, @"C:\Windows"), 0, AppSort.Gpu, gpu: gpu);
        Check(s2g.Apps[0].Key == "fc26.exe", "orden por GPU");

        // Proceso nuevo entre muestras: no se inventa CPU la primera vez.
        int fresh = sc.Add("newapp.exe", explorer, mb: 50, window: true, cpu: 100 * Sec);
        var s3 = sc.Run(g, 4 * Sec);
        Check(Find(s3, "newapp.exe")?.Cpu == 0, "proceso nuevo: 0 % hasta la siguiente muestra");

        // Histéresis en segundo plano
        sc.Mem(node, 120);
        Check(Find(sc.Run(g, 6 * Sec), "node.exe") is not null, "node baja a 120 MB: sigue (no parpadea)");
        sc.Mem(node, 50);
        Check(Find(sc.Run(g, 8 * Sec), "node.exe") is null, "node baja a 50 MB sin CPU: se esconde");
        sc.Cpu(node, (long)(0.6 * Sec)); // 2,5 %
        Check(Find(sc.Run(g, 10 * Sec), "node.exe") is not null, "node vuelve con 2,5 % de CPU");

        // Límite de filas
        Check(sc.Run(g, 12 * Sec, max: 3).Apps.Count == 3, "solo las N primeras");

        // Un ciclo de pids (datos raros) no cuelga
        var cyc = new List<ProcSample> { new(10, 11, "a.exe", 1, 5, 0, MB), new(11, 10, "b.exe", 1, 5, 0, MB) };
        var sc2 = new AppGrouper(4, @"C:\Windows").Update(cyc, 0, _ => false, _ => null, (_, _) => null, null, AppSort.Memory, 15);
        Check(sc2 is not null, "ciclo de padres: no se cuelga");

        Check(AppGrouper.Pretty("brave.exe") == "Brave", "nombre por defecto sin .exe");

        // Vigilados: Acer y wlanext salen aunque estén escondidos (sesión 0)
        var wsc = new Scene();
        int svcs = wsc.Add("services.exe", 4, session: 0);
        wsc.P.Add(new ProcSample(5000, svcs, "AcerSystemCentralService.exe", 0, 1, 0, 40 * MB, 1_500_000));
        wsc.P.Add(new ProcSample(5004, svcs, "wlanext.exe", 0, 1, 0, 7000 * MB, 900));
        var ws = wsc.Run(new AppGrouper(12, @"C:\Windows"), 0);
        Check(ws.Watched?.Any(w => w.Name == "AcerSystemCentralService.exe" && w.Handles == 1_500_000) == true, "vigilado: servicio de Acer con sus identificadores");
        Check(ws.Watched?.Any(w => w.Name == "wlanext.exe" && w.PrivateBytes == 7000 * MB) == true, "vigilado: wlanext con su RAM");
        Check(Find(ws, "wlanext.exe") is null, "los vigilados siguen escondidos de la lista");

        // Fugas: crecer sin parar ≥5 min y bastante
        var lw = new LeakWatch();
        for (int t = 0; t <= 600; t += 2) lw.Update(t, new[] { ("leak.exe", (300 + t) * MB, 1000L), ("flat.exe", 500 * MB + (t % 60) * MB, 1000L) });
        Check(lw.Leaks.ContainsKey("leak.exe") && lw.Leaks["leak.exe"].GrowthBytes == 600 * MB, "fuga: +600 MB en 10 min");
        Check(!lw.Leaks.ContainsKey("flat.exe"), "sube y baja: no es fuga");
        var lw2 = new LeakWatch();
        for (int t = 0; t <= 540; t += 2) lw2.Update(t, new[] { ("x.exe", (300 + t * 3) * MB, 0L) });
        Check(lw2.Leaks.Count == 0, "9 min creciendo (cargar pestañas, un juego): aún no avisa (sin ruido)");
        var lw3 = new LeakWatch();
        for (int t = 0; t <= 600; t += 2) lw3.Update(t, new[] { ("small.exe", (100 + t / 5) * MB, 0L) });
        Check(lw3.Leaks.Count == 0, "crece poco (+120 MB en 10 min): no avisa");
        var lw4 = new LeakWatch();
        for (int t = 0; t <= 600; t += 2) lw4.Update(t, new[] { ("watch:acer.exe", 40 * MB, 10_000L + t * 100) });
        Check(lw4.Leaks.ContainsKey("watch:acer.exe") && lw4.Leaks["watch:acer.exe"].GrowthHandles >= 20_000, "fuga de identificadores");
        var lw5 = new LeakWatch();
        for (int t = 0; t <= 600; t += 2) lw5.Update(t, new[] { ("game.exe", (t < 500 ? 1000 + t * 3 : 400) * MB, 0L) });
        Check(!lw5.Leaks.ContainsKey("game.exe"), "crece y luego libera de golpe: no es fuga");
        lw.Update(2000, Array.Empty<(string, long, long)>());
        Check(lw.Leaks.Count == 0, "lo que desaparece se olvida");

        // Quién calienta
        var hc = new HeatCulprit();
        var apps = new List<AppGroup>
        {
            new("fc26.exe", "FC 26", 1, 30, 4000 * MB, 85, true),
            new("brave.exe", "Brave", 12, 12, 800 * MB, 3, true),
        };
        Check(hc.Update(apps, 60, 60) is null, "frío: nadie calienta");
        var cul = hc.Update(apps, 80, 74);
        Check(cul is { Key: "fc26.exe", Gpu: true }, "GPU caliente: el juego, por GPU");
        Check(hc.Update(apps, 80, 67) is { Gpu: true }, "histéresis: a 67 °C sigue (se apaga a <65)");
        Check(hc.Update(apps, 80, 60) is { Key: "fc26.exe", Gpu: false }, "GPU fresca y CPU caliente: el que más CPU usa");
        Check(hc.Update(apps, 72, 0) is { Gpu: false }, "GPU en reposo (0 °C) no cuenta; CPU 72 sigue por histéresis");
        Check(hc.Update(apps, 65, 0) is null, "todo fresco: se apaga");
        Check(new HeatCulprit().Update(new List<AppGroup> { new("a", "A", 1, 9, MB, null, true) }, 90, null, 43) is null,
            "caso de JP: CPU al 43 % y la app con 9 %: no se señala a nadie");
        Check(new HeatCulprit().Update(new List<AppGroup> { new("a", "A", 1, 20, MB, null, true) }, 90, null, 80) is null,
            "20 % con la CPU al 80 %: menos de un tercio, no se señala");
        Check(new HeatCulprit().Update(new List<AppGroup> { new("a", "A", 1, 30, MB, null, true) }, 90, null, 80) is { Key: "a" },
            "30 % con la CPU al 80 %: sí");
        var intel = new List<AppGroup> { new("brave.exe", "Brave", 12, 5, MB, 30, true, DedicatedGpu: 0) };
        Check(new HeatCulprit().Update(intel, 60, 72, 10, 3) is null, "GPU NVIDIA caliente y Brave usando la Intel: no se le culpa");
        intel.Add(new("fc26.exe", "FC 26", 1, 5, MB, 20, true, DedicatedGpu: 20));
        Check(new HeatCulprit().Update(intel, 60, 72, 10, 25) is { Key: "fc26.exe", Share: 20 }, "se culpa a la que usa la NVIDIA, aunque otra use más la Intel");

        Console.WriteLine(fails == 0 ? "\nTodo bien." : $"\n{fails} fallos.");
        Environment.Exit(fails == 0 ? 0 : 1);
    }
}
