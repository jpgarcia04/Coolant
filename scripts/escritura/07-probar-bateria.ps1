<#
  Coolant - 07 Probar límite de carga de batería (ESCRITURA)
  ESCRIBE en el firmware con BatteryControl.SetBatteryHealthControl (método 21), la interfaz que
  usa Acer Care Center. Solo toca el "modo salud" (límite del 80 %), nunca la calibración.

  Secuencia:
    1. Lee el estado actual del modo salud (GetBatteryHealthControlStatus) y lo guarda.
    2. Lo cambia al contrario (si está activo, lo desactiva = carga al 100 %).
    3. Vigila -Segundos el estado y si la batería empieza a cargar.
    4. SIEMPRE restaura el estado original al final (bloque finally).

  Uso (PowerShell como administrador, con el cargador conectado para ver el efecto):
    .\07-probar-bateria.ps1 -Confirmo
  Restaurar a mano:
    .\07-probar-bateria.ps1 -Confirmo -SoloPoner 1    # límite 80 % activo
    .\07-probar-bateria.ps1 -Confirmo -SoloPoner 0    # sin límite (100 %)
#>
[CmdletBinding()]
param(
    [switch]$Confirmo,
    [ValidateRange(10, 120)][int]$Segundos = 30,
    [ValidateSet(-1, 0, 1)][int]$SoloPoner = -1,
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'coolant-probe')
)

$ErrorActionPreference = 'Stop'
if (-not $Confirmo) { Write-Warning 'Este script escribe en el firmware. Añade -Confirmo para ejecutarlo.'; return }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$LogPath = Join-Path $OutDir ("07-bateria-{0}.txt" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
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

$inst = Get-CimInstance -Namespace 'root/WMI' -ClassName 'BatteryControl' | Select-Object -First 1
if (-not $inst) { throw 'No encuentro BatteryControl.' }

function Get-Health {
    $r = Invoke-CimMethod -InputObject $inst -MethodName 'GetBatteryHealthControlStatus' -Arguments @{
        uBatteryNo = [byte]1; uFunctionQuery = [byte]1; uReserved = [byte[]](0, 0) }
    if (-not ($r.uFunctionList -band 1)) { throw 'El firmware no anuncia el modo salud.' }
    return [int](@($r.uFunctionStatus)[0] -ne 0)
}
function Set-Health([int]$on) {
    $r = Invoke-CimMethod -InputObject $inst -MethodName 'SetBatteryHealthControl' -Arguments @{
        uBatteryNo = [byte]1; uFunctionMask = [byte]1; uFunctionStatus = [byte]$on; uReservedIn = [byte[]](0, 0, 0, 0, 0) }
    Write-Host ("  SetBatteryHealthControl(salud={0}) -> uReturn={1} uReservedOut={2}" -f $on, $r.uReturn, $r.uReservedOut)
    # El significado de uReturn no está documentado: el éxito se decide releyendo el estado.
}
function Show([string]$label) {
    $h = Get-Health
    $b = Get-CimInstance -Namespace 'root/WMI' -ClassName 'BatteryStatus' -ErrorAction SilentlyContinue | Select-Object -First 1
    $pct = (Get-CimInstance Win32_Battery | Select-Object -First 1).EstimatedChargeRemaining
    Write-Host ("{0,-10} límite80={1}  carga={2}%  enchufado={3}  cargando={4}  ritmo={5} mW" -f `
        $label, $(if ($h) { 'sí' } else { 'no' }), $pct, $b.PowerOnline, $b.Charging, $b.ChargeRate)
    return $h
}

if ($SoloPoner -ge 0) { Set-Health $SoloPoner; Start-Sleep 1; [void](Show 'ahora'); Stop-Log; return }

$orig = Show 'antes'
$target = 1 - $orig
Write-Host "Estado original guardado: límite80=$orig. Se restaurará al final pase lo que pase."

try {
    Set-Health $target
    Start-Sleep -Seconds 1
    if ((Get-Health) -ne $target) { throw 'El estado no cambió: el firmware no aceptó la escritura.' }
    for ($t = 3; $t -le $Segundos; $t += 3) {
        Start-Sleep -Seconds 3
        $h = Show "+${t}s"
        if ($h -ne $target) { Write-Warning 'El estado cambió solo: algo (¿servicio de Acer?) lo está pisando.' }
    }
}
catch { Write-Warning "$_" }
finally {
    Write-Host "`nRestaurando estado original (límite80=$orig)..."
    Set-Health $orig
    Start-Sleep -Seconds 2
    $now = Show 'después'
    if ($now -eq $orig) { Write-Host 'Restaurado correctamente.' -ForegroundColor Green }
    else { Write-Warning "No se pudo verificar. Ejecuta: .\07-probar-bateria.ps1 -Confirmo -SoloPoner $orig" }
    Stop-Log
}
