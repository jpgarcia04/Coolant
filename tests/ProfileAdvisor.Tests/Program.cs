using Coolant.Hardware;
using P = Coolant.Hardware.PerformanceProfile;

static class T
{
    static int fails = 0;
    static void Check(bool c, string m) { Console.WriteLine((c ? "ok   " : "FAIL ") + m); if (!c) fails++; }
    static Dictionary<string, List<int>> Procs(params string[] n) { var d = new Dictionary<string, List<int>>(); int i = 100; foreach (var x in n) d[x] = new List<int> { i++ }; return d; }
    static readonly AppRule FC = new("EA FC", new[] { "fc2*" }, P.Performance, 0);
    static readonly Func<int, TimeSpan?> NoCpu = _ => null;
    static readonly DateTime T0 = new(2026, 12, 8, 12, 0, 0);

    // Simula lecturas cada `step` s entre a y b (incluidos).
    static void Run(ProfileAdvisor a, int from, int to, Func<int, (string[] procs, double cpu, int gpu, int? bat)> at, int step = 10)
    {
        for (int s = from; s <= to; s += step)
        {
            var (procs, cpu, gpu, bat) = at(s);
            a.SampleProcesses(T0.AddSeconds(s), Procs(procs), NoCpu);
            a.SampleLoad(T0.AddSeconds(s), cpu, gpu, bat);
        }
    }

