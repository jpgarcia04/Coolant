using System.Runtime.InteropServices;

namespace Coolant.Platform;

/// <summary>
/// Tecla NitroSense: en los Nitro llega como tecla de teclado con código virtual 0xFF ("sin asignar") y un
/// código de rastreo propio que cambia según el modelo. Un gancho de teclado de bajo nivel la reconoce
/// por código virtual + código de rastreo + bit de tecla extendida y se la traga, para que ni Windows ni
/// el software de Acer la vean (así no se abre NitroSense). No se toca nada de Acer.
///
/// Hay otras teclas de Acer con el mismo código virtual (por ejemplo, Fn+Win para bloquear Windows), por
/// eso el código de rastreo se aprende con una pulsación de la tecla real (modo aprendizaje) y se guarda.
/// Solo se miran teclas con código virtual 0xFF: nunca se registra ni se bloquea nada de lo que se escribe.
///
/// El gancho vive en un hilo propio con su bucle de mensajes: si el hilo de la interfaz se quedara ocupado
/// más de ~1 s (por ejemplo, en una llamada WMI lenta), Windows quitaría el gancho sin avisar.
/// </summary>
internal sealed class NitroKeyHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
    private const uint VendorVk = 0xFF;
    private const uint LLKHF_EXTENDED = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extraInfo; }

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    private const uint WM_QUIT = 0x12;

    private readonly HookProc _proc; // referencia viva: si el GC lo recoge, Windows llamaría a memoria liberada
    private readonly SynchronizationContext _ui;
    private IntPtr _hook;
    private Thread? _thread;
    private uint _threadId;
    private bool _swallowingUp; // solo lo toca el hilo del gancho
    private long _key = -1;     // -1 = sin aprender; si no, scan | (extendida << 32). Se lee desde el hilo del gancho.
    private volatile bool _learning;

    /// <summary>Código aprendido; null = aún no se conoce (solo modo aprendizaje).</summary>
    public (uint Scan, bool Extended)? Key
    {
        get { long v = Interlocked.Read(ref _key); return v < 0 ? null : ((uint)v, (v >> 32) != 0); }
        set => Interlocked.Exchange(ref _key, value is { } k ? k.Scan | ((k.Extended ? 1L : 0L) << 32) : -1);
    }

    public bool Learning => _learning;

    public event Action? Pressed;
    public event Action<uint, bool>? Learned;

    public NitroKeyHook()
    {
        _proc = Callback;
        _ui = SynchronizationContext.Current ?? throw new InvalidOperationException("Hace falta el hilo de la interfaz.");
    }

    public bool Installed => _thread is not null;

    public bool Install()
    {
        if (Installed) return true;
        using var ready = new ManualResetEventSlim();
        bool ok = false;
        var thread = new Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            ok = _hook != IntPtr.Zero;
            ready.Set();
            if (!ok) return;
            while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { } // el gancho se ejecuta dentro de este bucle
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }) { IsBackground = true, Name = "Coolant.NitroKeyHook" };
        thread.Start();
        ready.Wait();
        if (!ok) { thread.Join(); return false; }
        _thread = thread;
        return true;
    }

    public void Uninstall()
    {
        _learning = false;
        if (_thread is null) return;
        PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(2000);
        _thread = null;
    }

    public void StartLearning() => _learning = true;

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if (k.vkCode == VendorVk)
            {
                bool down = wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN;
                bool ext = (k.flags & LLKHF_EXTENDED) != 0;

                if (_learning && down)
                {
                    // Aprendemos la primera tecla especial que llegue y nos la tragamos (que no abra NitroSense).
                    _learning = false;
                    Key = (k.scanCode, ext);
                    _swallowingUp = true;
                    uint scan = k.scanCode;
                    _ui.Post(_ => Learned?.Invoke(scan, ext), null); // el trabajo, fuera del gancho
                    return 1;
                }

                if (Key is { } key && key.Scan == k.scanCode && key.Extended == ext)
                {
                    if (down)
                    {
                        _swallowingUp = true;
                        _ui.Post(_ => Pressed?.Invoke(), null);
                        return 1;
                    }
                    if (_swallowingUp)
                    {
                        _swallowingUp = false;
                        return 1;
                    }
                }
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose() => Uninstall();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG msg, IntPtr hWnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
