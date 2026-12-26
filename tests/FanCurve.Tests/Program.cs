using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Coolant.Hardware;

static class T
{
    static int fails;
    static void Check(bool c, string m) { Console.WriteLine((c ? "ok   " : "FAIL ") + m); if (!c) fails++; }

    static SensorSnapshot Snap(int? cpu, int? gpu) => new(cpu, gpu, null, null, null, (FanMode.Auto, FanMode.Auto));

    // CPU: 50 °C → 30 %, 60 → 50, 70 → 70, 80 → 100. GPU: 40 → 30, 60 → 60, 75 → 100.
    static CurveSet Test() => new("Prueba",
        new([(50, 30), (60, 50), (70, 70), (80, 100)]),
        new([(40, 30), (60, 60), (75, 100)]));

    static (FanGuard Fans, FanCurveController Curve) Started(int cpu, int gpu)
    {
        var fans = new FanGuard();
        var curve = new FanCurveController(fans);
        curve.Start(Test(), Snap(cpu, gpu));
        fans.Writes.Clear();
        return (fans, curve);
    }

    static string Last(FanGuard f) => f.Writes.Count == 0 ? "(nada)" : f.Writes[^1];

    static int Main()
    {
        // ── Curva: normalización y presets ─────────────────────────
        var c = new FanCurve([(90, 50), (10, 10), (60, 40)]);
        Check(c.Points.SequenceEqual([(20, 30), (60, 40), (90, 50)]), "ordena y limita (20-100 °C, 30-100 %)");
        c = new FanCurve([(50, 60), (70, 40)]);
        Check(c.Points[1] == (70, 60), "nunca baja al subir la temperatura");
        Check(c.Evaluate(40) == 60 && c.Evaluate(95) == 60, "fuera de la curva: el extremo");
        c = new FanCurve([(50, 30), (60, 50)]);
        Check(c.Evaluate(55) == 40, "interpola entre puntos");
        foreach (var p in CurveStore.Presets)
            Check(p.Cpu.Evaluate(FanGuard.MaxCpuTempManual) == 100 && p.Gpu.Evaluate(FanGuard.MaxGpuTempManual) == 100,
                $"preajuste {p.Name}: llega al 100 % antes de los límites ({FanGuard.MaxCpuTempManual}/{FanGuard.MaxGpuTempManual} °C)");

        // ── Preajustes antiguos ────────────────────────────────────
        var custom = new CurveSet("Personalizada", new([(50, 30), (87, 100)]), new([(45, 30), (80, 100)]));
        var edited = new CurveSet("Agresiva", new([(45, 41), (83, 100)]), CurveStore.OldPresets[2].Gpu);
        var (sets, updated) = CurveStore.UpdateOldPresets([CurveStore.OldPresets[0], CurveStore.OldPresets[1], edited, custom]);
        Check(updated.SequenceEqual(["Silenciosa", "Equilibrada"]) && sets[0] == CurveStore.Presets[0] && sets[1] == CurveStore.Presets[1],
            "los preajustes v1 sin tocar pasan a los actuales");
        Check(sets[2] == edited && sets[3] == custom, "los editados y la personalizada se quedan como están");
        Check(CurveStore.UpdateOldPresets(CurveStore.Presets).Updated.Count == 0, "con los actuales no cambia nada");

        // ── Arranque ───────────────────────────────────────────────
        var fans = new FanGuard();
        var curve = new FanCurveController(fans);
        Check(curve.Start(Test(), Snap(55, 50)) && Last(fans) == "manual 40/45", "arranca en manual con lo que pide la curva: " + Last(fans));
        fans = new FanGuard();
        curve = new FanCurveController(fans);
        Check(!curve.Start(Test(), Snap(null, 50)) && fans.Writes.Count == 0 && curve.Active is null, "sin temperatura no arranca ni escribe");
        fans = new FanGuard { FailWrites = true };
        curve = new FanCurveController(fans);
        Check(!curve.Start(Test(), Snap(55, 50)) && !fans.ManualActive && curve.Active is null, "si el firmware rechaza el manual: automático y sin curva");

        // ── Pasos: sube 10, baja 3, salto si hace calor ────────────
        (fans, curve) = Started(55, 50); // 40/45
        curve.Tick(Snap(70, 50));
        Check(curve.CpuPercent == 50 && Last(fans) == "velocidad 50/45", "sube como mucho 10 puntos por lectura: " + Last(fans));
        (fans, curve) = Started(55, 50);
        curve.Tick(Snap(80, 50));
        Check(curve.CpuPercent == 100, $"a {80} °C de CPU salta de golpe a lo que pide la curva: {curve.CpuPercent} %");
        (fans, curve) = Started(55, 50);
        curve.Tick(Snap(55, 75));
        Check(curve.GpuPercent == 100, $"a 75 °C de GPU, igual: {curve.GpuPercent} %");
        (fans, curve) = Started(80, 75); // 100/100
        curve.Tick(Snap(50, 40));
        Check(curve.CpuPercent == 97 && curve.GpuPercent == 97, $"baja como mucho 3 puntos: {curve.CpuPercent}/{curve.GpuPercent}");
        (fans, curve) = Started(55, 50); // 40/45
        curve.Tick(Snap(55, 51)); // GPU pide 46-47: menos de 2 puntos
        Check(fans.Writes.Count == 0, "cambios de menos de 2 puntos no escriben");

        // ── Temperatura que falta ──────────────────────────────────
        (fans, curve) = Started(55, 50);
        var r1 = curve.Tick(Snap(null, 50));
        var r2 = curve.Tick(Snap(null, 50));
        Check(r1 == FanCurveController.Change.Paused && r2 == FanCurveController.Change.None && !fans.ManualActive && curve.Paused,
            "si falta una temperatura: automático y pausa (avisa una vez)");
        (fans, curve) = Started(55, 50);
        curve.HoldSpeed = true;
        Check(curve.Tick(Snap(null, 50)) == FanCurveController.Change.None && fans.ManualActive && fans.Writes.Count == 0,
            "con el EC sospechoso y sin temperatura: se queda la velocidad (automático podría ser parados)");

        // ── HoldSpeed: nunca baja ──────────────────────────────────
        (fans, curve) = Started(80, 75); // 100/100
        curve.HoldSpeed = true;
        curve.Tick(Snap(50, 40));
        Check(curve.CpuPercent == 100 && curve.GpuPercent == 100 && fans.Writes.Count == 0, "con el EC sospechoso no baja la velocidad");
        (fans, curve) = Started(55, 50); // 40/45
        curve.HoldSpeed = true;
        curve.Tick(Snap(70, 50));
        Check(curve.CpuPercent == 50 && Last(fans) == "velocidad 50/45", "con el EC sospechoso, subir sigue valiendo: " + Last(fans));

        // ── Pausa por temperatura y reanudación ────────────────────
        (fans, curve) = Started(55, 50);
        fans.TripToAuto(); // el límite o el vigilante volvieron a automático
        Check(curve.Tick(Snap(88, 70)) == FanCurveController.Change.Paused, "si otro vuelve a automático, la curva se pausa");
        Check(curve.Tick(Snap(81, 60)) == FanCurveController.Change.None && !fans.ManualActive,
            $"no se reanuda hasta bajar {10} °C del límite de CPU ({FanGuard.MaxCpuTempManual - 10} °C)");
        Check(curve.Tick(Snap(70, 76)) == FanCurveController.Change.None && !fans.ManualActive,
            $"ni del de GPU ({FanGuard.MaxGpuTempManual - 10} °C)");
        var resumed = curve.Tick(Snap(70, 60));
        Check(resumed == FanCurveController.Change.Resumed && fans.ManualActive && Last(fans) == "manual 70/60",
            "con fresco se reanuda sola: " + Last(fans));
        (fans, curve) = Started(55, 50);
        fans.TripToAuto();
        curve.Tick(Snap(88, 70));
        curve.HoldSpeed = true;
        Check(curve.Tick(Snap(60, 50)) == FanCurveController.Change.None && !fans.ManualActive,
            "con el EC sospechoso no se reanuda (el fresco saldría de un sensor que no es fiable)");

        // ── Fallo al escribir ──────────────────────────────────────
        (fans, curve) = Started(55, 50);
        fans.FailWrites = true;
        Check(curve.Tick(Snap(70, 50)) == FanCurveController.Change.Failed && !fans.ManualActive && curve.Active is null,
            "si el firmware rechaza una velocidad: automático y la curva se para");

        // ── Cambiar de curva sin escribir ──────────────────────────
        (fans, curve) = Started(55, 50);
        var other = new CurveSet("Otra", new([(50, 60), (80, 100)]), new([(40, 60), (75, 100)]));
        curve.Replace(other);
        Check(curve.Active == other && fans.Writes.Count == 0, "Replace cambia la curva sin escribir nada");
        curve.Tick(Snap(55, 50));
        Check(curve.CpuPercent == 50, $"y en la siguiente lectura va hacia la nueva con los pasos de siempre: {curve.CpuPercent} %");

        // ── Límites del modo manual (ManualTempCheck) ──────────────
        var g = new ManualTempCheck();
        Check(g.Check(89, 84, false) == ManualTempCheck.Result.Ok, "89/84 °C: bien");
        Check(g.Check(90, 40, false) == ManualTempCheck.Result.TooHot && g.AtLimit, "CPU a 90 °C: al 100 %");
        Check(g.Check(95, 40, false) == ManualTempCheck.Result.Hold, "sigue caliente: se queda al 100 % (sin volver a escribir)");
        Check(g.Check(85, 40, false) == ManualTempCheck.Result.Hold, "a 85 °C aún no baja (tiene que bajar de 80)");
        Check(g.Check(80, 40, false) == ManualTempCheck.Result.Hold, "a 80 °C tampoco");
        Check(g.Check(79, 80, false) == ManualTempCheck.Result.Hold, "CPU fresca pero GPU a 80 °C: sigue (la GPU tiene que bajar de 75)");
        Check(g.Check(79, 74, false) == ManualTempCheck.Result.Cooled && !g.AtLimit, "CPU <80 y GPU <75: vuelve la velocidad de antes");
        Check(g.Check(79, 74, false) == ManualTempCheck.Result.Ok, "y después, normal");
        Check(g.Check(91, 40, false) == ManualTempCheck.Result.TooHot, "otro pico: al 100 % otra vez");
        g = new ManualTempCheck();
        Check(g.Check(50, 85, false) == ManualTempCheck.Result.TooHot, "GPU a 85 °C: al 100 %");
        g = new ManualTempCheck();
        Check(g.Check(null, 85, false) == ManualTempCheck.Result.TooHot, "una temperatura alta manda aunque falte la otra");
        g = new ManualTempCheck();
        g.Check(92, 50, false);
        Check(g.Check(null, 50, false) == ManualTempCheck.Result.Hold && g.AtLimit, "en el límite, una lectura sin temperatura: se queda al 100 %");
        Check(g.Check(null, 50, false) == ManualTempCheck.Result.Unknown && !g.AtLimit, "dos seguidas: automático (sin temperatura no se vigila)");
        g = new ManualTempCheck();
        g.Check(92, 50, false);
        Check(g.Check(60, 50, true) == ManualTempCheck.Result.Hold, "con el EC sospechoso no se sale del 100 % (el fresco no es fiable)");
        Check(g.Check(null, null, true) == ManualTempCheck.Result.Hold, "ni sin temperatura con el EC sospechoso");
        Check(g.Check(60, 50, false) == ManualTempCheck.Result.Cooled, "cuando el EC vuelve a ser fiable, sí");
        g = new ManualTempCheck();
        g.Check(92, 50, false);
        g.Reset();
        Check(!g.AtLimit && g.Check(92, 50, false) == ManualTempCheck.Result.TooHot,
            "Reset (al salir de manual o si falló el 100 %) hace que la siguiente lectura caliente lo intente otra vez");
        g = new ManualTempCheck();
        Check(g.Check(null, 50, false) == ManualTempCheck.Result.Ok, "una lectura sin temperatura: aún no (puede ser un fallo puntual)");
        Check(g.Check(60, null, false) == ManualTempCheck.Result.Unknown, "dos seguidas: automático (antes contaba como 0 °C)");
        g = new ManualTempCheck();
        g.Check(null, 50, false);
        g.Check(60, 50, false);
        Check(g.Check(null, 50, false) == ManualTempCheck.Result.Ok, "una lectura completa pone la cuenta a cero");
        g = new ManualTempCheck();
        g.Check(null, null, true);
        Check(g.Check(null, null, true) == ManualTempCheck.Result.Ok, "con el EC sospechoso, sin temperatura no se fuerza automático");
        Check(g.Check(95, null, true) == ManualTempCheck.Result.TooHot, "pero una temperatura alta sí, aunque el EC sea sospechoso");
        g = new ManualTempCheck();
        g.Check(null, 50, false);
        g.Reset();
        Check(g.Check(null, 50, false) == ManualTempCheck.Result.Ok, "Reset (al salir de manual) empieza la cuenta de nuevo");

        // ── Las copias de Stubs.cs siguen cuadrando con el código ──
        string acer = File.ReadAllText(Src("Hardware/AcerWmi.cs"));
        var m = Regex.Match(acer, @"MinManualFanPercent\s*=\s*(\d+)");
        Check(m.Success && int.Parse(m.Groups[1].Value) == AcerWmi.MinManualFanPercent,
            $"MinManualFanPercent de Stubs.cs ({AcerWmi.MinManualFanPercent}) = el de AcerWmi.cs ({(m.Success ? m.Groups[1].Value : "?")})");

        Console.WriteLine(fails == 0 ? "\nTodo bien." : $"\n{fails} fallo(s).");
        return fails == 0 ? 0 : 1;
    }

    static string Src(string relative, [CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Coolant", relative);
}
