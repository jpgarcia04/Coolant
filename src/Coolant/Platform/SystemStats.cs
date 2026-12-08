using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Coolant.Platform;

/// <summary>
/// Uso de CPU, RAM y uso de la GPU dedicada, leídos de Windows (no del firmware de Acer: no añade consultas WMI).
/// Solo se usa con la ventana abierta. CPU y RAM son llamadas baratas del sistema; el uso de la GPU sale de los
/// contadores de rendimiento de Windows ("GPU Engine", los mismos que el Administrador de tareas) y se lee fuera
/// del hilo de la interfaz porque recorrerlos puede tardar unos milisegundos.
/// </summary>
internal sealed class SystemStats : IDisposable
{
    private long _idle, _kernel, _user;
    private GpuUsage? _gpu;
    private bool _gpuOpened;
    private Task? _gpuTask;
    private double _gpuUse = double.NaN; // NaN = sin dato; se escribe desde otro hilo

    public double? CpuUse { get; private set; }
    public double? GpuUse => Volatile.Read(ref _gpuUse) is var v && double.IsNaN(v) ? null : v;
    public double RamUse { get; private set; }
    public double RamUsedGb { get; private set; }
    public double RamTotalGb { get; private set; }

    public SystemStats() => Sample();

    /// <summary>Lee CPU y RAM ya, y pide en segundo plano el uso de la GPU (llega en la siguiente lectura).</summary>
    public void Sample()
    {
        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long di = idle - _idle, dt = kernel - _kernel + user - _user; // kernel incluye idle
            if (_kernel != 0 && dt > 0) CpuUse = Math.Clamp(100.0 * (dt - di) / dt, 0, 100);
            (_idle, _kernel, _user) = (idle, kernel, user);
        }

        var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref m) && m.TotalPhys > 0)
        {
            RamTotalGb = m.TotalPhys / 1073741824.0;
            RamUsedGb = (m.TotalPhys - m.AvailPhys) / 1073741824.0;
            RamUse = 100.0 * (m.TotalPhys - m.AvailPhys) / m.TotalPhys;
        }

        // Todo lo de la GPU, abrir incluido (DXGI y contadores), fuera del hilo de la interfaz.
        if (_gpuTask is null || _gpuTask.IsCompleted)
            _gpuTask = Task.Run(() =>
            {
                if (!_gpuOpened) { _gpu = GpuUsage.TryOpen(); _gpuOpened = true; return; }
                Volatile.Write(ref _gpuUse, _gpu?.Read() ?? double.NaN);
            });
    }

    public void Dispose()
    {
        try { _gpuTask?.Wait(1000); } catch (AggregateException) { }
        _gpu?.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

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
/// Uso 3D de la GPU NVIDIA (la que mide la temperatura de Acer), como el Administrador de tareas: por cada motor 3D,
/// la suma de todos los procesos, y el máximo de los motores. Si no hay GPU NVIDIA, el máximo de todas.
/// </summary>
internal sealed class GpuUsage : IDisposable
{
    private readonly IntPtr _query, _counter;
    private readonly string? _luid; // "luid_0x00000000_0x0000D1B5" de la GPU NVIDIA
    private IntPtr _buffer;
    private uint _bufferSize;
    private readonly object _lock = new();

    private GpuUsage(IntPtr query, IntPtr counter, string? luid) => (_query, _counter, _luid) = (query, counter, luid);

    public static GpuUsage? TryOpen()
    {
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out var q) != 0) return null;
            if (PdhAddEnglishCounterW(q, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out var c) != 0)
            {
                PdhCloseQuery(q);
                return null;
            }
            PdhCollectQueryData(q); // la primera muestra solo sirve de referencia
            return new GpuUsage(q, c, NvidiaLuid());
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    public double? Read()
    {
        lock (_lock)
        {
            if (_query == IntPtr.Zero || PdhCollectQueryData(_query) != 0) return null;
            uint size = _bufferSize;
            int r = PdhGetFormattedCounterArrayW(_counter, PdhFmtDouble, ref size, out uint count, _buffer);
            if (r == PdhMoreData)
            {
                if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
                _bufferSize = size + 4096; // margen: entre una llamada y otra pueden aparecer procesos
                _buffer = Marshal.AllocHGlobal((int)_bufferSize);
                size = _bufferSize;
                r = PdhGetFormattedCounterArrayW(_counter, PdhFmtDouble, ref size, out count, _buffer);
            }
            if (r != 0) return null;

            // Instancias tipo "pid_1234_luid_0x00000000_0x0000D1B5_phys_0_eng_0_engtype_3D": se suma por motor.
            var engines = new Dictionary<string, double>();
            int itemSize = Marshal.SizeOf<PdhFmtCounterValueItem>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PdhFmtCounterValueItem>(_buffer + i * itemSize);
                if (item.Status > 1) continue; // PDH_CSTATUS_VALID_DATA = 0, NEW_DATA = 1
                string? name = Marshal.PtrToStringUni(item.Name);
                if (name is null) continue;
                int l = name.IndexOf("luid_", StringComparison.Ordinal);
                if (l < 0 || !name.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase)) continue;
                string engine = name[l..];
                if (_luid is not null && !engine.StartsWith(_luid, StringComparison.OrdinalIgnoreCase)) continue;
                engines[engine] = engines.GetValueOrDefault(engine) + item.Value;
            }
            return engines.Count == 0 ? 0 : Math.Clamp(engines.Values.Max(), 0, 100);
        }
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
