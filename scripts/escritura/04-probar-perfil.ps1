<#
  Coolant - 04 Probar cambio de perfil (PRIMERA ESCRITURA)
  ESCRIBE en el firmware: cambia el perfil de rendimiento con SetGamingMiscSetting
  (índice 0x0B), la misma llamada que usa NitroSense. Solo eso.

  Seguridad:
    - No hace nada sin el parámetro -Confirmo.
    - Solo permite perfiles que el propio firmware anuncia como soportados (0x0A). Nunca Turbo.
    - Lee y guarda el perfil actual antes de escribir, y SIEMPRE lo restaura al final
      (bloque finally), aunque algo falle o pulses Ctrl+C.
    - Durante la prueba vigila si algo (por ejemplo el servicio de NitroSense) cambia el
      perfil por su cuenta.

  Uso (PowerShell como administrador, ventana de NitroSense cerrada):
    .\04-probar-perfil.ps1 -Confirmo                 # prueba Equilibrado 30 s y vuelve
    .\04-probar-perfil.ps1 -Confirmo -Destino 0      # Silencioso
  Restaurar a mano si hiciera falta (ejemplo para volver a Rendimiento = 4):
    .\04-probar-perfil.ps1 -Confirmo -SoloRestaurar 4
#>
[CmdletBinding()]
param(
    [switch]$Confirmo,
    [ValidateSet(0, 1, 4, 6)][int]$Destino = 1,
    [int]$Segundos = 30,
    [ValidateSet(-1, 0, 1, 4, 6)][int]$SoloRestaurar = -1,
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'coolant-probe')
)

$ErrorActionPreference = 'Stop'
if (-not $Confirmo) { Write-Warning 'Este script escribe en el firmware. Añade -Confirmo para ejecutarlo.'; return }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$LogPath = Join-Path $OutDir ("04-perfil-{0}.txt" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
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
$NAMES = @{ 0 = 'Silencioso'; 1 = 'Equilibrado'; 4 = 'Rendimiento'; 5 = 'Turbo'; 6 = 'Eco' }

$cls = Get-CimClass -Namespace 'root/WMI' | Where-Object {
    $q = $_.CimClassQualifiers | Where-Object Name -eq 'guid'
    $q -and (($q.Value -replace '[{}]', '').ToUpperInvariant() -eq $GUID_GAMING)
} | Select-Object -First 1
if (-not $cls) { throw 'No encuentro AcerGamingFunction.' }
$inst = Get-CimInstance -Namespace 'root/WMI' -ClassName $cls.CimClassName | Select-Object -First 1

function Get-Misc([int]$index) {
    $r = Invoke-CimMethod -InputObject $inst -MethodName 'GetGamingMiscSetting' -Arguments @{ gmInput = [uint32]$index }
    $o = [uint64]$r.gmOutput
    if (($o -band 0xFF) -ne 0) { throw ("GetGamingMiscSetting(0x{0:X}) estado 0x{1:X}" -f $index, ($o -band 0xFF)) }
    return [int](($o -shr 8) -band 0xFF)
}
function Set-Profile([int]$value) {
    # Única escritura permitida en este script: índice 0x0B (perfil)
    $in = [uint64](0x0B -bor ($value -shl 8))
    $r = Invoke-CimMethod -InputObject $inst -MethodName 'SetGamingMiscSetting' -Arguments @{ gmInput = $in }
    $st = [uint64]$r.gmOutput -band 0xFF
    Write-Host ("  SetGamingMiscSetting(0x0B, {0} {1}) -> estado 0x{2:X}" -f $value, $NAMES[$value], $st)
    return ($st -eq 0)
}
function Get-Sensor([int]$id) {
    $r = Invoke-CimMethod -InputObject $inst -MethodName 'GetGamingSysInfo' -Arguments @{ gmInput = [uint32](0x0001 -bor ($id -shl 8)) }
    return [int](([uint64]$r.gmOutput -shr 8) -band 0xFFFF)
}
function Show-State($label) {
    $p = Get-Misc 0x0B
    Write-Host ("{0,-10} perfil={1} ({2})  CPU={3}°C  GPU={4}°C  ventCPU={5} RPM  ventGPU={6} RPM" -f `
        $label, $p, $NAMES[$p], (Get-Sensor 0x01), (Get-Sensor 0x0A), (Get-Sensor 0x02), (Get-Sensor 0x06))
    return $p
}

if ($SoloRestaurar -ge 0) {
    [void](Set-Profile $SoloRestaurar); [void](Show-State 'ahora'); Stop-Log; return
}

$supported = Get-Misc 0x0A
if (-not ($supported -band (1 -shl $Destino))) { throw "El firmware no anuncia el perfil $Destino como soportado (bitmap 0x$('{0:X}' -f $supported))." }

$orig = Show-State 'antes'
if ($orig -eq $Destino) { Write-Warning "Ya estás en $($NAMES[$Destino]). Elige otro -Destino."; Stop-Log; return }
Write-Host "Perfil original guardado: $orig ($($NAMES[$orig])). Se restaurará al final pase lo que pase."

try {
    if (-not (Set-Profile $Destino)) { throw 'El firmware rechazó el cambio.' }
    $cambios = 0
    for ($s = 2; $s -le $Segundos; $s += 2) {
        Start-Sleep -Seconds 2
        $p = Show-State "+${s}s"
        if ($p -ne $Destino) { $cambios++; Write-Warning "El perfil cambió solo a $p ($($NAMES[$p])): algo lo está pisando." }
    }
    if ($cambios -eq 0) { Write-Host "El perfil se mantuvo $Segundos s sin que nadie lo pisara." -ForegroundColor Green }
}
finally {
    Write-Host "`nRestaurando perfil original ($orig $($NAMES[$orig]))..."
    $ok = Set-Profile $orig
    Start-Sleep -Seconds 1
    $now = Show-State 'después'
    if ($ok -and $now -eq $orig) { Write-Host 'Restaurado correctamente.' -ForegroundColor Green }
    else { Write-Warning "No se pudo verificar la restauración. Ejecuta: .\04-probar-perfil.ps1 -Confirmo -SoloRestaurar $orig" }
    Stop-Log
}
