using Coolant.Hardware;
using Coolant.UI;

static class T
{
    static int fails;
    static void Check(bool c, string m) { Console.WriteLine((c ? "ok   " : "FAIL ") + m); if (!c) fails++; }
    static List<(int, int)> Equilibrada() => [(55, 30), (68, 40), (78, 55), (84, 75), (88, 100)];
    static string S(List<(int T, int P)> l) => string.Join(" ", l.Select(p => $"{p.T}/{p.P}"));

    static int Main()
    {
        // ── Editor de curvas ─────────────────────────────────────
        var c = Equilibrada();
        Check(CurveEdit.MovePoint(c, 1, 65.4, 44.6, 30) && c[1] == (65, 45), "mueve y redondea: " + S(c));
        c = Equilibrada();
        CurveEdit.MovePoint(c, 1, 99, 99, 30);
        Check(c[1] == (76, 55), "no pasa al vecino de la derecha (78-2 °C, 55 %): " + S(c));
        c = Equilibrada();
        CurveEdit.MovePoint(c, 2, 10, 0, 30);
        Check(c[2] == (70, 40), "no pasa al vecino de la izquierda (68+2 °C, 40 %): " + S(c));
        c = Equilibrada();
        CurveEdit.MovePoint(c, 0, 0, 0, 30);
        Check(c[0] == (30, 30), "primer punto: mínimo 30 °C y 30 % del firmware: " + S(c));
        c = Equilibrada();
        CurveEdit.MovePoint(c, 4, 200, 200, 30);
        Check(c[4] == (100, 100), "último punto: máximo 100 °C y 100 %: " + S(c));
        c = Equilibrada();
        Check(!CurveEdit.MovePoint(c, 2, 78.2, 54.8, 30), "sin cambio real no cuenta como cambio");
        Check(!CurveEdit.MovePoint(c, 9, 50, 50, 30), "índice fuera de rango: nada");
        c = [(60, 40), (61, 50), (62, 100)];
        CurveEdit.MovePoint(c, 1, 70, 45, 30);
        Check(c[1] == (61, 45), "vecinos sin hueco (curvas.json a mano): la temperatura no se mueve, la velocidad sí: " + S(c));
        c = Equilibrada();
        for (int i = 0; i < 200; i++) CurveEdit.MovePoint(c, i % 5, (i * 37) % 120, (i * 53) % 130, 30);
        bool mono = true;
        for (int i = 1; i < c.Count; i++) mono &= c[i].Item1 >= c[i - 1].Item1 + CurveEdit.MinGap && c[i].Item2 >= c[i - 1].Item2;
        Check(mono && c.All(p => p.Item2 >= 30), "200 arrastres al azar: sigue ordenada, nunca baja y nunca <30 %: " + S(c));
        Check(CurveEdit.FullSpeedFrom(Equilibrada()) == 88, "Equilibrada llega al 100 % a 88 °C");
        Check(CurveEdit.FullSpeedFrom([(50, 30), (90, 80)]) is null, "curva que no llega al 100 %: null");

        // ── Detector de EC colgado ────────────────────────────────
        var t0 = new DateTime(2026, 12, 8, 21, 30, 0);
        EcHangDetector.Change Feed(EcHangDetector d, int secs, int? cpu, int? gpu, double use, int? rpm = 2600)
        {
            var last = EcHangDetector.Change.None;
            for (int s2 = 0; s2 <= secs; s2 += 2)
            {
                var ch = d.Update(new SensorSnapshot(cpu, gpu, rpm, rpm, null, (FanMode.Auto, FanMode.Auto)), use, false, t0.AddSeconds(s2));
                if (ch != EcHangDetector.Change.None) last = ch;
            }
            return last;
        }
        var d1 = new EcHangDetector();
        Check(Feed(d1, 40, 25, 59, 4) == EcHangDetector.Change.Suspected, "2.º cuelgue (CPU 25 °C, 4 % de uso, GPU 59 °C): salta: " + d1.Reason);
        var d2 = new EcHangDetector();
        Check(Feed(d2, 20, 25, 59, 4) == EcHangDetector.Change.None, "CPU 25 °C solo 20 s: aún no salta (pide 30 s)");
        var d3 = new EcHangDetector();
        Check(Feed(d3, 120, 38, 0, 3) == EcHangDetector.Change.None, "reposo frío (CPU 38 °C, 3 %, GPU apagada): no salta");
        var d4 = new EcHangDetector();
        Check(Feed(d4, 40, 25, 45, 69, 0) == EcHangDetector.Change.Suspected, "1.er cuelgue (CPU 25 °C, 69 %, 0 rpm): salta: " + d4.Reason);
        var d5 = new EcHangDetector();
        Feed(d5, 40, 25, 59, 4);
        Check(Feed(d5, 4, 45, 59, 4) == EcHangDetector.Change.Cleared && !d5.Suspected, "se resuelve con la CPU a 45 °C dos lecturas");
        var d6 = new EcHangDetector();
        Check(Feed(d6, 120, 32, 50, 10) == EcHangDetector.Change.None, "CPU 32 °C con poco uso: no salta (umbral 30)");

        // ── Gota de la bandeja (color por temperatura) ──────────
        static TrayHeat.Level Run(params (int? cpu, int? gpu)[] reads)
        {
            var h = new TrayHeat();
            foreach (var (cpu, gpu) in reads) h.Update(cpu, gpu, alert: false);
            return h.Current;
        }
        Check(Run((45, 0), (48, 0)) == TrayHeat.Level.Normal, "reposo (CPU 45-48 °C, GPU apagada): gota normal");
        Check(Run((49, 40), (90, 40)) == TrayHeat.Level.Normal, "una ráfaga suelta de 90 °C (media 69,5 con la anterior): normal...");
        Check(Run((50, 40), (91, 40)) == TrayHeat.Level.Warm, "...con media 70,5: templada, no roja");
        Check(Run((88, 60), (89, 60)) == TrayHeat.Level.Critical, "CPU 88-89 °C sostenida: muy caliente");
        Check(Run((60, 76), (60, 76)) == TrayHeat.Level.Hot, "GPU 76 °C: caliente aunque la CPU esté fresca");
        Check(Run((72, 50), (72, 50), (68, 50), (68, 50)) == TrayHeat.Level.Warm, "baja a 68 °C (umbral 70 - 3 = 67): sigue templada");
        Check(Run((72, 50), (72, 50), (66, 50), (66, 50)) == TrayHeat.Level.Normal, "baja a 66 °C: vuelve a normal");
        Check(Run((85, 50), (85, 50), (null, 50)) == TrayHeat.Level.Normal, "sin temperatura de CPU no se queda con la vieja");
        var ha = new TrayHeat();
        ha.Update(25, 59, alert: true);
        Check(ha.Current == TrayHeat.Level.Alert, "EC colgado: gota de alerta");
        Check(ha.Update(50, 50, alert: false) && ha.Current == TrayHeat.Level.Normal, "se resuelve: vuelve a la franja real");
        var hr = new TrayHeat();
        hr.Update(90, 80, false); hr.Update(90, 80, false); hr.Reset();
        Check(hr.Current == TrayHeat.Level.Normal, "Reset (NitroSense abierto): gota normal");

        Console.WriteLine(fails == 0 ? "\nTodo bien." : $"\n{fails} fallos.");
        return fails == 0 ? 0 : 1;
    }
}
