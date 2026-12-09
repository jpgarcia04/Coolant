<#
  Coolant - 05 Leer ventiladores
  SOLO LECTURA: GetGamingFanBehavior (15), GetGamingFanSpeed (17) y GetGamingFanTable (19).
  No escribe nada.

  Uso (PowerShell como administrador):
    .\05-leer-ventiladores.ps1
#>
[CmdletBinding()]
param([string]$OutDir = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'coolant-probe'))

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$LogPath = Join-Path $OutDir ("05-ventiladores-{0}.txt" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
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

$cls = Get-CimClass -Namespace 'root/WMI' | Where-Object {
    $q = $_.CimClassQualifiers | Where-Object Name -eq 'guid'
    $q -and (($q.Value -replace '[{}]', '').ToUpperInvariant() -eq $GUID_GAMING)
} | Select-Object -First 1
$inst = Get-CimInstance -Namespace 'root/WMI' -ClassName $cls.CimClassName | Select-Object -First 1

function Call-Get([string]$method, $arg) {
    if ($method -notlike 'Get*') { throw "Me niego: $method no es Get*." }
    $a = @{}; if ($null -ne $arg) { $a.gmInput = [uint32]$arg }
    $r = Invoke-CimMethod -InputObject $inst -MethodName $method -Arguments $a
    return [uint64]$r.gmOutput
}
function Hex($v) { '0x{0:X16}' -f [uint64]$v }

# Modo: entrada = bitmap (bit0 CPU, bit3 GPU)
foreach ($pair in @(@('CPU', 0x1), @('GPU', 0x8), @('ambos', 0x9))) {
    $o = Call-Get 'GetGamingFanBehavior' $pair[1]
    Write-Host ("GetGamingFanBehavior({0,-5}) = {1}  estado=0x{2:X}  CPU={3}  GPU={4}" -f $pair[0], (Hex $o), ($o -band 0xFF),
        $FANMODE[[int](($o -shr 8) -band 3)], $FANMODE[[int](($o -shr 14) -band 3)])
}

# Velocidad: entrada = id (1 CPU, 4 GPU)
foreach ($pair in @(@('CPU', 1), @('GPU', 4))) {
    $o = Call-Get 'GetGamingFanSpeed' $pair[1]
    Write-Host ("GetGamingFanSpeed({0}) = {1}  estado=0x{2:X}  valor={3}%" -f $pair[0], (Hex $o), ($o -band 0xFF), (($o -shr 8) -band 0xFF))
}

# Curva: sin entrada. Formato desconocido: se imprime en crudo, byte a byte.
try {
    $o = Call-Get 'GetGamingFanTable' $null
    $bytes = [BitConverter]::GetBytes([uint64]$o)
    Write-Host ("GetGamingFanTable() = {0}  bytes(LE)= {1}" -f (Hex $o), (($bytes | ForEach-Object { '{0:X2}' -f $_ }) -join ' '))
} catch { Write-Warning "GetGamingFanTable falló: $_" }

Stop-Log
