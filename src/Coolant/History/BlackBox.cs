using System.Buffers.Binary;

namespace Coolant.History;

/// <summary>
/// Una fila de la caja negra: 10 s resumidos en 16 bytes. "Sin dato" = 255 (o 0xFFFF en las RPM).
/// Temperaturas y RPM son el máximo de esos 10 s (lo que importa en un pico); el uso de CPU, la media.
/// </summary>
public readonly record struct BlackBoxRecord(
    uint Time,        // segundos Unix (UTC) del inicio del tramo de 10 s
    byte CpuTemp, byte GpuTemp,
    byte CpuLoad,     // % de uso de CPU (Windows, GetSystemTimes)
    byte Ram,         // % de RAM física en uso (Windows)
    ushort CpuRpm, ushort GpuRpm, // solo con la ventana abierta (con ella cerrada no se leen)
    byte Profile,     // valor del firmware (PerformanceProfile); solo si se leyó en ese tramo (ventana abierta)
    byte FanMode,     // BlackBox.Fan*: lo que hacía Coolant con los ventiladores
    byte FanPercent,  // % que mandaba Coolant (manual o curva, el mayor de CPU/GPU); 255 en automático
    byte Flags)       // BlackBox.Flag*
{
    public const int Size = 16;
    public const byte None = 255;
    public const ushort NoRpm = 0xFFFF;

    public DateTime LocalTime => DateTimeOffset.FromUnixTimeSeconds(Time).LocalDateTime;
    public bool Has(byte flag) => (Flags & flag) != 0;

    public void Write(Span<byte> b)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(b, Time);
        b[4] = CpuTemp; b[5] = GpuTemp; b[6] = CpuLoad; b[7] = Ram;
        BinaryPrimitives.WriteUInt16LittleEndian(b[8..], CpuRpm);
        BinaryPrimitives.WriteUInt16LittleEndian(b[10..], GpuRpm);
        b[12] = Profile; b[13] = FanMode; b[14] = FanPercent; b[15] = Flags;
    }

    public static BlackBoxRecord Read(ReadOnlySpan<byte> b) => new(
        BinaryPrimitives.ReadUInt32LittleEndian(b), b[4], b[5], b[6], b[7],
        BinaryPrimitives.ReadUInt16LittleEndian(b[8..]), BinaryPrimitives.ReadUInt16LittleEndian(b[10..]),
        b[12], b[13], b[14], b[15]);
}

/// <summary>
/// Caja negra (1.1): anota cada 10 s lo que Coolant YA lee (temperaturas, y RPM/perfil si la ventana está abierta) y lo
/// que ya sabe de Windows (uso de CPU, RAM), más lo que hacía Coolant (modo de ventiladores, aviso de EC, pausa por
/// NitroSense). **No hace ninguna consulta al firmware**: solo recibe lo que TrayContext ya tiene.
///
/// Archivo: historial.bin, de tamaño fijo (cabecera de 32 bytes + 17 280 filas de 16 bytes = 270 KB, 48 h a una fila
/// cada 10 s). Es un anillo: la fila nueva pisa la más vieja, así que nunca crece. En memoria solo se guardan las filas
/// que faltan por escribir (como mucho unas pocas); se escriben cada minuto, fuera del hilo de la interfaz, y también
/// al suspender, al salir y cuando salta el aviso de EC colgado. Un corte de luz pierde como mucho el último minuto.
/// La vista Historial lee el archivo solo cuando se abre.
/// </summary>
public sealed class BlackBox : IDisposable
{
    public const byte FanAuto = 0, FanManual = 1, FanCurve = 2, FanCurvePaused = 3;
    public const byte FlagEcSuspect = 1;  // aviso de EC colgado activo
    public const byte FlagNitroSense = 2; // Coolant apartado porque la ventana de NitroSense estaba abierta (sin lecturas)
    public const byte FlagFull = 4;       // lectura completa (ventana abierta): RPM y perfil son de ese momento
    public const byte FlagStart = 8;      // primera fila tras arrancar Coolant o volver de suspensión
    public const byte FlagReadError = 16; // la consulta al firmware falló (excepción de WMI): sin temperaturas

