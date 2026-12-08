using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Coolant.Platform;

/// <summary>
/// Avisa cuando Coolant debe quedarse quieto: suspensión (S3 o Modern Standby), pantalla apagada o sesión
/// bloqueada. En Modern Standby Windows congela las apps de escritorio sin mandar siempre el aviso clásico de
/// suspensión, así que también se mira el estado de la pantalla (GUID_CONSOLE_DISPLAY_STATE).
/// Todos los eventos llegan en el hilo de la interfaz (ventana invisible propia).
/// </summary>
internal sealed class PowerWatcher : NativeWindow, IDisposable
{
    private const int WM_POWERBROADCAST = 0x0218;
    private const int PBT_APMSUSPEND = 0x0004;
    private const int PBT_APMRESUMESUSPEND = 0x0007;
    private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
    private const int PBT_POWERSETTINGCHANGE = 0x8013;
    private static readonly Guid GUID_CONSOLE_DISPLAY_STATE = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct POWERBROADCAST_SETTING { public Guid PowerSetting; public uint DataLength; public uint Data; }

    private readonly IntPtr _notify;
    private readonly SynchronizationContext _ui;

    public bool Suspended { get; private set; }
    public bool DisplayOff { get; private set; }
    public bool Locked { get; private set; }

    /// <summary>Cambió alguno de los tres estados.</summary>
    public event Action? Changed;

    public PowerWatcher()
    {
        _ui = SynchronizationContext.Current ?? throw new InvalidOperationException("Hace falta el hilo de la interfaz.");
        CreateHandle(new CreateParams()); // ventana de nivel superior invisible: recibe WM_POWERBROADCAST
        var guid = GUID_CONSOLE_DISPLAY_STATE;
        _notify = RegisterPowerSettingNotification(Handle, ref guid, 0 /* DEVICE_NOTIFY_WINDOW_HANDLE */);
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_POWERBROADCAST)
        {
            switch ((int)m.WParam)
            {
                case PBT_APMSUSPEND:
                    Set(ref _suspendedField, true);
                    break;
                case PBT_APMRESUMESUSPEND:
                case PBT_APMRESUMEAUTOMATIC:
                    Set(ref _suspendedField, false);
                    break;
                case PBT_POWERSETTINGCHANGE when m.LParam != IntPtr.Zero:
                    var s = Marshal.PtrToStructure<POWERBROADCAST_SETTING>(m.LParam);
                    if (s.PowerSetting == GUID_CONSOLE_DISPLAY_STATE)
                    {
                        // Con la pantalla encendida el equipo está despierto seguro: si el aviso de reanudación
                        // no llegó (pasa con Modern Standby), no nos quedamos "suspendidos" para siempre.
                        if (s.Data != 0) _suspendedField = false;
                        Set(ref _displayOffField, s.Data == 0); // 0 apagada, 1 encendida, 2 atenuada
                        Refresh();
                    }
                    break;
            }
            m.Result = (IntPtr)1;
        }
        base.WndProc(ref m);
    }

    private bool _suspendedField, _displayOffField, _lockedField;

    private void Set(ref bool field, bool value)
    {
        if (field == value) return;
        field = value;
        Refresh();
    }

    private void Refresh()
    {
        if (Suspended == _suspendedField && DisplayOff == _displayOffField && Locked == _lockedField) return;
        Suspended = _suspendedField;
        DisplayOff = _displayOffField;
        Locked = _lockedField;
        Changed?.Invoke();
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        bool? locked = e.Reason switch
        {
            SessionSwitchReason.SessionLock => true,
            SessionSwitchReason.SessionUnlock => false,
            _ => null,
        };
        if (locked is bool l) _ui.Post(_ => Set(ref _lockedField, l), null); // SystemEvents puede llegar desde otro hilo
    }

    public void Dispose()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        if (_notify != IntPtr.Zero) UnregisterPowerSettingNotification(_notify);
        DestroyHandle();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, int flags);

    [DllImport("user32.dll")]
    private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
}
