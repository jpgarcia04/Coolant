using Coolant.Hardware;
using V = Coolant.Hardware.FanModeMemory.Verdict;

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

        // ── Volver a poner el modo recordado ──────────────────────
        V Chk(string mode, bool ctl = false, bool busy = false, bool ec = false, int? cpu = 50, int? gpu = 45) =>
            FanModeMemory.Check(mode, ctl, busy, ec, cpu, gpu, 90, 85);
        Check(Chk("Auto") == V.Skip, "modo Auto: no hay nada que poner");
        Check(Chk("Curve") == V.Restore, "curva, en calma: se pone");
        Check(Chk("Manual") == V.Restore, "manual, en calma: se pone");
        Check(Chk("Manual", ctl: true) == V.Skip, "Coolant ya controla los ventiladores: nada");
        Check(Chk("Curve", busy: true) == V.Wait, "NitroSense abierto o suspensión: espera");
        Check(Chk("Curve", ec: true) == V.Wait, "EC sospechoso: espera");
        Check(Chk("Curve", cpu: null) == V.Wait, "falta la temperatura de la CPU: espera");
        Check(Chk("Curve", cpu: 80) == V.Wait, "CPU a 80 °C (límite 90 - 10): espera");
        Check(Chk("Curve", cpu: 79) == V.Restore, "CPU a 79 °C: se pone");
        Check(Chk("Manual", gpu: 75) == V.Wait, "GPU a 75 °C (límite 85 - 10): espera");
        Check(Chk("Manual", gpu: 0) == V.Restore, "GPU a 0 °C (NVIDIA apagada): se pone");
        Check(Chk("raro") == V.Skip, "valor desconocido en settings.json: nada");

        Console.WriteLine(fails == 0 ? "\nTodo bien." : $"\n{fails} fallos.");
        return fails == 0 ? 0 : 1;
    }
}
