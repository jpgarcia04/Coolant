<#
  Coolant - 11 Escuchar la tecla Nitro
  SOLO LECTURA: no escribe nada en el hardware ni en Acer. Durante unos segundos escucha:
    1) los eventos WMI de Acer (APGeEvent y AcerGenericEvent, en root\WMI), y
    2) el teclado con un gancho de bajo nivel, pero SOLO registra teclas con código virtual 0xFF
       (las teclas especiales del fabricante) o con los códigos de rastreo 0x75/0xAF que se han visto
       para la tecla NitroSense en otros Nitro. No registra lo que escribes.
  No bloquea ninguna tecla: NitroSense se abrirá como siempre; ciérralo después.

  Uso (PowerShell como administrador, desde la raíz del repo):
    .\scripts\probe\11-escuchar-tecla-nitro.ps1
  Mientras corre, pulsa la tecla NitroSense 3 veces, con unos segundos entre cada una.
  Devuelve: el .txt que deja en Escritorio\coolant-probe.
#>
[CmdletBinding()]
param(
    [int]$Segundos = 25,
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'coolant-probe')
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$LogPath = Join-Path $OutDir ("11-tecla-nitro-{0}.txt" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
Start-Transcript -Path $LogPath | Out-Null
# El encabezado de la transcripción lleva tu nombre de usuario y el del equipo. Stop-Log lo quita al terminar (también si
# el script falla), para que el archivo se pueda adjuntar tal cual en un issue público.
function Stop-Log {
    try { Stop-Transcript | Out-Null } catch { return }
    try {
        $lines = @(Get-Content -LiteralPath $LogPath -Encoding UTF8)
        $stars = @(for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -match '^\uFEFF?\*{10,}\s*$') { $i } })
        if ($stars.Count -ge 2) { Set-Content -LiteralPath $LogPath -Value @($lines | Select-Object -Skip ($stars[1] + 1)) -Encoding UTF8 }
    } catch { Write-Warning "No pude quitar tu nombre de usuario de $LogPath. Bórralo a mano antes de compartir el archivo." }
}
trap { Write-Host "Error: $_" -ForegroundColor Red; Stop-Log; break }

# --- 1) Eventos WMI de Acer ---------------------------------------------------------------
$wmiClasses = @(Get-CimClass -Namespace 'root/WMI' | Where-Object { $_.CimClassName -in 'APGeEvent', 'AcerGenericEvent' })
Write-Host ("Clases de evento encontradas: {0}" -f (($wmiClasses.CimClassName) -join ', '))
foreach ($c in $wmiClasses) {
    Write-Host ("  {0}: {1}" -f $c.CimClassName, (($c.CimClassProperties | ForEach-Object { "$($_.Name):$($_.CimType)" }) -join ', '))
    Register-CimIndicationEvent -Namespace 'root/WMI' -ClassName $c.CimClassName -SourceIdentifier "coolant-$($c.CimClassName)" | Out-Null
}

# --- 2) Gancho de teclado de bajo nivel, solo VK 0xFF ------------------------------------
Add-Type -ReferencedAssemblies System.Windows.Forms -TypeDefinition @"
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

public static class CoolantKeyProbe
{
    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }
    delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int n, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

    static HookProc _proc = Callback; // referencia viva para que el GC no lo libere
    static IntPtr _hook;
    public static readonly ConcurrentQueue<string> Events = new ConcurrentQueue<string>();

    public static bool Start()
    {
        using (var m = Process.GetCurrentProcess().MainModule)
            _hook = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, _proc, GetModuleHandle(m.ModuleName), 0);
        return _hook != IntPtr.Zero;
    }

    public static void Stop() { if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook); }

    static IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
            // Solo teclas de fabricante (VK 0xFF) o los códigos de rastreo que otros proyectos han visto
            // para la tecla NitroSense en otros modelos (0x75 extendido, 0xAF). Nunca letras ni números.
            if (k.vkCode == 0xFF || k.scanCode == 0x75 || k.scanCode == 0xAF)
            {
                string kind = wParam.ToInt32() == 0x100 || wParam.ToInt32() == 0x104 ? "pulsada" : "soltada";
                Events.Enqueue(string.Format("{0:HH:mm:ss.fff} teclado: vk=0x{1:X2} scan={2} (0x{2:X}) flags=0x{3:X} extendida={4} {5}",
                    DateTime.Now, k.vkCode, k.scanCode, k.flags, (k.flags & 1) != 0, kind));
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam); // no se bloquea nada
    }
}
"@

if (-not [CoolantKeyProbe]::Start()) { Write-Warning "No se pudo instalar el gancho de teclado." }

Write-Host ""
Write-Host "Escuchando $Segundos s. Pulsa ahora la tecla NitroSense 3 veces, con unos segundos entre cada una."
$end = (Get-Date).AddSeconds($Segundos)
while ((Get-Date) -lt $end) {
    [System.Windows.Forms.Application]::DoEvents() # el gancho necesita que este hilo procese mensajes
    $line = $null
    while ([CoolantKeyProbe]::Events.TryDequeue([ref]$line)) { Write-Host "  $line" }
    foreach ($e in @(Get-Event -ErrorAction SilentlyContinue | Where-Object SourceIdentifier -like 'coolant-*')) {
        $inst = $e.SourceEventArgs.NewEvent
        $props = ($inst.CimInstanceProperties | Where-Object { $_.Name -notin 'SECURITY_DESCRIPTOR', 'TIME_CREATED', 'InstanceName', 'Active' } |
            ForEach-Object {
                $v = $_.Value
                if ($v -is [array]) { "{0}=[{1}]" -f $_.Name, (($v | ForEach-Object { '{0:X2}' -f $_ }) -join ' ') }
                elseif ($v -is [ValueType]) { "{0}=0x{1:X}" -f $_.Name, $v }
                else { "{0}={1}" -f $_.Name, $v }
            }) -join '  '
        Write-Host ("  {0:HH:mm:ss.fff} WMI {1}: {2}" -f $e.TimeGenerated, $inst.CimClass.CimClassName, $props)
        Remove-Event -EventIdentifier $e.EventIdentifier
    }
    Start-Sleep -Milliseconds 20
}

[CoolantKeyProbe]::Stop()
Get-EventSubscriber -ErrorAction SilentlyContinue | Where-Object SourceIdentifier -like 'coolant-*' | Unregister-Event
Write-Host ""
Write-Host "Procesos de Acer/NitroSense en marcha (para saber quién abrió la ventana):"
Get-CimInstance Win32_Process | Where-Object { $_.Name -match 'Nitro|Acer|PS[A-Z]|Predator|QA' } |
    ForEach-Object { Write-Host ("  {0,-40} PID {1,-6} padre {2}" -f $_.Name, $_.ProcessId, $_.ParentProcessId) }

Stop-Log
