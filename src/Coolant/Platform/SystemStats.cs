using System.Runtime.InteropServices;

namespace Coolant.Platform;

/// <summary>
/// Uso de CPU, RAM y uso de la GPU dedicada, leídos de Windows (no del firmware de Acer: no añade consultas WMI).
/// Solo se usa con la ventana abierta, una vez por segundo (como el Administrador de tareas).
///   - CPU: GetSystemTimes, tiempo ocupado de todos los núcleos entre dos lecturas. Es la fórmula que usa el
///     Administrador de tareas de Windows 11 desde 24H2 en todas sus páginas (antes usaba "% Processor Utility", que
///     escala por la frecuencia; ahora esa medida se llama "Uso de CPU (utilidad)" y es opcional). Probado el
///     2026-12-08: con "% Processor Utility" Coolant daba el doble que el Administrador de tareas.
///   - GPU: los contadores "GPU Engine", como el Administrador de tareas: por cada motor (3D, copia, vídeo, compute...)
///     la suma de todos los procesos, y el motor más ocupado.
///   - RAM: GlobalMemoryStatusEx.
/// Los contadores se leen fuera del hilo de la interfaz porque recorrerlos puede tardar unos milisegundos.
/// </summary>
internal sealed class SystemStats : IDisposable
{
    private readonly CpuLoad _cpu = new();
    private TaskManagerCounters? _counters;
    private bool _opened;
    private Task? _task;
    private double _gpuUse = double.NaN; // NaN = sin dato; se escribe desde otro hilo

    /// <summary>
    /// Con la pestaña Procesos visible: además del total, el % de GPU de cada proceso (su motor más ocupado), sacado de
    /// los mismos contadores que ya se leen cada segundo. No añade ninguna lectura; solo agrupa por pid.
    /// </summary>
    public bool PerProcessGpu { get; set; }
    public IReadOnlyDictionary<int, double>? GpuByPid => _counters?.ByPid;
    /// <summary>Lo mismo, solo de la GPU NVIDIA (la que mide la temperatura). Sin NVIDIA, igual que <see cref="GpuByPid"/>.</summary>
    public IReadOnlyDictionary<int, double>? DedicatedGpuByPid => _counters?.DedicatedByPid;

    public double? CpuUse { get; private set; }
    public double? GpuUse => Volatile.Read(ref _gpuUse) is var v && double.IsNaN(v) ? null : v;
    public double RamUse { get; private set; }
    public double RamUsedGb { get; private set; }
    public double RamTotalGb { get; private set; }

    public SystemStats() => Sample();

    /// <summary>Lee CPU y RAM ya, y pide en segundo plano el uso de la GPU (llega en la siguiente lectura).</summary>
    public void Sample()
    {
        if (_cpu.Sample() is double cpu) CpuUse = cpu;

        var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref m) && m.TotalPhys > 0)
        {
            RamTotalGb = m.TotalPhys / 1073741824.0;
            RamUsedGb = (m.TotalPhys - m.AvailPhys) / 1073741824.0;
            RamUse = 100.0 * (m.TotalPhys - m.AvailPhys) / m.TotalPhys;
        }

        // Todo lo de los contadores, abrir incluido (DXGI y PDH), fuera del hilo de la interfaz.
        if (_task is null || _task.IsCompleted)
            _task = Task.Run(() =>
            {
                if (!_opened) { _counters = TaskManagerCounters.TryOpen(); _opened = true; return; }
                Volatile.Write(ref _gpuUse, _counters?.Read(PerProcessGpu) ?? double.NaN);
            });
    }

    /// <summary>% de RAM física en uso ahora mismo (una llamada al sistema, sin WMI). Para la caja negra.</summary>
    public static double? RamPercentNow()
    {
        var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref m) && m.TotalPhys > 0 ? 100.0 * (m.TotalPhys - m.AvailPhys) / m.TotalPhys : null;
    }

    public void Dispose()
    {
        try { _task?.Wait(1000); } catch (AggregateException) { }
        _counters?.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx m);
}

/// <summary>
/// Uso de la GPU NVIDIA (la que mide la temperatura de Acer) con los contadores "\GPU Engine(*)\Utilization Percentage",
/// como el Administrador de tareas: por motor (de cualquier tipo), la suma de los procesos, y el motor más ocupado.
/// Si no hay GPU NVIDIA, el más ocupado de todas.
/// </summary>
internal sealed class TaskManagerCounters : IDisposable
{
    private readonly IntPtr _query, _gpu;
    private readonly string? _luid; // "luid_0x00000000_0x0000D1B5" de la GPU NVIDIA
    private IntPtr _buffer;
    private uint _bufferSize;
    private readonly Dictionary<string, double> _engines = new();
    private readonly object _lock = new();
    private Dictionary<int, double>? _byPid, _dedicatedByPid;

    /// <summary>% de GPU por proceso de la última lectura pedida con perProcess (diccionario nuevo cada vez: se lee desde otro hilo).</summary>
    public IReadOnlyDictionary<int, double>? ByPid => Volatile.Read(ref _byPid);
    public IReadOnlyDictionary<int, double>? DedicatedByPid => Volatile.Read(ref _dedicatedByPid);

