using Coolant.Hardware;
using R = Coolant.Hardware.ManualTempCheck.Result;

static class T
{
    static int fails;
    static void Check(bool c, string m) { Console.WriteLine((c ? "ok   " : "FAIL ") + m); if (!c) fails++; }

    static SensorSnapshot Snap(int? cpu, int? gpu, FanMode mode = FanMode.Manual) => new(cpu, gpu, null, null, null, (mode, mode));
    static string New(AcerWmi w) { string s = string.Join(" ", w.Writes); w.Writes.Clear(); return s; }

    // Cada FanGuard se apunta a los eventos de la app: al simular un cierre solo tiene que quedar el de esa prueba.
    static FanGuard? last;
    static FanGuard Guard(AcerWmi w)
    {
        last?.Dispose();
        return last = new FanGuard(w);
    }

    static (AcerWmi Wmi, FanGuard Fans) Manual(int percent)
    {
        var w = new AcerWmi();
        var f = Guard(w);
        f.SetManual(percent);
        w.Writes.Clear();
        return (w, f);
    }

    static int Main()
    {
        // ── Respuesta del firmware ─────────────────────────────────
        ulong both = (3ul << 8) | (3ul << 14);
        Check(FanModeReply.Decode(both) == (FanMode.Manual, FanMode.Manual), "modo: manual en los dos");
        Check(FanModeReply.Decode((1ul << 8) | (1ul << 14)) == (FanMode.Auto, FanMode.Auto), "modo: automático en los dos");
        Check(FanModeReply.IsUnknown(FanModeReply.Decode(both | 0x01)), "con byte de error no se cree nada de lo demás");
        Check(!FanModeReply.IsUnknown((FanMode.Auto, FanMode.Unknown)), "si uno de los dos contesta, se sabe");

        // ── Límite de temperatura, con el FanGuard de verdad ───────
        var (w, f) = Manual(30);
        Check(f.CheckTemperatures(Snap(95, 50)) == R.TooHot && New(w) == "100/100" && f.AtLimit, "95 °C en Manual al 30 %: 100 %");
        Check(f.SetSpeeds(40, 40) && New(w) == "", "en el límite, una velocidad nueva se apunta y no se escribe");
        Check(f.CheckTemperatures(Snap(79, 50)) == R.Cooled && New(w) == "40/40", "al bajar de 80 °C: la velocidad pedida");
        (w, f) = Manual(30);
        w.RejectSpeed = true;
        f.CheckTemperatures(Snap(95, 50));
        Check(New(w) == "auto" && !f.ManualActive, "si no deja poner el 100 %: automático");
        (w, f) = Manual(30);
        w.Throw = true;
        f.CheckTemperatures(Snap(95, 50));
        Check(f.ManualActive, "si tampoco vuelve a automático: sigue vigilando");
        w.Throw = false;
        Check(f.CheckTemperatures(Snap(95, 50)) == R.TooHot && New(w) == "100/100", "y en la siguiente lectura lo vuelve a intentar");

        // ── El firmware no dice el modo (hallazgo 2 de la revisión de la 1.4.0) ──
        (w, f) = Manual(30);
        bool dropped = false;
        for (int i = 0; i < 10; i++) dropped |= f.SyncWithFirmware(Snap(60, 50, FanMode.Unknown));
        Check(!dropped && f.ManualActive, "diez lecturas de modo con error: sigue vigilando");
        f.CheckTemperatures(Snap(95, 50));
        Check(New(w) == "100/100", "y a 95 °C sube al 100 %");
        (w, f) = Manual(30);
        Check(!f.SyncWithFirmware(Snap(60, 50, FanMode.Auto)) && f.SyncWithFirmware(Snap(60, 50, FanMode.Auto)) && !f.ManualActive,
            "dos lecturas de automático de verdad: deja de considerarse en manual");

        // ── Pasar a manual y fallar a medias ───────────────────────
        w = new AcerWmi { RejectSpeed = true };
        f = Guard(w);
        Check(!f.SetManual(50) && !f.ManualActive && New(w) == "manual auto", "acepta manual pero no la velocidad: vuelve a automático");
        w = new AcerWmi { RejectSpeed = true, RejectAuto = true };
        f = Guard(w);
        int launches = FanWatchdog.Launches;
        Check(!f.SetManual(50) && f.ManualActive && FanWatchdog.Launches > launches, "y si tampoco vuelve: queda vigilado, con vigilante");
        (w, f) = Manual(30);
        w.Throw = true;
        Check(!f.SetSpeeds(50, 50), "un error al cambiar la velocidad no se escapa (antes cerraba Coolant desde la curva)");

        // ── Curva con el FanGuard de verdad ────────────────────────
        w = new AcerWmi();
        f = Guard(w);
        var curve = new FanCurveController(f);
        curve.Start(CurveStore.Presets[1], Snap(60, 50));
        New(w);
        curve.Stop(); f.RestoreAuto(); New(w); // lo que hace TrayContext al dormir
        Check(curve.Tick(Snap(50, 40, FanMode.Auto)) == FanCurveController.Change.None && New(w) == "", "tras dormir, la curva no vuelve sola");
        curve.Start(CurveStore.Presets[1], Snap(60, 50));
        w.Throw = true;
        Check(curve.Tick(Snap(85, 50)) == FanCurveController.Change.Failed && f.ManualActive, "la curva falla y no hay vuelta a automático: sigue vigilado");

        // ── Cierre por error ───────────────────────────────────────
        (w, f) = Manual(30);
        MessageBox.WhileOpen = () => Check(!f.SetManual(60), "con el aviso de error abierto no se vuelve a poner el manual");
        Application.Crash();
        MessageBox.WhileOpen = null;
        Check(New(w) == "auto" && MessageBox.Last.Contains("están en automático"), "error inesperado: automático, y lo dice");
        (w, f) = Manual(30);
        w.RejectAuto = true;
        Application.Crash();
        Check(MessageBox.Last.Contains("No he podido"), "si no vuelve a automático, el aviso no dice que sí");
        (w, f) = Manual(30);
        Microsoft.Win32.SystemEvents.End();
        Check(New(w) == "auto", "al cerrar sesión: automático");

        // ── Cerrojo del firmware ───────────────────────────────────
        using (FirmwareGate.Enter()) { }
        using (FirmwareGate.Enter()) { }
        Check(true, "libre: se entra y se sale");
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var stuck = new Thread(() => { using (FirmwareGate.Enter()) { held.Set(); release.Wait(); } });
        stuck.Start();
        held.Wait();
        Check(Busy(50, 10_000, out double ms) && ms is >= 40 and < 2000, $"con una consulta que no termina: falla al agotar la espera ({ms:F0} ms)");
        Check(Busy(5000, 10, out ms) && ms < 1000, $"si ya se da por atascada: falla sin esperar ({ms:F0} ms)");
        release.Set();
        stuck.Join();
        Check(!Busy(50, 10_000, out _), "cuando termina, se puede volver a consultar");

        Console.WriteLine(fails == 0 ? "\nTodo bien." : $"\n{fails} fallo(s).");
        return fails == 0 ? 0 : 1;
    }

    static bool Busy(int waitMs, int stuckMs, out double ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try { using (FirmwareGate.Enter(waitMs, stuckMs)) return false; }
        catch (FirmwareBusyException) { return true; }
        finally { ms = sw.Elapsed.TotalMilliseconds; }
    }
}
