using Coolant.History;

static class T
{
    static int fails;
    static void Check(bool c, string m) { Console.WriteLine((c ? "ok   " : "FAIL ") + m); if (!c) fails++; }
    static readonly DateTime T0 = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    // Abrir, leer y cerrar: en Windows un archivo abierto no se puede reescribir ni borrar.
    static List<BlackBoxRecord> ReadFile(string path, int capacity)
    {
        using var b = new BlackBox(path, capacity);
        return b.ReadAll();
    }

    static int Main()
    {
        string dir = Path.Combine(Path.GetTempPath(), "coolant-bb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try { Run(dir); } finally { Directory.Delete(dir, true); }
        Streaks();
        Console.WriteLine(fails == 0 ? "\nTodo bien." : $"\n{fails} fallos.");
        return fails == 0 ? 0 : 1;
    }

    static void Run(string dir)
    {
        // ── Agregación: lecturas cada 2 s se resumen en filas de 10 s ──
        string p1 = Path.Combine(dir, "a.bin");
        var bb = new BlackBox(p1, capacity: 100);
        for (int i = 0; i < 10; i++) // 20 s = 2 tramos
            bb.Sample(T0.AddSeconds(i * 2), 50 + i, i == 3 ? null : 40, i * 10, 60.4, 2000 + i, null, 1, BlackBox.FanCurve, 45, 0);
        var rows = bb.ReadAll();
        Check(rows.Count == 2, $"20 s de lecturas cada 2 s = 2 filas ({rows.Count})");
        var r0 = rows[0];
        Check(r0.CpuTemp == 54 && r0.GpuTemp == 40, $"temperatura = máximo del tramo (CPU {r0.CpuTemp}, GPU {r0.GpuTemp})");
        Check(r0.CpuLoad == 20, $"uso = media del tramo (0,10,20,30,40 → 20): {r0.CpuLoad}");
        Check(r0.Ram == 60 && r0.CpuRpm == 2004 && r0.GpuRpm == BlackBoxRecord.NoRpm, "RAM redondeada, RPM máx, sin RPM GPU = sin dato");
        Check(r0.Has(BlackBox.FlagStart) && !rows[1].Has(BlackBox.FlagStart), "solo la primera fila lleva la marca de inicio");
        Check(r0.FanMode == BlackBox.FanCurve && r0.FanPercent == 45 && r0.Profile == 1, "modo de ventiladores, % y perfil");
        Check(r0.Time == (uint)new DateTimeOffset(T0).ToUnixTimeSeconds(), "hora del tramo");

        // ── Escritura y reapertura (sobrevive a cerrar Coolant) ──
        bb.Dispose();
        using var bb2 = new BlackBox(p1, capacity: 100);
        rows = bb2.ReadAll();
        Check(rows.Count == 2 && rows[1].CpuTemp == 59, $"tras cerrar y abrir siguen las 2 filas ({rows.Count})");
        Check(new FileInfo(p1).Length == 32 + 100 * 16, "tamaño fijo: cabecera + capacidad × 16 bytes");

        // ── Sin datos: 255 ──
        bb2.Sample(T0.AddSeconds(100), null, null, null, null, null, null, null, BlackBox.FanAuto, null, BlackBox.FlagNitroSense);
        bb2.Flush(closeBucket: true);
        rows = bb2.ReadAll();
        var rn = rows[^1];
        Check(rn.CpuTemp == 255 && rn.CpuLoad == 255 && rn.Ram == 255 && rn.Profile == 255 && rn.FanPercent == 255 && rn.Has(BlackBox.FlagNitroSense),
            "fila sin lecturas (NitroSense abierto): todo 'sin dato' y la marca");
        bb2.Dispose();

        // ── Anillo: nunca crece y guarda las más nuevas ──
        string p2 = Path.Combine(dir, "b.bin");
        var ring = new BlackBox(p2, capacity: 50);
        int flushes = 0;
        for (int i = 0; i < 173; i++)
            if (ring.Sample(T0.AddSeconds(i * 10), i % 100, 30, 5, 50, null, null, null, 0, null, 0)) { ring.Flush(false); flushes++; }
        ring.Dispose();
        rows = ReadFile(p2, capacity: 50);
        bool ordered = rows.Zip(rows.Skip(1)).All(z => z.Second.Time == z.First.Time + 10);
        Check(rows.Count == 50 && ordered && rows[^1].CpuTemp == 72, $"173 filas en un anillo de 50: quedan las 50 últimas, en orden ({rows.Count}, última {rows[^1].CpuTemp})");
        Check(new FileInfo(p2).Length == 32 + 50 * 16, "el archivo no crece");
        Check(flushes > 20 && flushes < 30, $"escribe cada ~6 filas (1 min), no en cada lectura: {flushes} escrituras para 173 filas");

        // ── Archivo dañado o de otra capacidad: empieza de cero sin romper nada ──
        File.WriteAllBytes(p2, new byte[] { 1, 2, 3 });
        var bad = new BlackBox(p2, capacity: 50);
        Check(bad.ReadAll().Count == 0, "archivo dañado: se empieza vacío");
        bad.Sample(T0, 60, 50, 10, 50, null, null, null, 0, null, 0);
        bad.Dispose();
        Check(ReadFile(p2, capacity: 50).Count == 1, "y vuelve a escribir bien");
        Check(ReadFile(p2, capacity: 60).Count == 0, "otra capacidad: se rehace");

        // ── 48 h reales: tamaño ──
        Check(BlackBox.DefaultCapacity == 17280 && 32 + 17280 * 16 < 280_000, "48 h a una fila cada 10 s = 17 280 filas, ~270 KB");

        // ── Marca al volver de suspensión ──
        string p3 = Path.Combine(dir, "c.bin");
        var s = new BlackBox(p3, 100);
        s.Sample(T0, 50, 40, 1, 1, null, null, null, 0, null, 0);
        s.Sample(T0.AddSeconds(10), 50, 40, 1, 1, null, null, null, 0, null, 0);
        s.MarkStart();
        s.Sample(T0.AddSeconds(600), 50, 40, 1, 1, null, null, null, 0, null, 0);
        rows = s.ReadAll();
        Check(rows.Count == 3 && !rows[1].Has(BlackBox.FlagStart) && rows[2].Has(BlackBox.FlagStart), "MarkStart marca la siguiente fila");
        // ── Releer en el mismo buffer (la vista relee cada minuto sin crear arrays nuevos) ──
        BlackBoxRecord[]? buf = null;
        int n1 = s.ReadInto(ref buf);
        var first = buf;
        s.Sample(T0.AddSeconds(620), 51, 40, 1, 1, null, null, null, 0, null, BlackBox.FlagReadError);
        int n2 = s.ReadInto(ref buf);
        Check(n1 == 3 && n2 == 4 && ReferenceEquals(first, buf), $"ReadInto reutiliza el buffer ({n1} → {n2} filas, mismo array)");
        Check(buf![3].Has(BlackBox.FlagReadError) && buf[3].CpuTemp == 51, "la fila en curso también sale, con su marca");

        // ── Cerrar dos veces no rompe nada y, cerrado, no vuelve a abrir el archivo ──
        s.Dispose();
        s.Dispose();
        long len = new FileInfo(p3).Length;
        s.Sample(T0.AddSeconds(700), 50, 40, 1, 1, null, null, null, 0, null, 0);
        s.Flush(closeBucket: true);
        Check(new FileInfo(p3).Length == len && ReadFile(p3, 100).Count == 4, "tras cerrar no escribe más (ProcessExit tardío)");

        // ── Anillo dando la vuelta con lecturas a trozos (más de 256 filas, cruzando el final del archivo) ──
        string p4 = Path.Combine(dir, "d.bin");
        var big = new BlackBox(p4, capacity: 1000);
        for (int i = 0; i < 2600; i++)
            if (big.Sample(T0.AddSeconds(i * 10), i % 90 + 10, 30, 5, 50, null, null, null, 0, null, 0)) big.Flush(false);
        big.Dispose();
        rows = ReadFile(p4, capacity: 1000);
        bool seq = rows.Zip(rows.Skip(1)).All(z => z.Second.Time == z.First.Time + 10);
        Check(rows.Count == 1000 && seq && rows[0].Time == (uint)new DateTimeOffset(T0.AddSeconds(1600 * 10)).ToUnixTimeSeconds(),
            $"2600 filas en un anillo de 1000: las 1000 últimas, seguidas y en orden ({rows.Count})");

        // ── Archivo que no se puede escribir: avisa una vez, no revienta y no acumula en memoria ──
        string blocked = Path.Combine(dir, "bloqueado.bin");
        Directory.CreateDirectory(blocked); // un directorio con ese nombre: abrirlo como archivo falla
        var bx = new BlackBox(blocked, 100);
        int warnings = 0;
        bx.Failed += _ => warnings++;
        bool threw = false;
        try
        {
            for (int i = 0; i < 40; i++)
                if (bx.Sample(T0.AddSeconds(i * 10), 50, 40, 1, 1, null, null, null, 0, null, 0)) bx.Flush(false);
            bx.Dispose();
        }
        catch (Exception) { threw = true; }
        Check(!threw && warnings == 1 && bx.ReadAll().Count <= 2, $"sin poder escribir: {warnings} aviso, sin excepciones, nada acumulado");

        // ── CSV ──
        string csv = HistoryCsv.Build(rows.Take(2).ToList(), p => "Equilibrado");
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Check(lines.Length == 3 && lines[0].StartsWith("hora;cpu_c;") && lines[1].Split(';').Length == 15, "CSV: cabecera y 15 columnas por fila");
    }

    // ── Ratos en el límite (pestaña Historial) ──────────────────
    static void Streaks()
    {
        uint t0 = (uint)new DateTimeOffset(T0).ToUnixTimeSeconds();
        BlackBoxRecord R(int i, int cpu) => new(t0 + (uint)(i * 10), cpu == -1 ? BlackBoxRecord.None : (byte)cpu, 50, 10, 50,
            BlackBoxRecord.NoRpm, BlackBoxRecord.NoRpm, BlackBoxRecord.None, BlackBox.FanAuto, BlackBoxRecord.None, 0);
        var rows = new[] { R(0, 70), R(1, 92), R(2, 95), R(3, 80), R(4, 91), R(5, 75) };
        var (n, longest) = HotStreaks.Cpu(rows, 0, 90, 45);
        Check(n == 2 && longest == 20, $"dos picos, el más largo ≤20 s ({n}, {longest} s)");
        (n, longest) = HotStreaks.Cpu(rows, 3, 90, 45);
        Check(n == 1 && longest == 10, $"desde una fila: solo cuenta lo de después ({n}, {longest} s)");
        rows = [R(0, 92), R(10, 93)]; // 100 s entre las dos: hueco
        (n, longest) = HotStreaks.Cpu(rows, 0, 90, 45);
        Check(n == 2 && longest == 10, $"un hueco corta el rato ({n}, {longest} s)");
        rows = [R(0, 92), R(1, -1), R(2, 93)];
        (n, _) = HotStreaks.Cpu(rows, 0, 90, 45);
        Check(n == 2, $"una fila sin temperatura también lo corta ({n})");
        (n, longest) = HotStreaks.Cpu([R(0, 60), R(1, 89)], 0, 90, 45);
        Check(n == 0 && longest == 0, "sin llegar a 90 °C: nada");
    }
}
