using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Coolant.Platform;

/// <summary>
/// Lista de procesos para la pestaña Procesos, leída de Windows sin abrir los procesos: una sola llamada,
/// NtQuerySystemInformation(SystemProcessInformation), devuelve todos con su padre, sesión, tiempo de CPU y conjunto
/// de trabajo privado (lo mismo que usa el Administrador de tareas). Solo lectura, sin WMI y sin tocar el firmware.
///
/// Además, para las raíces de cada app (unas decenas, no los ~300 procesos): qué procesos tienen una ventana de app
/// visible (EnumWindows) y la ruta del ejecutable (OpenProcess con el permiso mínimo de consulta, que se cierra al
/// momento; se guarda mientras el proceso exista). El nombre que se enseña sale de la descripción del ejecutable,
/// leída una vez por ejecutable.
///
/// Solo existe con la pestaña Procesos visible: al salir de ella se libera todo (<see cref="Dispose"/>).
/// </summary>
internal sealed unsafe class ProcessTable : IDisposable
{
    private byte* _buffer;
    private int _bufferSize;
    private Dictionary<(int, long), string> _names = new(), _namesNext = new();
    private readonly Dictionary<(int, long), string?> _paths = new();
    private readonly Dictionary<string, string?> _descriptions = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _windowPids = new();
    private readonly Dictionary<int, IntPtr> _windowOf = new(); // primera ventana de app de cada proceso (para su título)
    private readonly List<(int, long)> _stale = new();

    public List<ProcSample> Samples { get; } = new(400);

    /// <summary>Tamaño del buffer de la última lectura (para medir lo que cuesta).</summary>
    public int BufferBytes => _bufferSize;

    /// <summary>Lee todos los procesos. false si Windows no contesta (la pestaña lo dice y no enseña nada).</summary>
    public bool Sample()
    {
        Samples.Clear();
        if (_buffer is null) Grow(192 * 1024); // crece a lo justo (+32 KB) si no cabe: con ~300 procesos son ~350 KB
        int status = 0;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            status = NtQuerySystemInformation(SystemProcessInformation, _buffer, _bufferSize, out int needed);
            if (status != StatusInfoLengthMismatch) break;
            Grow(needed + 32 * 1024); // margen: entre una llamada y otra pueden aparecer procesos
        }
        if (status != 0) return false;

        _namesNext.Clear();
        byte* p = _buffer;
        while (true)
        {
            int next = *(int*)p;
            int pid = (int)*(nint*)(p + 0x50);
            int parent = (int)*(nint*)(p + 0x58);
            long create = *(long*)(p + 0x20);
            var key = (pid, create);
            if (!_names.TryGetValue(key, out var name))
            {
                ushort len = *(ushort*)(p + 0x38);
                char* str = *(char**)(p + 0x40);
                name = pid == 0 ? "Idle" : len == 0 || str is null ? "System" : new string(str, 0, len / 2);
            }
            _namesNext[key] = name;
            Samples.Add(new ProcSample(pid, parent, name,
                Session: *(int*)(p + 0x64),
                CreateTime: create,
                CpuTime: *(long*)(p + 0x28) + *(long*)(p + 0x30),
                PrivateBytes: *(long*)(p + 0x08),
                Handles: *(int*)(p + 0x60)));
            if (next == 0) break;
            p += next;
        }
        (_names, _namesNext) = (_namesNext, _names);

