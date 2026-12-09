<#
  Coolant - 13 Barrido de ventiladores: RPM y ruido frente a % (ESCRITURA)
  ESCRIBE en el firmware, con las mismas dos llamadas ya probadas en 06 y en la app:
    SetGamingFanBehavior (modo 1 = auto, 3 = manual) y SetGamingFanSpeed (1 = CPU, 4 = GPU).
  No usa ninguna escritura nueva. Córrelo solo en tu portátil y sabiendo lo que hace (en este proyecto, con el OK
  explícito del mantenedor; ver AGENTS.md).

  Para qué (docs/curvas.md):
    - Saber qué RPM da cada % en cada ventilador (30 a 100 %), para traducir la curva de fábrica
      (que solo se ve en RPM) a los % que usa Coolant.
    - Ver si el firmware respeta valores intermedios (35 %, 45 %...) o los redondea a decenas,
      como pasa en otros Nitro (OpenSense manda pasos de 10 % por eso).
    - Con -PedirRuido, apuntar los dB que marque una app de sonómetro en el móvil en cada paso.

  Secuencia:
    1. Prueba la vuelta a automático primero (como 06). Si falla, se para.
    2. Modo manual y, para cada %, ambos ventiladores a ese % durante -Segundos. Guarda la mediana
       de RPM de los últimos 5 s. Va de menos a más.
    3. Aborta si la CPU pasa de -MaxCpu °C o la GPU de -MaxGpu °C.
    4. SIEMPRE vuelve a automático al final (finally), también con Ctrl+C o error.

  Cómo correrlo: portátil en reposo (sin juegos ni compilaciones), enchufado, ventana de NitroSense
  y Coolant cerrados (o Coolant en Automático), PowerShell como administrador. Dura unos 5 min.
    .\13-barrido-ventiladores.ps1 -Confirmo
    .\13-barrido-ventiladores.ps1 -Confirmo -PedirRuido      # pide los dB en cada paso
  Para el ruido: móvil a unos 30 cm delante del teclado, en la misma posición todo el rato,
  habitación en silencio. Mide antes el ruido de fondo con el portátil apagado o al 0 % de carga.
  Emergencia: .\06-probar-ventiladores.ps1 -Confirmo -SoloAuto
#>
[CmdletBinding()]
param(
    [switch]$Confirmo,
    [int[]]$Pasos = @(30, 35, 40, 45, 50, 60, 70, 80, 90, 100),
    [ValidateRange(10, 60)][int]$Segundos = 20,
    [int]$MaxCpu = 85,
    [int]$MaxGpu = 80,
    [switch]$PedirRuido,
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'coolant-probe')
)

$ErrorActionPreference = 'Stop'
if (-not $Confirmo) { Write-Warning 'Este script escribe en el firmware. Añade -Confirmo para ejecutarlo.'; return }
$Pasos = $Pasos | Where-Object { $_ -ge 30 -and $_ -le 100 } | Sort-Object -Unique
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$LogPath = Join-Path $OutDir "13-barrido-$stamp.txt"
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
$csv = Join-Path $OutDir "13-barrido-$stamp.csv"

$GUID_GAMING = '7A4DDFE7-5B5D-40B4-8595-4408E0CC7F56'
$FANMODE = @{ 0 = '?(0)'; 1 = 'auto'; 2 = 'máximo'; 3 = 'manual' }
$BOTH = 0x9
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
    $in = [uint64]$BOTH -bor ([uint64]$mode -shl 16) -bor ([uint64]$mode -shl 22)
    $st = (Call 'SetGamingFanBehavior' $in 'u64') -band 0xFF
    Write-Host ("  SetGamingFanBehavior(ambos, {0}) -> estado 0x{1:X}" -f $FANMODE[$mode], $st)
    return ($st -eq 0)
}
function Set-Speed([int]$fan, [int]$pct) {
    $st = (Call 'SetGamingFanSpeed' ([uint64]$fan -bor ([uint64]$pct -shl 8)) 'u64') -band 0xFF
    return ($st -eq 0)
}
function Get-Sensor([int]$id) {
    $o = Call 'GetGamingSysInfo' (0x0001 -bor ($id -shl 8)) 'u32'
    return [int](($o -shr 8) -band 0xFFFF)
}
function Median([int[]]$v) { $s = $v | Sort-Object; return $s[[int][math]::Floor(($s.Count - 1) / 2)] }
function Restore-Auto {
    Write-Host "`nVolviendo a modo automático..."
    $ok = Set-Mode $MODE_AUTO
    Start-Sleep -Seconds 2
    $m = Get-Mode
    if ($ok -and $m[0] -eq $MODE_AUTO -and $m[1] -eq $MODE_AUTO) { Write-Host 'Modo automático restaurado y verificado.' -ForegroundColor Green }
    else { Write-Warning 'No se pudo verificar el modo automático. Ejecuta: .\06-probar-ventiladores.ps1 -Confirmo -SoloAuto' }
}