    static void Main()
    {
        TemplateTest.Run();

        // Regla por app
        var a = new ProfileAdvisor(10) { Rules = new[] { FC } };
        Run(a, 0, 10, _ => (new[] { "fc26" }, 60, 70, null));
        Check(a.Suggest(T0.AddSeconds(10), P.Balanced) == null, "regla: nada antes de 20 s");
        Run(a, 20, 20, _ => (new[] { "fc26" }, 60, 70, null));
        var s = a.Suggest(T0.AddSeconds(20), P.Balanced);
        Check(s?.Profile == P.Performance, "regla: sugiere Rendimiento a los 20 s: " + s?.Reason);
        Check(a.Suggest(T0.AddSeconds(20), P.Performance) == null, "regla: nada si ya está en Rendimiento");
        Run(a, 30, 30, _ => (new[] { "x" }, 60, 70, null));
        Check(a.Suggest(T0.AddSeconds(30), P.Balanced) == null, "regla: al cerrar el juego desaparece");

        // Regla con uso mínimo
        var oll = new AppRule("Ollama", new[] { "ollama" }, P.Performance, 20);
        a = new ProfileAdvisor(10) { Rules = new[] { oll } };
        double busy = 0;
        Func<int, TimeSpan?> cpu = _ => TimeSpan.FromSeconds(busy);
        for (int t = 0; t <= 60; t += 10) { busy += 2; a.SampleProcesses(T0.AddSeconds(t), Procs("ollama"), cpu); }
        Check(a.Suggest(T0.AddSeconds(60), P.Balanced) == null, "uso mínimo: Ollama abierto sin carga no cuenta");
        for (int t = 70; t <= 100; t += 10) { busy += 30; a.SampleProcesses(T0.AddSeconds(t), Procs("ollama"), cpu); }
        Check(a.Suggest(T0.AddSeconds(100), P.Balanced)?.Profile == P.Performance, "uso mínimo: con 30 % sí");

        // Carga baja en Rendimiento
        a = new ProfileAdvisor(10);
        Run(a, 0, 240, _ => (new[] { "x" }, 5, 0, null));
        Check(a.Suggest(T0.AddSeconds(240), P.Performance) == null, "carga baja: nada antes de 5 min");
        Run(a, 250, 310, _ => (new[] { "x" }, 5, 0, null));
        s = a.Suggest(T0.AddSeconds(310), P.Performance);
        Check(s?.Profile == P.Balanced, "carga baja 5 min en Rendimiento → Equilibrado: " + s?.Reason);
        Check(a.Suggest(T0.AddSeconds(310), P.Balanced) == null, "carga baja: nada si ya no estás en Rendimiento");
        a = new ProfileAdvisor(10);
        Run(a, 0, 310, t => (new[] { "x" }, t == 150 ? 90 : 5, 0, null));
        Check(a.Suggest(T0.AddSeconds(310), P.Performance)?.Profile == P.Balanced, "carga baja: un pico de 10 s no lo anula (media)");
        a = new ProfileAdvisor(10);
        Run(a, 0, 310, _ => (new[] { "x" }, 30, 0, null));
        Check(a.Suggest(T0.AddSeconds(310), P.Performance) == null, "carga media (30 %): nada");
        a = new ProfileAdvisor(10);
        Run(a, 0, 310, _ => (new[] { "x" }, 5, 65, null));
        Check(a.Suggest(T0.AddSeconds(310), P.Performance) == null, "GPU caliente (65 °C): nada aunque la CPU esté baja");
        a = new ProfileAdvisor(10) { Rules = new[] { FC } };
        Run(a, 0, 310, _ => (new[] { "fc26" }, 5, 40, null));
        Check(a.Suggest(T0.AddSeconds(310), P.Performance) == null, "juego abierto con regla: no sugiere bajar");

        // Carga alrededor del 15 %: sin parpadeo (visto el 2026-12-22)
        a = new ProfileAdvisor(10);
        Run(a, 0, 300, _ => (Array.Empty<string>(), 14, 45, null));
        Check(a.Suggest(T0.AddSeconds(300), P.Performance)?.Profile == P.Balanced, "14 %: sugiere Equilibrado");
        Run(a, 310, 620, _ => (Array.Empty<string>(), 16, 45, null));
        Check(a.Suggest(T0.AddSeconds(620), P.Performance)?.Profile == P.Balanced, "sube al 16 %: la sugerencia se queda");
        Run(a, 630, 940, _ => (Array.Empty<string>(), 19, 45, null));
        Check(a.Suggest(T0.AddSeconds(940), P.Performance) == null, "sube al 19 %: se quita");
        Run(a, 950, 1260, _ => (Array.Empty<string>(), 16, 45, null));
        Check(a.Suggest(T0.AddSeconds(1260), P.Performance) == null, "vuelve al 16 %: no reaparece hasta bajar del 15");

        // Batería bajando rápido (sin cargador)
        a = new ProfileAdvisor(10);
        Run(a, 0, 600, t => (new[] { "x" }, 30, 0, 80 - t / 120), 60); // 1 % cada 2 min = 30 %/h
        s = a.Suggest(T0.AddSeconds(600), P.Balanced);
        Check(s?.Profile == P.Eco, "batería 30 %/h → Eco: " + s?.Reason);
        Check(a.Suggest(T0.AddSeconds(600), P.Eco) == null, "batería: nada si ya está en Eco");
        a = new ProfileAdvisor(10);
        Run(a, 0, 600, t => (new[] { "x" }, 30, 0, 80 - t / 360), 60); // 10 %/h
        Check(a.Suggest(T0.AddSeconds(600), P.Balanced) == null, "batería 10 %/h: nada");
        a = new ProfileAdvisor(10);
        Run(a, 0, 300, t => (new[] { "x" }, 30, 0, 80 - t / 60), 60);
        Check(a.Suggest(T0.AddSeconds(300), P.Balanced) == null, "batería: nada antes de 10 min de medida");
        a = new ProfileAdvisor(10);
        Run(a, 0, 600, t => (new[] { "x" }, 30, 0, t == 300 ? null : 80 - t / 120), 60); // enchufado a mitad
        Check(a.Suggest(T0.AddSeconds(600), P.Balanced) == null, "batería: enchufar reinicia la medida");

        // Cambio manual y descartar
        a = new ProfileAdvisor(10);
        Run(a, 0, 310, _ => (new[] { "x" }, 5, 0, null));
        a.ManualChange(T0.AddSeconds(200));
        Check(a.Suggest(T0.AddSeconds(310), P.Performance) == null, "cambio manual: 10 min sin sugerencias");
        a = new ProfileAdvisor(10);
        Run(a, 0, 310, _ => (new[] { "x" }, 5, 0, null));
        s = a.Suggest(T0.AddSeconds(310), P.Performance)!;
        a.Dismiss(s, T0.AddSeconds(310));
        Run(a, 320, 900, _ => (new[] { "x" }, 5, 0, null));
        Check(a.Suggest(T0.AddSeconds(900), P.Performance) == null, "descartada: escondida 30 min");
        Run(a, 910, 2200, _ => (new[] { "x" }, 5, 0, null));
        Check(a.Suggest(T0.AddSeconds(2200), P.Performance) != null, "descartada: vuelve pasados 30 min");

        // Pausa (suspensión) y perfil desconocido
        a = new ProfileAdvisor(10);
        Run(a, 0, 310, _ => (new[] { "x" }, 5, 0, null));
        a.Pause();
        Run(a, 320, 330, _ => (new[] { "x" }, 5, 0, null));
        Check(a.Suggest(T0.AddSeconds(330), P.Performance) == null, "tras la pausa vuelve a medir desde cero");
        Check(a.Suggest(T0.AddSeconds(330), null) == null, "sin perfil leído (ventana cerrada): nada");

        // Lector del JSON
        var (r, err) = AppRuleStore.Parse("{ // c\n" + """
 "reglas": [ { "nombre": "EA FC", "procesos": ["FC26.exe", "fc2*"], "perfil": "Rendimiento" }, ] }
""", 0x53);
        Check(err == null && r.Count == 1 && r[0].Processes.Contains("fc26") && r[0].Matches("fc25"), "parser bien: " + err);
        (r, err) = AppRuleStore.Parse("""{"reglas":[{"nombre":"x","procesos":["a"],"perfil":"Turbo"}]}""", 0x53);
        Check(r.Count == 0 && err != null, "Turbo rechazado: " + err);
        (r, err) = AppRuleStore.Parse("""{"reglas":[{"procesos":["a"],"perfil":"nada"}]}""", 0x53);
        Check(r.Count == 0 && err != null, "perfil desconocido: " + err);
        (r, err) = AppRuleStore.Parse("""{"reglas": [ """, 0x53);
        Check(r.Count == 0 && err != null, "JSON roto: " + err);

        Console.WriteLine(fails == 0 ? "TODO OK" : $"{fails} FALLOS");
        Environment.ExitCode = fails == 0 ? 0 : 1;
    }
}