        // Rutas de procesos que ya no existen fuera.
        _stale.Clear();
        foreach (var k in _paths.Keys) if (!_names.ContainsKey(k)) _stale.Add(k);
        foreach (var k in _stale) _paths.Remove(k);
        return true;
    }

    /// <summary>Apunta qué procesos tienen ahora una ventana de app (visible, sin dueño, no de herramientas, no oculta por DWM).</summary>
    public void RefreshWindows()
    {
        _windowPids.Clear();
        _windowOf.Clear();
        var handle = GCHandle.Alloc(this);
        try { EnumWindows(&OnWindow, GCHandle.ToIntPtr(handle)); }
        finally { handle.Free(); }
    }

    public bool HasWindow(int pid) => _windowPids.Contains(pid);

    [UnmanagedCallersOnly]
    private static int OnWindow(IntPtr hwnd, IntPtr state)
    {
        if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != IntPtr.Zero) return 1;
        if (((long)GetWindowLongPtrW(hwnd, GwlExStyle) & WsExToolWindow) != 0) return 1;
        int cloaked = 0;
        if (DwmGetWindowAttribute(hwnd, DwmwaCloaked, &cloaked, sizeof(int)) == 0 && cloaked != 0) return 1;
        uint pid;
        GetWindowThreadProcessId(hwnd, &pid);
        if (GCHandle.FromIntPtr(state).Target is ProcessTable t && t._windowPids.Add((int)pid)) t._windowOf[(int)pid] = hwnd;
        return 1;
    }

    /// <summary>Ruta del ejecutable (null si no se puede leer). Se guarda mientras el proceso exista.</summary>
    public string? PathOf(ProcSample s)
    {
        var key = (s.Pid, s.CreateTime);
        if (_paths.TryGetValue(key, out var cached)) return cached;
        string? path = null;
        IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, (uint)s.Pid);
        if (h != IntPtr.Zero)
        {
            try
            {
                // ¿Es el mismo proceso de la muestra? (Windows reutiliza los pid.)
                if (GetProcessTimes(h, out long created, out _, out _, out _) && created == s.CreateTime)
                {
                    char* buf = stackalloc char[1024];
                    int size = 1024;
                    if (QueryFullProcessImageNameW(h, 0, buf, ref size)) path = new string(buf, 0, size);
                }
            }
            finally { CloseHandle(h); }
        }
        _paths[key] = path;
        return path;
    }

    // Descripciones que no dicen qué app es: las de Electron sin personalizar (GitHub Desktop sale como «Electron»,
    // también en el Administrador de tareas).
    private static readonly HashSet<string> GenericDescriptions = new(StringComparer.OrdinalIgnoreCase) { "Electron", "Chromium", "Node.js" };

    /// <summary>
    /// Nombre de la app: la descripción del ejecutable ("Brave Browser", "Claude"), una vez por ejecutable. Si es genérica
    /// («Electron»), el título de su ventana si es corto ("GitHub Desktop"); si no, null (se usa el nombre del archivo).
    /// </summary>
    public string? Describe(string path, int windowPid)
    {
        if (!_descriptions.TryGetValue(path, out var d))
        {
            try { d = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); }
            catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException or ArgumentException) { d = null; }
            _descriptions[path] = d;
        }
        if (StorePackage.Of(path)?.Name is string storeName) return storeName; // apps de la Store: «WhatsApp», no «WhatsApp.Root»
        if (d is { Length: > 0 } && !GenericDescriptions.Contains(d)) return d;
        if (windowPid != 0 && _windowOf.TryGetValue(windowPid, out var hwnd))
        {
            char* buf = stackalloc char[64];
            int n = GetWindowTextW(hwnd, buf, 64);
            if (n is > 0 and <= 40) return new string(buf, 0, n);
        }
        return null;
    }

    // Iconos de las apps de la lista: uno por ejecutable, a 32 px, leído la primera vez que la app sale en pantalla.
    private readonly Dictionary<string, Bitmap?> _icons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Icono ya cargado (null si aún no se cargó o el ejecutable no tiene).</summary>
    public Bitmap? IconOf(string path) => _icons.GetValueOrDefault(path);

    /// <summary>Carga el icono si no se intentó ya. true si hizo trabajo (para repartir la carga: unos pocos por lectura).</summary>
    public bool LoadIcon(string path)
    {
        if (_icons.ContainsKey(path)) return false;
        Bitmap? bmp = null;
        // Apps de la Store: el logo de su paquete (el mismo del menú Inicio); su exe a veces no trae icono.
        if (StorePackage.Of(path)?.Logo is string logo && LoadPng(logo) is Bitmap fromPackage)
        {
            _icons[path] = fromPackage;
            return true;
        }
        try
        {
            // El primer icono del ejecutable, leído de sus recursos con ExtractIconEx (sin la capa del Explorador:
            // Icon.ExtractAssociatedIcon subía ~4 MB la RAM privada en el banco). El HICON se suelta al momento; queda
            // un mapa de bits de 32 px (4 KB).
            IntPtr large = IntPtr.Zero;
            uint id = 0;
            if (ExtractIconExW(path, 0, &large, null, 1) == 0 || large == IntPtr.Zero)
                // Otra forma de leer los recursos (la que usa el Explorador por debajo), por si la primera no da nada.
                PrivateExtractIconsW(path, 0, 32, 32, &large, &id, 1, 0);
            if (large != IntPtr.Zero)
            {
                try { using var ico = Icon.FromHandle(large); bmp = ico.ToBitmap(); }
                finally { DestroyIcon(large); }
            }
            else
            {
                int err = Marshal.GetLastPInvokeError();
                // Algunos ejecutables no traen icono dentro (error 1812; p. ej. «ollama app.exe», hecho en Go) y su
                // instalador deja un .ico al lado para los accesos directos. Se usa ese si lo hay.
                bmp = IconBeside(path);
                if (bmp is null) Coolant.Hardware.FanWatchdog.Log($"procesos: sin icono para {path} (error {err})");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        _icons[path] = bmp;
        return true;
    }

    /// <summary>Un PNG reducido a 32 px (los logos de la Store vienen a 44-176 px).</summary>
    private static Bitmap? LoadPng(string file)
    {
        try
        {
            using var src = new Bitmap(file);
            var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(bmp);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.DrawImage(src, 0, 0, 32, 32);
            return bmp;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or OutOfMemoryException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Un .ico junto al ejecutable: el de su mismo nombre, «app.ico», o el único que haya en la carpeta.</summary>
    private static Bitmap? IconBeside(string exe)
    {
        try
        {
            string? dir = Path.GetDirectoryName(exe);
            if (dir is null) return null;
            string? ico = new[] { Path.ChangeExtension(exe, ".ico"), Path.Combine(dir, "app.ico") }.FirstOrDefault(File.Exists);
            if (ico is null)
            {
                var all = Directory.GetFiles(dir, "*.ico", SearchOption.TopDirectoryOnly);
                if (all.Length == 1) ico = all[0];
            }
            if (ico is null) return null;
            using var icon = new Icon(ico, 32, 32);
            return icon.ToBitmap();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return null; }
    }

    private void Grow(int size)
    {
        if (_buffer is not null) NativeMemory.Free(_buffer);
        _buffer = (byte*)NativeMemory.Alloc((nuint)size);
        _bufferSize = size;
    }

    public void Dispose()
    {
        if (_buffer is not null) NativeMemory.Free(_buffer);
        _buffer = null;
        _bufferSize = 0;
        Samples.Clear();
        Samples.TrimExcess();
        _names.Clear(); _namesNext.Clear(); _paths.Clear(); _descriptions.Clear(); StorePackage.Clear(); _windowPids.Clear(); _windowOf.Clear();
        foreach (var b in _icons.Values) b?.Dispose();
        _icons.Clear();
    }

    // Diseño de SYSTEM_PROCESS_INFORMATION en x64 (el mismo desde Vista): 0x00 NextEntryOffset, 0x08
    // WorkingSetPrivateSize, 0x20 CreateTime, 0x28 UserTime, 0x30 KernelTime, 0x38 ImageName (UNICODE_STRING: Length
    // en 0x38, Buffer en 0x40), 0x50 UniqueProcessId, 0x58 InheritedFromUniqueProcessId, 0x60 HandleCount, 0x64 SessionId.
    // Coolant solo se publica para win-x64 (installer/coolant.iss y el workflow).
    private const int SystemProcessInformation = 5;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint GwOwner = 4;
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x80;
    private const uint DwmwaCloaked = 14;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconExW(string file, int index, IntPtr* large, IntPtr* small, uint count);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint PrivateExtractIconsW(string file, int index, int cx, int cy, IntPtr* icons, uint* ids, uint count, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hwnd, char* text, int max);
    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int cls, byte* buffer, int length, out int returned);
    [DllImport("user32.dll")] private static extern int EnumWindows(delegate* unmanaged<IntPtr, IntPtr, int> callback, IntPtr state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, uint* pid);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attr, void* value, int size);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, char* name, ref int size);
}