Write-Host ("Antes: CPU {0} °C, GPU {1} °C, ventCPU {2} RPM, ventGPU {3} RPM (automático)" -f `
    (Get-Sensor 0x01), (Get-Sensor 0x0A), (Get-Sensor 0x02), (Get-Sensor 0x06))
if ($PedirRuido) { $fondo = Read-Host 'dB en reposo, tal como está ahora (Enter para saltar)' }

Write-Host "`nPaso 1: probar la vuelta a automático (no debería cambiar nada)."
if (-not (Set-Mode $MODE_AUTO)) { Write-Warning 'El firmware rechazó el modo auto. Me paro sin tocar nada más.'; Stop-Log; return }
$m = Get-Mode
if ($m[0] -ne $MODE_AUTO -or $m[1] -ne $MODE_AUTO) { Write-Warning 'El modo leído no es auto/auto. Me paro.'; Stop-Log; return }
Write-Host 'Reversión probada.' -ForegroundColor Green

$results = @()
try {
    if (-not (Set-Mode $MODE_MANUAL)) { throw 'El firmware rechazó el modo manual.' }
    foreach ($pct in $Pasos) {
        if (-not ((Set-Speed 1 $pct) -and (Set-Speed 4 $pct))) { throw "El firmware rechazó $pct %." }
        Write-Host ("`n{0} %: esperando {1} s a que se estabilice..." -f $pct, $Segundos)
        $cpuR = @(); $gpuR = @()
        for ($t = 1; $t -le $Segundos; $t++) {
            Start-Sleep -Seconds 1
            $tc = Get-Sensor 0x01; $tg = Get-Sensor 0x0A
            if ($tc -gt $MaxCpu -or $tg -gt $MaxGpu) { throw "Temperatura por encima del límite (CPU $tc / GPU $tg). Aborto." }
            if ($t -gt $Segundos - 5) { $cpuR += Get-Sensor 0x02; $gpuR += Get-Sensor 0x06 }
        }
        $r = [pscustomobject]@{ pct = $pct; rpmCpu = (Median $cpuR); rpmGpu = (Median $gpuR); tCpu = $tc; tGpu = $tg; dB = '' }
        Write-Host ("  {0} %  ->  ventCPU {1} RPM, ventGPU {2} RPM   (CPU {3} °C, GPU {4} °C)" -f $pct, $r.rpmCpu, $r.rpmGpu, $tc, $tg)
        if ($PedirRuido) { $r.dB = Read-Host "  dB que marca el sonómetro ahora (Enter para saltar)" }
        $results += $r
    }
}
catch { Write-Warning "$_" }
finally {
    Restore-Auto
    if ($results.Count) {
        $results | Export-Csv -Path $csv -NoTypeInformation -Encoding UTF8
        Write-Host "`nResumen:"
        $results | Format-Table pct, rpmCpu, rpmGpu, dB, tCpu, tGpu -AutoSize | Out-String | Write-Host
        if ($PedirRuido -and $fondo) { Write-Host "Ruido de fondo / reposo en auto: $fondo dB" }
        Write-Host "CSV: $csv"
    }
    Stop-Log
}
