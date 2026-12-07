using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Coolant.Platform;

/// <summary>
/// Atajo de teclado global (funciona aunque Coolant no tenga el foco) con RegisterHotKey.
/// Si otro programa ya tiene esa combinación, el registro falla y Registered queda en false.
/// </summary>
internal sealed class GlobalHotkey : NativeWindow, IDisposable
{
    [Flags]
    public enum Modifiers : uint
    {
        Alt = 0x1,
        Control = 0x2,
        Shift = 0x4,
        Win = 0x8,
        NoRepeat = 0x4000, // mantener pulsado no repite el evento
    }

    private const int WM_HOTKEY = 0x0312;
    private const int Id = 1;

    public event Action? Pressed;

    public bool Registered { get; }
    public int Error { get; }
    public string Description { get; }

    public GlobalHotkey(Modifiers modifiers, Keys key)
    {
        CreateHandle(new CreateParams()); // ventana invisible solo para recibir mensajes
        Description = Describe(modifiers, key);
        Registered = RegisterHotKey(Handle, Id, (uint)(modifiers | Modifiers.NoRepeat), (uint)key);
        if (!Registered) Error = Marshal.GetLastWin32Error();
    }

    public string ErrorMessage => new Win32Exception(Error).Message;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && m.WParam == Id) Pressed?.Invoke();
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Registered) UnregisterHotKey(Handle, Id);
        DestroyHandle();
    }

    private static string Describe(Modifiers m, Keys key)
    {
        var parts = new List<string>();
        if (m.HasFlag(Modifiers.Control)) parts.Add("Ctrl");
        if (m.HasFlag(Modifiers.Alt)) parts.Add("Alt");
        if (m.HasFlag(Modifiers.Shift)) parts.Add("Mayús");
        if (m.HasFlag(Modifiers.Win)) parts.Add("Win");
        parts.Add(key.ToString());
        return string.Join("+", parts);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
