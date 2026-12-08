using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Coolant.Platform;

/// <summary>
/// Uso de CPU, RAM y uso de la GPU dedicada, leídos de Windows (no del firmware de Acer: no añade consultas WMI).
/// Solo se usa con la ventana abierta, una vez por segundo (como el Administrador de tareas).
///   - CPU: el contador "% Processor Utility", el mismo que la pestaña Rendimiento del Administrador de tareas. Tiene
///     en cuenta la frecuencia real (con el turbo puede pasar de 100 y se recorta, como hace él). Si el contador no
///     está, se usa GetSystemTimes (tiempo ocupado, sin frecuencia), que da algo distinto.
///   - GPU: los contadores "GPU Engine", como el Administrador de tareas: por cada motor (3D, copia, vídeo, compute...)
///     la suma de todos los procesos, y el motor más ocupado.
///   - RAM: GlobalMemoryStatusEx.
/// Los contadores se leen fuera del hilo de la interfaz porque recorrerlos puede tardar unos milisegundos.
/// </summary>
internal sealed class SystemStats : IDisposable
{
    private readonly CpuLoad _cpuFallback = new();
    private TaskManagerCounters? _counters;
    private bool _opened;
    private Task? _task;
    private double _cpuUse = double.NaN, _gpuUse = double.NaN; // NaN = sin dato; se escriben desde otro hilo
    private double? _cpuFallbackUse;

    /// <summary>Lo que muestra el Administrador de tareas (o, sin el contador, el tiempo ocupado de GetSystemTimes).</summary>
    public double? CpuUse => Volatile.Read(ref _cpuUse) is var v && !double.IsNaN(v) ? v : _cpuFallbackUse;
    public double? GpuUse => Volatile.Read(ref _gpuUse) is var v && double.IsNaN(v) ? null : v;
    public double RamUse { get; private set; }
    public double RamUsedGb { get; private set; }
    public double RamTotalGb { get; private set; }

    public SystemStats() => Sample();

    /// <summary>Lee la RAM ya, y pide en segundo plano CPU y GPU (llegan en la siguiente lectura).</summary>
    public void Sample()
    {
        if (_cpuFallback.Sample() is double cpu) _cpuFallbackUse = cpu;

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
                var (c, g) = _counters?.Read() ?? (null, null);
                Volatile.Write(ref _cpuUse, c ?? double.NaN);
                Volatile.Write(ref _gpuUse, g ?? double.NaN);
            });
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
/// Contadores de rendimiento que usa el Administrador de tareas, en una sola consulta PDH:
///   - "\Processor Information(_Total)\% Processor Utility" (pestaña Rendimiento, CPU);
///   - "\GPU Engine(*)\Utilization Percentage" de la GPU NVIDIA (la que mide la temperatura de Acer): por motor, la
///     suma de los procesos, y el motor más ocupado (así calcula el Administrador de tareas el % de cada GPU). Si no hay
///     GPU NVIDIA, el más ocupado de todas.
/// Cada contador es opcional: si uno no existe, el otro sigue funcionando.
/// </summary>
internal sealed class TaskManagerCounters : IDisposable
{
    private readonly IntPtr _query, _cpu, _gpu;
    private readonly string? _luid; // "luid_0x00000000_0x0000D1B5" de la GPU NVIDIA
    private IntPtr _buffer;
    private uint _bufferSize;
    private readonly Dictionary<string, double> _engines = new();
    private readonly object _lock = new();

    private TaskManagerCounters(IntPtr query, IntPtr cpu, IntPtr gpu, string? luid) => (_query, _cpu, _gpu, _luid) = (query, cpu, gpu, luid);

    public static TaskManagerCounters? TryOpen()
    {
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out var q) != 0) return null;
            if (PdhAddEnglishCounterW(q, @"\Processor Information(_Total)\% Processor Utility", IntPtr.Zero, out var cpu) != 0) cpu = IntPtr.Zero;
            if (PdhAddEnglishCounterW(q, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out var gpu) != 0) gpu = IntPtr.Zero;
            if (cpu == IntPtr.Zero && gpu == IntPtr.Zero)
            {
                PdhCloseQuery(q);
                return null;
            }
            PdhCollectQueryData(q); // la primera muestra solo sirve de referencia
            return new TaskManagerCounters(q, cpu, gpu, gpu == IntPtr.Zero ? null : NvidiaLuid());
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>(% CPU, % GPU) desde la lectura anterior; null el que no esté disponible.</summary>
    public (double? Cpu, double? Gpu) Read()
    {
        lock (_lock)
        {
            if (_query == IntPtr.Zero || PdhCollectQueryData(_query) != 0) return (null, null);
            double? cpu = null;
            if (_cpu != IntPtr.Zero && PdhGetFormattedCounterValue(_cpu, PdhFmtDouble, out _, out var v) == 0 && v.Status <= 1)
                cpu = Math.Clamp(v.Value, 0, 100); // sin NOCAP100 PDH ya lo recorta a 100, como el Administrador de tareas
            return (cpu, _gpu == IntPtr.Zero ? null : ReadGpu());
        }
    }

    private double? ReadGpu()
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
            if (_luid is not null && !engine.StartsWith(_luid, StringComparison.OrdinalIgnoreCase)) continue;
            _engines[engine] = _engines.GetValueOrDefault(engine) + item.Value;
        }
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
        catch (Exception ex) { Debug.WriteLine(ex); }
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
    private struct PdhFmtCounterValue
    {
        public uint Status;
        public double Value; // alineado a 8: hay 4 bytes de relleno tras Status, como en C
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
    [DllImport("pdh.dll")] private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhFmtCounterValue value);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);
}