    public const int BucketSeconds = 10;
    public const int DefaultCapacity = 48 * 3600 / BucketSeconds; // 17 280
    private const int HeaderSize = 32;
    private const uint Magic = 0x58424C43; // "CLBX"
    private const ushort Version = 1;
    private const int FlushEvery = 6;      // filas (1 min)

    private readonly string _path;
    private readonly int _capacity;
    private readonly object _gate = new();      // filas pendientes y tramo en curso
    private readonly object _fileGate = new();  // archivo (una sola escritura o lectura a la vez)
    private readonly List<BlackBoxRecord> _pending = new();
    private FileStream? _file;
    private int _next, _count; // posición de la siguiente fila y filas válidas en el archivo
    // Si el archivo no se puede escribir (disco lleno, otro programa lo bloquea), se reintenta a los 10 min; mientras,
    // las filas se descartan (nada se acumula en memoria) y solo se avisa la primera vez.
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);
    private DateTime _retryAt;
    private bool _warned;
    private bool _disposed;    // tras cerrar no se vuelve a abrir el archivo (ProcessExit puede llegar después)
    private Task? _flushTask;

    // Tramo de 10 s en curso
    private long _bucket = -1;
    private int _cpuT = -1, _gpuT = -1, _cpuRpm = -1, _gpuRpm = -1, _loadN;
    private double _loadSum;
    private byte _ram = BlackBoxRecord.None, _profile = BlackBoxRecord.None, _fanMode, _fanPct = BlackBoxRecord.None, _flags;
    private bool _markStart = true;

    // Para el resumen de coolant.log
    private int _rowsWritten, _writes, _failures;
    private double _maxWriteMs;

    public BlackBox(string path, int capacity = DefaultCapacity)
    {
        _path = path;
        _capacity = capacity;
    }

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Coolant", "historial.bin");

    public string FilePath => _path;

    /// <summary>La próxima fila llevará la marca de inicio (al volver de suspensión).</summary>
    public void MarkStart() { lock (_gate) _markStart = true; }

    /// <summary>
    /// Una lectura de Coolant. Se llama en cada lectura (cada 2 o 10 s) con lo que ya se tiene. Devuelve true si hay
    /// filas suficientes para escribir (TrayContext entonces llama a <see cref="FlushInBackground"/>).
    /// </summary>
    public bool Sample(DateTime utcNow, int? cpuTemp, int? gpuTemp, double? cpuLoad, double? ramPercent,
        int? cpuRpm, int? gpuRpm, byte? profile, byte fanMode, int? fanPercent, byte flags)
    {
        long bucket = new DateTimeOffset(utcNow, TimeSpan.Zero).ToUnixTimeSeconds() / BucketSeconds;
        lock (_gate)
        {
            if (bucket != _bucket) { CloseBucket(); _bucket = bucket; }
            if (cpuTemp is int ct) _cpuT = Math.Max(_cpuT, ct);
            if (gpuTemp is int gt) _gpuT = Math.Max(_gpuT, gt);
            if (cpuRpm is int cr) _cpuRpm = Math.Max(_cpuRpm, cr);
            if (gpuRpm is int gr) _gpuRpm = Math.Max(_gpuRpm, gr);
            if (cpuLoad is double l) { _loadSum += l; _loadN++; }
            if (ramPercent is double r) _ram = ToByte(r);
            if (profile is byte p) _profile = p;
            _fanMode = fanMode;
            _fanPct = fanPercent is int fp ? ToByte(fp) : BlackBoxRecord.None;
            _flags |= flags;
            if (_markStart) { _flags |= FlagStart; _markStart = false; }
            return _pending.Count >= FlushEvery;
        }
    }

    private static byte ToByte(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 254);

    private BlackBoxRecord CurrentBucket() => new(
        (uint)(_bucket * BucketSeconds),
        _cpuT < 0 ? BlackBoxRecord.None : ToByte(_cpuT),
        _gpuT < 0 ? BlackBoxRecord.None : ToByte(_gpuT),
        _loadN == 0 ? BlackBoxRecord.None : ToByte(_loadSum / _loadN),
        _ram,
        _cpuRpm < 0 ? BlackBoxRecord.NoRpm : (ushort)Math.Min(_cpuRpm, 0xFFFE),
        _gpuRpm < 0 ? BlackBoxRecord.NoRpm : (ushort)Math.Min(_gpuRpm, 0xFFFE),
        _profile, _fanMode, _fanPct, _flags);

    private void CloseBucket()
    {
        if (_bucket < 0) return;
        _pending.Add(CurrentBucket());
        _bucket = -1;
        _cpuT = _gpuT = _cpuRpm = _gpuRpm = -1;
        _loadSum = 0; _loadN = 0;
        _ram = _profile = _fanPct = BlackBoxRecord.None;
        _flags = 0;
    }

    /// <summary>Escribe lo pendiente en un hilo aparte (si ya hay una escritura en marcha, no lanza otra).</summary>
    public void FlushInBackground()
    {
        lock (_gate)
        {
            if (_flushTask is { IsCompleted: false }) return;
            _flushTask = Task.Run(() => Flush(closeBucket: false));
        }
    }

    /// <summary>
    /// Escribe lo pendiente ya, en este hilo. Con <paramref name="closeBucket"/> también el tramo en curso (al salir o
    /// suspender, para no perderlo).
    /// </summary>
    public void Flush(bool closeBucket)
    {
        BlackBoxRecord[] rows;
        lock (_gate)
        {
            if (closeBucket) CloseBucket();
            if (_pending.Count == 0) return;
            rows = _pending.ToArray();
            _pending.Clear();
        }
        lock (_fileGate)
        {
            if (_disposed || DateTime.UtcNow < _retryAt) return;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                var f = OpenFile();
                // Si hay más filas que hueco (no debería), solo las últimas.
                int skip = Math.Max(0, rows.Length - _capacity);
                var buf = new byte[BlackBoxRecord.Size];
                for (int i = skip; i < rows.Length; i++)
                {
                    rows[i].Write(buf);
                    f.Position = HeaderSize + (long)_next * BlackBoxRecord.Size;
                    f.Write(buf);
                    _next = (_next + 1) % _capacity;
                    _count = Math.Min(_count + 1, _capacity);
                }
                WriteHeader(f);
                f.Flush();
                _rowsWritten += rows.Length - skip;
                _writes++;
                _maxWriteMs = Math.Max(_maxWriteMs, System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _retryAt = DateTime.UtcNow + RetryAfter;
                _failures++;
                _file?.Dispose();
                _file = null;
                if (!_warned) { _warned = true; Failed?.Invoke(ex.Message); }
            }
        }
    }

    /// <summary>El archivo no se pudo escribir (disco lleno, permisos). Solo la primera vez; se reintenta cada 10 min.</summary>
    public event Action<string>? Failed;

    /// <summary>Abre (o crea) el archivo. Si es de otra versión o está dañado, se empieza uno nuevo.</summary>
    private FileStream OpenFile()
    {
        if (_file is not null) return _file;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        // FileShare.Read: se puede copiar o leer con otro programa mientras Coolant está abierto.
        var f = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1);
        long expected = HeaderSize + (long)_capacity * BlackBoxRecord.Size;
        Span<byte> h = stackalloc byte[HeaderSize];
        bool ok = f.Length == expected && f.Read(h) == HeaderSize
                  && BinaryPrimitives.ReadUInt32LittleEndian(h) == Magic
                  && BinaryPrimitives.ReadUInt16LittleEndian(h[4..]) == Version
                  && BinaryPrimitives.ReadUInt16LittleEndian(h[6..]) == BlackBoxRecord.Size
                  && BinaryPrimitives.ReadUInt32LittleEndian(h[8..]) == (uint)_capacity;
        if (ok)
        {
            _next = (int)BinaryPrimitives.ReadUInt32LittleEndian(h[12..]);
            _count = (int)BinaryPrimitives.ReadUInt32LittleEndian(h[16..]);
            ok = _next >= 0 && _next < _capacity && _count >= 0 && _count <= _capacity;
        }
        if (!ok)
        {
            f.SetLength(0);
            f.SetLength(expected);
            _next = 0; _count = 0;
            WriteHeader(f);
        }
        return _file = f;
    }

    private void WriteHeader(FileStream f)
    {
        Span<byte> h = stackalloc byte[HeaderSize];
        h.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(h, Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(h[4..], Version);
        BinaryPrimitives.WriteUInt16LittleEndian(h[6..], BlackBoxRecord.Size);
        BinaryPrimitives.WriteUInt32LittleEndian(h[8..], (uint)_capacity);
        BinaryPrimitives.WriteUInt32LittleEndian(h[12..], (uint)_next);
        BinaryPrimitives.WriteUInt32LittleEndian(h[16..], (uint)_count);
        f.Position = 0;
        f.Write(h);
    }

    /// <summary>
    /// Todas las filas, de la más vieja a la más nueva: las del archivo más las pendientes y el tramo en curso. Para la
    /// vista Historial y la exportación. Reutiliza <paramref name="buffer"/> si ya tiene sitio (la vista relee cada
    /// minuto sin crear otro array de 270 KB cada vez) y lee el archivo a trozos de 4 KB, sin búferes grandes.
    /// Devuelve cuántas filas válidas quedan al principio del buffer.
    /// </summary>
    public int ReadInto(ref BlackBoxRecord[]? buffer)
    {
        int needed = _capacity + FlushEvery + 64; // archivo lleno + pendientes + tramo en curso, con margen
        if (buffer is null || buffer.Length < needed) buffer = new BlackBoxRecord[needed];
        int n = 0;
        lock (_fileGate)
        {
            try
            {
                if (!_disposed && DateTime.UtcNow >= _retryAt && (_file is not null || File.Exists(_path)))
                {
                    var f = OpenFile();
                    Span<byte> chunk = stackalloc byte[256 * BlackBoxRecord.Size];
                    int start = (_next - _count + _capacity) % _capacity;
                    int left = _count, pos = start;
                    while (left > 0)
                    {
                        int take = Math.Min(Math.Min(left, 256), _capacity - pos); // hasta el final del anillo y vuelta
                        f.Position = HeaderSize + (long)pos * BlackBoxRecord.Size;
                        f.ReadExactly(chunk[..(take * BlackBoxRecord.Size)]);
                        for (int i = 0; i < take; i++)
                        {
                            var r = BlackBoxRecord.Read(chunk[(i * BlackBoxRecord.Size)..]);
                            if (r.Time != 0) buffer[n++] = r;
                        }
                        left -= take;
                        pos = (pos + take) % _capacity;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException) { }
        }
        lock (_gate)
        {
            foreach (var r in _pending) if (n < buffer.Length) buffer[n++] = r;
            if (_bucket >= 0 && n < buffer.Length) buffer[n++] = CurrentBucket();
        }
        // Si el reloj de Windows se movió hacia atrás, el anillo puede quedar desordenado.
        for (int i = 1; i < n; i++)
            if (buffer[i].Time < buffer[i - 1].Time) { Array.Sort(buffer, 0, n, TimeOrder.Instance); break; }
        return n;
    }

    /// <summary>Lo mismo que <see cref="ReadInto"/>, en una lista nueva (exportar y pruebas).</summary>
    public List<BlackBoxRecord> ReadAll()
    {
        BlackBoxRecord[]? buf = null;
        int n = ReadInto(ref buf);
        return new List<BlackBoxRecord>(buf!.Take(n));
    }

    private sealed class TimeOrder : IComparer<BlackBoxRecord>
    {
        public static readonly TimeOrder Instance = new();
        public int Compare(BlackBoxRecord a, BlackBoxRecord b) => a.Time.CompareTo(b.Time);
    }

    /// <summary>Resumen para coolant.log desde la última llamada (y pone los contadores a cero).</summary>
    public string TakeSummary()
    {
        lock (_fileGate)
        {
            string s = $"historial: {_rowsWritten} filas en {_writes} escrituras, máx {_maxWriteMs:F1} ms por escritura" +
                       (_failures > 0 ? $", {_failures} fallos al escribir" : "");
            _rowsWritten = 0; _writes = 0; _maxWriteMs = 0; _failures = 0;
            return s;
        }
    }

    /// <summary>Escribe lo pendiente y cierra el archivo. Se puede llamar más de una vez.</summary>
    public void Dispose()
    {
        try { _flushTask?.Wait(2000); } catch (AggregateException) { }
        Flush(closeBucket: true);
        lock (_fileGate)
        {
            _disposed = true;
            _file?.Dispose();
            _file = null;
        }
    }
}

/// <summary>Historial a CSV (separador ';' y una fila por cada 10 s), para Excel en español.</summary>
public static class HistoryCsv
{
    public static string Build(IReadOnlyList<BlackBoxRecord> rows, Func<byte, string> profileName)
    {
        var sb = new System.Text.StringBuilder(rows.Count * 72);
        sb.AppendLine("hora;cpu_c;gpu_c;uso_cpu_pct;ram_pct;rpm_cpu;rpm_gpu;perfil;ventiladores;ventiladores_pct;ec_sospechoso;nitrosense_abierto;ventana_abierta;inicio;error_lectura");
        foreach (var r in rows)
        {
            sb.Append(r.LocalTime.ToString("yyyy-MM-dd HH:mm:ss")).Append(';')
              .Append(B(r.CpuTemp)).Append(';').Append(B(r.GpuTemp)).Append(';')
              .Append(B(r.CpuLoad)).Append(';').Append(B(r.Ram)).Append(';')
              .Append(r.CpuRpm == BlackBoxRecord.NoRpm ? "" : r.CpuRpm.ToString()).Append(';')
              .Append(r.GpuRpm == BlackBoxRecord.NoRpm ? "" : r.GpuRpm.ToString()).Append(';')
              .Append(r.Profile == BlackBoxRecord.None ? "" : profileName(r.Profile)).Append(';')
              .Append(r.FanMode switch { BlackBox.FanManual => "manual", BlackBox.FanCurve => "curva", BlackBox.FanCurvePaused => "curva en pausa", _ => "auto" }).Append(';')
              .Append(B(r.FanPercent)).Append(';')
              .Append(r.Has(BlackBox.FlagEcSuspect) ? "1" : "0").Append(';')
              .Append(r.Has(BlackBox.FlagNitroSense) ? "1" : "0").Append(';')
              .Append(r.Has(BlackBox.FlagFull) ? "1" : "0").Append(';')
              .Append(r.Has(BlackBox.FlagStart) ? "1" : "0").Append(';')
              .Append(r.Has(BlackBox.FlagReadError) ? "1" : "0").AppendLine();
        }
        return sb.ToString();

        static string B(byte v) => v == BlackBoxRecord.None ? "" : v.ToString();
    }
}

/// <summary>
/// Ratos seguidos con la CPU en el límite o por encima (para la pestaña Historial): un pico de unos segundos al abrir un
/// juego no es lo mismo que minutos ahí. Cada fila es el máximo de 10 s, así que la duración es una cota: "≤ 20 s" puede
/// haber sido un instante dentro de esos dos tramos.
/// </summary>
public static class HotStreaks
{
    /// <param name="gapSeconds">Más de esto entre dos filas es un hueco (Coolant cerrado, suspendido): corta el rato.</param>
    public static (int Count, int LongestSeconds) Cpu(ReadOnlySpan<BlackBoxRecord> rows, int from, int threshold, int gapSeconds)
    {
        int count = 0, longest = 0, run = 0;
        uint prev = 0;
        for (int i = Math.Max(0, from); i < rows.Length; i++)
        {
            var r = rows[i];
            bool hot = r.CpuTemp != BlackBoxRecord.None && r.CpuTemp >= threshold;
            bool joined = run > 0 && r.Time - prev <= gapSeconds;
            if (hot)
            {
                if (!joined) { count++; run = 0; }
                run++;
                longest = Math.Max(longest, run);
            }
            else run = 0;
            prev = r.Time;
        }
        return (count, longest * BlackBox.BucketSeconds);
    }
}