    private TaskManagerCounters(IntPtr query, IntPtr gpu, string? luid) => (_query, _gpu, _luid) = (query, gpu, luid);

    public static TaskManagerCounters? TryOpen()
    {
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out var q) != 0) return null;
            if (PdhAddEnglishCounterW(q, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out var gpu) != 0)
            {
                PdhCloseQuery(q);
                return null;
            }
            PdhCollectQueryData(q); // la primera muestra solo sirve de referencia
            return new TaskManagerCounters(q, gpu, NvidiaLuid());
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>% de la GPU desde la lectura anterior; null si falla.</summary>
    public double? Read(bool perProcess = false)
    {
        lock (_lock)
        {
            if (_query == IntPtr.Zero || PdhCollectQueryData(_query) != 0) return null;
            return ReadGpu(perProcess);
        }
    }

    private double? ReadGpu(bool perProcess)
    {
        uint size = _bufferSize;
        int r = PdhGetFormattedCounterArrayW(_gpu, PdhFmtDouble, ref size, out uint count, _buffer);
        if (r == PdhMoreData)
        {
            if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
            _bufferSize = size + 4096; // margen: entre una llamada y otra pueden aparecer procesos
            _buffer = Marshal.AllocHGlobal((int)_bufferSize);
            size = _bufferSize;
            r = PdhGetFormattedCounterArrayW(_gpu, PdhFmtDouble, ref size, out count, _buffer);
        }
        if (r != 0) return null;

        // Instancias tipo "pid_1234_luid_0x00000000_0x0000D1B5_phys_0_eng_0_engtype_3D": se suma por motor
        // (lo que va desde "luid_"), de cualquier tipo, como el Administrador de tareas.
        _engines.Clear();
        var byPid = perProcess ? new Dictionary<int, double>() : null;
        var dedicated = perProcess && _luid is not null ? new Dictionary<int, double>() : byPid;
        int itemSize = Marshal.SizeOf<PdhFmtCounterValueItem>();
        for (int i = 0; i < count; i++)
        {
            var item = Marshal.PtrToStructure<PdhFmtCounterValueItem>(_buffer + i * itemSize);
            if (item.Status > 1) continue; // PDH_CSTATUS_VALID_DATA = 0, NEW_DATA = 1
            string? name = Marshal.PtrToStringUni(item.Name);
            if (name is null) continue;
            int l = name.IndexOf("luid_", StringComparison.Ordinal);
            if (l < 0) continue;
            string engine = name[l..];
            bool measured = _luid is null || engine.StartsWith(_luid, StringComparison.OrdinalIgnoreCase);
            // Por proceso, como la columna GPU del Administrador de tareas: su motor más ocupado, de cualquier GPU.
            if (byPid is not null && name.StartsWith("pid_", StringComparison.Ordinal)
                && int.TryParse(name.AsSpan(4, Math.Max(0, name.IndexOf('_', 4) - 4)), out int pid))
            {
                byPid[pid] = Math.Max(byPid.GetValueOrDefault(pid), item.Value);
                if (measured) dedicated![pid] = Math.Max(dedicated.GetValueOrDefault(pid), item.Value);
            }
            if (!measured) continue;
            _engines[engine] = _engines.GetValueOrDefault(engine) + item.Value;
        }
        Volatile.Write(ref _byPid, byPid);
        Volatile.Write(ref _dedicatedByPid, dedicated);
        return _engines.Count == 0 ? 0 : Math.Clamp(_engines.Values.Max(), 0, 100);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_query != IntPtr.Zero) PdhCloseQuery(_query);
            if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
            _buffer = IntPtr.Zero;
        }
    }

    /// <summary>
    /// LUID de la GPU NVIDIA, preguntando a DXGI por la lista de adaptadores (no crea ningún dispositivo).
    /// Se hace una vez, al abrir la ventana.
    /// </summary>
    private static unsafe string? NvidiaLuid()
    {
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
            if (CreateDXGIFactory1(ref iid, out IntPtr factory) != 0) return null;
            try
            {
                var vt = *(IntPtr**)factory;
                var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)vt[12];
                for (uint i = 0; enumAdapters1(factory, i, out IntPtr adapter) == 0; i++)
                {
                    try
                    {
                        var avt = *(IntPtr**)adapter;
                        var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, AdapterDesc1*, int>)avt[10];
                        AdapterDesc1 d;
                        if (getDesc1(adapter, &d) == 0 && d.VendorId == 0x10DE)
                            return $"luid_0x{d.LuidHigh:X8}_0x{d.LuidLow:X8}";
                    }
                    finally { Marshal.Release(adapter); }
                }
            }
            finally { Marshal.Release(factory); }
        }
        catch (Exception ex) { Coolant.Hardware.FanWatchdog.LogError("sistema: no se pudo identificar la GPU NVIDIA con DXGI", ex); }
        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct AdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValueItem
    {
        public IntPtr Name;
        public uint Status;
        public double Value; // el campo va alineado a 8, como en PDH_FMT_COUNTERVALUE
    }

    private const uint PdhFmtDouble = 0x00000200;
    private const int PdhMoreData = unchecked((int)0x800007D2);

    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);
}
