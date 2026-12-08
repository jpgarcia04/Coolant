using Coolant.Hardware;
using P = Coolant.Hardware.PerformanceProfile;
static class T {
  static int fails = 0;
  static void Check(bool c, string m) { Console.WriteLine((c ? "ok   " : "FAIL ") + m); if (!c) fails++; }
  static P cur; static int writes;
  static AutoProfile New(params AppRule[] rules) { writes = 0; var e = new AutoProfile(() => cur, p => { cur = p; writes++; return true; }, 10); e.Rules = rules; return e; }
  static Dictionary<string, List<int>> Procs(params string[] n) { var d = new Dictionary<string, List<int>>(); int i = 100; foreach (var x in n) d[x] = new List<int>{ i++ }; return d; }
  static AppRule FC = new("EA FC", new[]{"fc2*"}, P.Performance, 0);
  static void Main() { T2.Run();
    var t0 = new DateTime(2026,12,8,12,0,0);
    Func<int, TimeSpan?> noCpu = _ => null;
    // 1. básico: aplica a los 20 s y vuelve 60 s después
    cur = P.Balanced; var e = New(FC);
    for (int s = 0; s < 20; s += 10) e.Tick(Procs("fc26","explorer"), noCpu, t0.AddSeconds(s));
    Check(cur == P.Balanced, "no cambia antes de 20 s");
    var ev = e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(20));
    Check(cur == P.Performance && ev != null, "aplica a los 20 s: " + ev?.Message);
    for (int s = 30; s < 200; s += 10) e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(s));
    e.Tick(Procs("explorer"), noCpu, t0.AddSeconds(200));
    e.Tick(Procs("explorer"), noCpu, t0.AddSeconds(250));
    Check(cur == P.Performance, "no vuelve antes de 60 s");
    ev = e.Tick(Procs("explorer"), noCpu, t0.AddSeconds(260));
    Check(cur == P.Balanced && e.Session == null, "vuelve al anterior a los 60 s: " + ev?.Message);
    Check(writes == 2, "2 escrituras en total");
    // 2. un pico corto (se cierra a los 10 s) no cambia nada
    cur = P.Balanced; e = New(FC);
    e.Tick(Procs("fc26"), noCpu, t0); e.Tick(Procs("x"), noCpu, t0.AddSeconds(10)); e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(20));
    Check(cur == P.Balanced, "corte reinicia los 20 s");
    // 3. cambio manual: no se toca y no se restaura
    cur = P.Balanced; e = New(FC);
    e.Tick(Procs("fc26"), noCpu, t0); e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(20));
    cur = P.Quiet; e.ManualChange(P.Quiet);
    for (int s = 30; s < 400; s += 10) e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(s));
    Check(cur == P.Quiet, "no pisa el manual mientras sigue abierto");
    for (int s = 400; s < 500; s += 10) e.Tick(Procs("x"), noCpu, t0.AddSeconds(s));
    Check(cur == P.Quiet && e.Session == null, "al cerrar no restaura tras manual");
    // 4. cambio fuera de Coolant (NitroSense): se detecta al restaurar
    cur = P.Balanced; e = New(FC);
    e.Tick(Procs("fc26"), noCpu, t0); e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(20));
    cur = P.Eco; // cambiado por fuera, sin aviso
    for (int s = 200; s < 300; s += 10) ev = e.Tick(Procs("x"), noCpu, t0.AddSeconds(s)) ?? ev;
    Check(cur == P.Eco, "no restaura si el perfil ya no es el de la regla: " + ev?.Message);
    // 5. desactivar = vuelta inmediata
    cur = P.Balanced; e = New(FC);
    e.Tick(Procs("fc26"), noCpu, t0); e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(20));
    ev = e.Stop("desactivado");
    Check(cur == P.Balanced && e.Session == null, "Stop restaura ya: " + ev?.Message);
    // 6. ya estaba en el perfil: no escribe nada
    cur = P.Performance; e = New(FC);
    e.Tick(Procs("fc26"), noCpu, t0); e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(20));
    for (int s = 30; s < 200; s += 10) e.Tick(Procs("x"), noCpu, t0.AddSeconds(s));
    Check(writes == 0 && cur == P.Performance, "sin escrituras si ya estaba");
    // 7. límite de 2 min: se abre y cierra rápido varias veces
    cur = P.Balanced; e = New(FC);
    e.Tick(Procs("fc26"), noCpu, t0); e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(20)); // aplica t=20
    for (int s = 30; s <= 90; s += 10) e.Tick(Procs("x"), noCpu, t0.AddSeconds(s)); // gone desde 30, 60 s → 90, pero gap hasta 140
    Check(cur == P.Performance, "respeta 2 min entre cambios");
    for (int s = 100; s <= 140; s += 10) e.Tick(Procs("x"), noCpu, t0.AddSeconds(s));
    Check(cur == P.Balanced, "vuelve al cumplirse los 2 min");
    // 8. dos reglas: de juego a compilar sin perder el anterior
    var ECO = new AppRule("Clases", new[]{"teams"}, P.Eco, 0);
    cur = P.Balanced; e = New(FC, ECO);
    e.Tick(Procs("fc26"), noCpu, t0); e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(20));
    for (int s = 30; s <= 200; s += 10) e.Tick(Procs("teams"), noCpu, t0.AddSeconds(s));
    Check(cur == P.Eco && e.Session?.Previous == P.Balanced, "pasa a la otra regla conservando el anterior");
    for (int s = 210; s <= 400; s += 10) e.Tick(Procs("x"), noCpu, t0.AddSeconds(s));
    Check(cur == P.Balanced, "al cerrar todo vuelve al original");
    // 9. prioridad: la primera de la lista
    cur = P.Balanced; e = New(FC, ECO);
    e.Tick(Procs("fc26","teams"), noCpu, t0); e.Tick(Procs("fc26","teams"), noCpu, t0.AddSeconds(20));
    Check(cur == P.Performance, "gana la primera regla");
    // 10. uso mínimo de CPU
    var OLL = new AppRule("Ollama", new[]{"ollama"}, P.Performance, 20);
    cur = P.Balanced; e = New(OLL);
    double busy = 0; // segundos de CPU acumulados
    Func<int, TimeSpan?> cpu = _ => TimeSpan.FromSeconds(busy);
    for (int s = 0; s <= 60; s += 10) { busy += 2; e.Tick(Procs("ollama"), cpu, t0.AddSeconds(s)); } // 2 s/10 s/10 núcleos = 2 %
    Check(cur == P.Balanced, "Ollama abierto sin carga (2 %) no cuenta");
    for (int s = 70; s <= 100; s += 10) { busy += 30; e.Tick(Procs("ollama"), cpu, t0.AddSeconds(s)); } // 30 %
    Check(cur == P.Performance, "Ollama con 30 % de CPU 20 s: aplica");
    for (int s = 110; s <= 240; s += 10) { busy += 1; e.Tick(Procs("ollama"), cpu, t0.AddSeconds(s)); }
    Check(cur == P.Balanced, "carga baja 60 s con el proceso abierto: vuelve");
    // 11. pausa (suspensión) no cuenta como seguido
    cur = P.Balanced; e = New(FC);
    e.Tick(Procs("fc26"), noCpu, t0); e.Pause(); e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(25));
    Check(cur == P.Balanced, "tras la pausa vuelve a contar 20 s");
    // 12. sesión retomada tras reinicio de Coolant, juego ya cerrado
    cur = P.Performance; e = New(FC); e.Resume(new AutoProfileSession("EA FC", P.Performance, P.Balanced));
    for (int s = 0; s <= 60; s += 10) e.Tick(Procs("x"), noCpu, t0.AddSeconds(s));
    Check(cur == P.Balanced, "retoma la sesión guardada y restaura");
    // 13. Observe con la ventana abierta
    cur = P.Balanced; e = New(FC);
    e.Tick(Procs("fc26"), noCpu, t0); e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(20));
    Check(e.Observe(P.Performance, t0.AddSeconds(30)) == null, "observar el mismo perfil no hace nada");
    Check(e.Observe(P.Quiet, t0.AddSeconds(32)) != null && e.Session!.Overridden, "observar otro perfil = anulada");
    // 13b. suspensión: el servicio de Acer deja Equilibrado al despertar (caso real del 2026-12-08)
    cur = P.Balanced; e = New(FC);
    e.Tick(Procs("fc26"), noCpu, t0); e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(20)); // Rendimiento
    e.ResumedFromSleep(t0.AddSeconds(60)); cur = P.Balanced; // lo pisa al despertar
    ev = e.Observe(P.Balanced, t0.AddSeconds(68)); // ventana abierta
    Check(ev != null && !e.Session!.Overridden, "tras suspensión no cuenta como manual: " + ev?.Message);
    for (int s = 70; s <= 90; s += 10) ev = e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(s)) ?? ev;
    Check(cur == P.Performance && e.Session!.Previous == P.Balanced, "reaplica la regla tras despertar (sin esperar 2 min): " + ev?.Message);
    for (int s = 100; s <= 300; s += 10) e.Tick(Procs("x"), noCpu, t0.AddSeconds(s));
    Check(cur == P.Balanced, "y al cerrar vuelve al de antes");
    // 13c. igual con la ventana cerrada (sin Observe): se lee el perfil una vez en Tick
    cur = P.Balanced; e = New(FC);
    e.Tick(Procs("fc26"), noCpu, t0); e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(20));
    e.ResumedFromSleep(t0.AddSeconds(60)); cur = P.Balanced;
    for (int s = 70; s <= 100; s += 10) e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(s));
    Check(cur == P.Performance, "ventana cerrada: reaplica tras despertar");
    // 13d. pasada la gracia, un cambio sí es manual
    e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(200)); 
    Check(e.Observe(P.Quiet, t0.AddSeconds(200)) != null && e.Session!.Overridden, "fuera de la gracia vuelve a contar como manual");
    // 13e. se cerró el juego durante la suspensión y el firmware dejó otro perfil: vuelve al de antes
    cur = P.Quiet; e = New(FC);
    e.Tick(Procs("fc26"), noCpu, t0); e.Tick(Procs("fc26"), noCpu, t0.AddSeconds(20));
    e.ResumedFromSleep(t0.AddSeconds(200)); cur = P.Balanced;
    for (int s = 210; s <= 280; s += 10) e.Tick(Procs("x"), noCpu, t0.AddSeconds(s));
    Check(cur == P.Quiet && e.Session == null, "juego cerrado durmiendo: vuelve al de antes");
    // 14. firmware rechaza
    cur = P.Balanced; var e2 = new AutoProfile(() => cur, _ => false, 10) { Rules = new[]{FC} };
    e2.Tick(Procs("fc26"), noCpu, t0); ev = e2.Tick(Procs("fc26"), noCpu, t0.AddSeconds(20));
    Check(ev!.Warning && e2.Session == null, "rechazo: aviso y sin sesión");
    e2.Tick(Procs("fc26"), noCpu, t0.AddSeconds(30));
    // 15. parser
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
