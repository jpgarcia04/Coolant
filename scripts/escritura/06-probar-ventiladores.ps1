<#
  Coolant - 06 Probar control de ventiladores (ESCRITURA)
  ESCRIBE en el firmware con las mismas llamadas WMI que usan NitroSense y el kernel Linux:
    SetGamingFanBehavior (14): modo 1 = auto, 3 = manual
    SetGamingFanSpeed    (16): velocidad 0-100 % por ventilador (1 = CPU, 4 = GPU)

  Secuencia:
    1. Lee el modo actual.
    2. PRUEBA LA REVERSIÓN PRIMERO: pone modo auto (ya debería estarlo) y comprueba estado 0x0.
       Si eso falla, se para sin tocar nada más.
    3. Pone modo manual y la velocidad pedida durante -Segundos, vigilando RPM y temperaturas.
       Se aborta si la CPU pasa de -MaxCpu °C o la GPU de -MaxGpu °C.
    4. SIEMPRE vuelve a modo auto al final (bloque finally), también con Ctrl+C o error.

  Por defecto sube la velocidad (80 %), que es la dirección segura: más ventilación.
  Velocidad mínima permitida: 30 %.

  Uso (PowerShell como administrador, ventana de NitroSense cerrada):
    .\06-probar-ventiladores.ps1 -Confirmo
    .\06-probar-ventiladores.ps1 -Confirmo -Velocidad 50 -Segundos 20
  Emergencia (volver a automático a mano):
    .\06-probar-ventiladores.ps1 -Confirmo -SoloAuto
#>
[CmdletBinding()]
param(
    [switch]$Confirmo,
    [ValidateRange(30, 100)][int]$Velocidad = 80,
    [ValidateRange(5, 60)][int]$Segundos = 15,
    [int]$MaxCpu = 85,
    [int]$MaxGpu = 80,
    [switch]$SoloAuto,
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'coolant-probe')
)

$ErrorActionPreference = 'Stop'
if (-not $Confirmo) { Write-Warning 'Este script escribe en el firmware. Añade -Confirmo para ejecutarlo.'; return }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$LogPath = Join-Path $OutDir ("06-ventiladores-{0}.txt" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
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

$GUID_GAMING = '7A4DDFE7-5B5D-40B4-8595-4408E0CC7F56'
$FANMODE = @{ 0 = '?(0)'; 1 = 'auto'; 2 = 'máximo'; 3 = 'manual' }
$BOTH = 0x9          # bit0 CPU | bit3 GPU
$MODE_AUTO = 1; $MODE_MANUAL = 3

$cls = Get-CimClass -Namespace 'root/WMI' | Where-Object {
    $q = $_.CimClassQualifiers | Where-Object Name -eq 'guid'
    $q -and (($q.Value -replace '[{}]', '').ToUpperInvariant() -eq $GUID_GAMING)
} | Select-Object -First 1
if (-not $cls) { throw 'No encuentro AcerGamingFunction.' }
$inst = Get-CimInstance -Namespace 'root/WMI' -ClassName $cls.CimClassName | Select-Object -First 1

function Call([string]$method, [uint64]$in, [string]$type) {
    $arg = if ($type -eq 'u32') { [uint32]$in } else { [uint64]$in }
    $r = Invoke-CimMethod -InputObject $inst -MethodName $method -Arguments @{ gmInput = $arg }
    return [uint64]$r.gmOutput
}
function Get-Mode {
    $o = Call 'GetGamingFanBehavior' $BOTH 'u32'
    return @([int](($o -shr 8) -band 3), [int](($o -shr 14) -band 3))
}
function Set-Mode([int]$mode) {
    # bits 15:0 bitmap, 17:16 modo CPU, 23:22 modo GPU
    $in = [uint64]$BOTH -bor ([uint64]$mode -shl 16) -bor ([uint64]$mode -shl 22)
    $st = (Call 'SetGamingFanBehavior' $in 'u64') -band 0xFF
    Write-Host ("  SetGamingFanBehavior(ambos, {0}) -> estado 0x{1:X}" -f $FANMODE[$mode], $st)
    return ($st -eq 0)
}
function Set-Speed([int]$fan, [int]$pct) {
    $in = [uint64]$fan -bor ([uint64]$pct -shl 8)
    $st = (Call 'SetGamingFanSpeed' $in 'u64') -band 0xFF
    Write-Host ("  SetGamingFanSpeed(vent {0}, {1}%) -> estado 0x{2:X}" -f $fan, $pct, $st)
    return ($st -eq 0)
}
function Get-Sensor([int]$id) {
    $o = Call 'GetGamingSysInfo' (0x0001 -bor ($id -shl 8)) 'u32'
    return [int](($o -shr 8) -band 0xFFFF)
}
function Show([string]$label) {
    $m = Get-Mode
    $s = [pscustomobject]@{ cpu = (Get-Sensor 0x01); gpu = (Get-Sensor 0x0A); rpmCpu = (Get-Sensor 0x02); rpmGpu = (Get-Sensor 0x06) }
    Write-Host ("{0,-10} modo CPU={1} GPU={2}  CPU={3}°C  GPU={4}°C  ventCPU={5} RPM  ventGPU={6} RPM" -f `
        $label, $FANMODE[$m[0]], $FANMODE[$m[1]], $s.cpu, $s.gpu, $s.rpmCpu, $s.rpmGpu)
    return $s
}
function Restore-Auto {
    Write-Host "`nVolviendo a modo automático..."
    $ok = Set-Mode $MODE_AUTO
    Start-Sleep -Seconds 2
    [void](Show 'después')
    $m = Get-Mode
    if ($ok -and $m[0] -eq $MODE_AUTO -and $m[1] -eq $MODE_AUTO) { Write-Host 'Modo automático restaurado y verificado.' -ForegroundColor Green }
    else { Write-Warning 'No se pudo verificar el modo automático. Ejecuta: .\06-probar-ventiladores.ps1 -Confirmo -SoloAuto' }
}

if ($SoloAuto) { Restore-Auto; Stop-Log; return }

[void](Show 'antes')

# Paso 2: probar la reversión antes que nada
Write-Host "`nPaso 1: probar la vuelta a automático (no debería cambiar nada)."
if (-not (Set-Mode $MODE_AUTO)) { Write-Warning 'El firmware rechazó el modo auto. Me paro sin tocar nada más.'; Stop-Log; return }
$m = Get-Mode
if ($m[0] -ne $MODE_AUTO -or $m[1] -ne $MODE_AUTO) { Write-Warning 'El modo leído no es auto/auto. Me paro.'; Stop-Log; return }
Write-Host 'Reversión probada.' -ForegroundColor Green

try {
    Write-Host "`nPaso 2: modo manual al $Velocidad % durante $Segundos s."
    if (-not (Set-Mode $MODE_MANUAL)) { throw 'El firmware rechazó el modo manual.' }
    $okCpu = Set-Speed 1 $Velocidad
    $okGpu = Set-Speed 4 $Velocidad
    if (-not ($okCpu -and $okGpu)) { throw 'El firmware rechazó la velocidad.' }
    for ($t = 1; $t -le $Segundos; $t++) {
        Start-Sleep -Seconds 1
        $s = Show "+${t}s"
        if ($s.cpu -gt $MaxCpu -or $s.gpu -gt $MaxGpu) { throw "Temperatura por encima del límite (CPU $($s.cpu) / GPU $($s.gpu)). Aborto." }
    }
}
catch { Write-Warning "$_" }
finally {
    Restore-Auto
    Stop-Log
}
