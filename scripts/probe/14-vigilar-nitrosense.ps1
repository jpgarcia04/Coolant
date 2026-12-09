<#
  Coolant - 14 Vigilar la convivencia con NitroSense
  SOLO LECTURA: cada 2 s lee el perfil, el modo de los ventiladores, el límite de carga, si está
  enchufado y si NitroSense/Coolant están abiertos, y apunta una línea cada vez que algo cambia.
  Solo llama a métodos Get*. No escribe nada.

  Uso (PowerShell como administrador, desde la raíz del repo):
    .\scripts\probe\14-vigilar-nitrosense.ps1            # 20 minutos
    .\scripts\probe\14-vigilar-nitrosense.ps1 -Minutos 30
  Se puede parar con Ctrl+C; el registro queda guardado igual.
  Devuelve: el .txt que deja en Escritorio\coolant-probe.
#>
[CmdletBinding()]
param(
    [int]$Minutos = 20,
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'coolant-probe')
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$LogPath = Join-Path $OutDir ("14-nitrosense-{0}.txt" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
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

function Find-AcerClass([string]$guid) {
    Get-CimClass -Namespace 'root/WMI' | Where-Object {
        $q = $_.CimClassQualifiers | Where-Object Name -eq 'guid'
        $q -and (($q.Value -replace '[{}]', '').ToUpperInvariant() -eq $guid)
    } | Select-Object -First 1
}
$gCls = Find-AcerClass '7A4DDFE7-5B5D-40B4-8595-4408E0CC7F56'
$gaming = Get-CimInstance -Namespace 'root/WMI' -ClassName $gCls.CimClassName | Select-Object -First 1
$bCls = Find-AcerClass '79772EC5-04B1-4BFD-843C-61E7F77B6CC9'
$battery = if ($bCls) { Get-CimInstance -Namespace 'root/WMI' -ClassName $bCls.CimClassName | Select-Object -First 1 }

$PROFILES = @{ 0 = 'Silencioso'; 1 = 'Equilibrado'; 4 = 'Rendimiento'; 5 = 'Turbo'; 6 = 'Eco' }
$FANMODE = @{ 0 = '?'; 1 = 'auto'; 2 = 'máximo'; 3 = 'manual' }

function Get-Gaming([string]$method, [uint32]$arg) {
    if ($method -notlike 'Get*') { throw "Me niego: $method no es Get*." }
    [uint64](Invoke-CimMethod -InputObject $gaming -MethodName $method -Arguments @{ gmInput = $arg }).gmOutput
}

function Read-State {
    $s = [ordered]@{}
    try {
        $o = Get-Gaming 'GetGamingMiscSetting' 0x0B
        $s.Perfil = if (($o -band 0xFF) -eq 0) { $v = [int](($o -shr 8) -band 0xFF); if ($PROFILES.ContainsKey($v)) { $PROFILES[$v] } else { "?($v)" } } else { 'error' }
    } catch { $s.Perfil = 'error' }
    try {
        $o = Get-Gaming 'GetGamingFanBehavior' 0x9
        $s.Ventiladores = "CPU {0} / GPU {1}" -f $FANMODE[[int](($o -shr 8) -band 3)], $FANMODE[[int](($o -shr 14) -band 3)]
    } catch { $s.Ventiladores = 'error' }
    if ($battery) {
        try {
            $r = Invoke-CimMethod -InputObject $battery -MethodName 'GetBatteryHealthControlStatus' `
                -Arguments @{ uBatteryNo = [byte]1; uFunctionQuery = [byte]1; uReserved = [byte[]](0, 0) }
            $s.Limite80 = if (@($r.uFunctionStatus)[0] -ne 0) { 'sí' } else { 'no' }
        } catch { $s.Limite80 = 'error' }
    }
    $b = Get-CimInstance Win32_Battery | Select-Object -First 1
    $s.Enchufe = if ($b.BatteryStatus -eq 2) { 'enchufado' } elseif ($b) { 'batería' } else { '?' }
    $procs = Get-Process -ErrorAction SilentlyContinue
    $s.NitroSense = if ($procs | Where-Object { $_.ProcessName -match 'NitroSense' -and $_.MainWindowHandle -ne 0 }) { 'ventana abierta' }
                    elseif ($procs | Where-Object { $_.ProcessName -match 'NitroSense' }) { 'en segundo plano' } else { 'cerrado' }
    $s.Coolant = if ($procs | Where-Object ProcessName -eq 'Coolant') { 'abierto' } else { 'cerrado' }
    $s
}

function Format-State($s) { ($s.Keys | ForEach-Object { "{0}={1}" -f $_, $s[$_] }) -join '  ' }

Write-Host "Vigilando $Minutos min. Haz las pruebas cuando quieras; cada cambio sale en una línea."
Write-Host ""
$prev = Read-State
$batt = (Get-CimInstance Win32_Battery | Select-Object -First 1).EstimatedChargeRemaining
Write-Host ("{0:HH:mm:ss} INICIO  {1}  (carga {2} %)" -f (Get-Date), (Format-State $prev), $batt)

$end = (Get-Date).AddMinutes($Minutos)
$last = Get-Date
$lastBeat = Get-Date
try {
    while ((Get-Date) -lt $end) {
        Start-Sleep -Seconds 2
        $now = Get-Date
        $gap = ($now - $last).TotalSeconds
        if ($gap -gt 15) { Write-Host ("{0:HH:mm:ss} ** hueco de {1:N0} s: el portátil estuvo suspendido o muy ocupado" -f $now, $gap) -ForegroundColor Yellow }
        $last = $now

        $cur = Read-State
        $changes = foreach ($k in $cur.Keys) { if ("$($cur[$k])" -ne "$($prev[$k])") { "{0}: {1} -> {2}" -f $k, $prev[$k], $cur[$k] } }
        if ($changes) {
            Write-Host ("{0:HH:mm:ss} CAMBIO  {1}" -f $now, ($changes -join '   ')) -ForegroundColor Cyan
            $prev = $cur
        }
        if (($now - $lastBeat).TotalSeconds -ge 60) {
            Write-Host ("{0:HH:mm:ss} sigue   {1}" -f $now, (Format-State $cur)) -ForegroundColor DarkGray
            $lastBeat = $now
        }
    }
} finally {
    Write-Host ("{0:HH:mm:ss} FIN     {1}" -f (Get-Date), (Format-State (Read-State)))
    Stop-Log
}
