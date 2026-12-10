<#
  Coolant - 08 Sondear la tabla de ventiladores
  SOLO LECTURA: lee la firma (parámetros) de GetGamingFanTable/SetGamingFanTable sin llamarlos,
  y llama únicamente a GetGamingFanTable. No escribe nada.

  Uso (PowerShell como administrador, desde la raíz del repo):
    .\scripts\probe\08-sondear-tabla-ventiladores.ps1
  Devuelve: el .txt que deja en Escritorio\coolant-probe.
#>
[CmdletBinding()]
param([string]$OutDir = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'coolant-probe'))

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$LogPath = Join-Path $OutDir ("08-tabla-ventiladores-{0}.txt" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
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
$cls = Get-CimClass -Namespace 'root/WMI' | Where-Object {
    $q = $_.CimClassQualifiers | Where-Object Name -eq 'guid'
    $q -and (($q.Value -replace '[{}]', '').ToUpperInvariant() -eq $GUID_GAMING)
} | Select-Object -First 1
$inst = Get-CimInstance -Namespace 'root/WMI' -ClassName $cls.CimClassName | Select-Object -First 1
Write-Host "Clase: $($cls.CimClassName)"

# 1) Firmas: solo metadatos de la clase, no se invoca nada.
foreach ($m in $cls.CimClassMethods | Where-Object { $_.Name -like '*FanTable*' -or $_.Name -like '*FanSpeed*' -or $_.Name -like '*FanBehavior*' }) {
    $mq = ($m.Qualifiers | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ', '
    Write-Host ""
    Write-Host ("{0}  [{1}]" -f $m.Name, $mq)
    foreach ($p in $m.Parameters) {
        $pq = ($p.Qualifiers | ForEach-Object { "$($_.Name)=$($_.Value)" }) -join ', '
        Write-Host ("    {0,-20} {1,-14} {2}" -f $p.Name, $p.CimType, $pq)
    }
}

# 2) Llamadas a GetGamingFanTable (solo Get*).
function Show($label, $r) {
    $parts = foreach ($prop in $r.PSObject.Properties | Where-Object { $_.Name -notin 'PSComputerName', 'ReturnValue' }) {
        $v = $prop.Value
        if ($v -is [array]) { "{0}=[{1}]" -f $prop.Name, (($v | ForEach-Object { '{0:X2}' -f $_ }) -join ' ') }
        elseif ($v -is [ValueType]) { "{0}=0x{1:X}" -f $prop.Name, $v }
        else { "{0}={1}" -f $prop.Name, $v }
    }
    Write-Host ("  {0,-28} {1}" -f $label, ($parts -join '  '))
}

Write-Host ""
Write-Host "Llamadas a GetGamingFanTable:"
$getM = $cls.CimClassMethods['GetGamingFanTable']
$inParams = @($getM.Parameters | Where-Object { $_.Qualifiers.Name -contains 'In' })
if ($inParams.Count -eq 0) {
    Show 'sin entrada' (Invoke-CimMethod -InputObject $inst -MethodName 'GetGamingFanTable')
} else {
    $name = $inParams[0].Name
    $type = $inParams[0].CimType
    Write-Host "  (entrada: $name, $type)"
    # Bitmaps/ids que usan los otros métodos de ventilador: CPU 0x1, GPU 0x4/0x8, ambos 0x9; y 0..3 por si es un índice.
    foreach ($v in 0x0, 0x1, 0x2, 0x3, 0x4, 0x8, 0x9) {
        try {
            $arg = switch -Wildcard ($type) { '*64' { [uint64]$v } '*32' { [uint32]$v } '*16' { [uint16]$v } default { [byte]$v } }
            Show ("{0}=0x{1:X}" -f $name, $v) (Invoke-CimMethod -InputObject $inst -MethodName 'GetGamingFanTable' -Arguments @{ $name = $arg })
        } catch { Write-Warning ("{0}=0x{1:X}: {2}" -f $name, $v, $_.Exception.Message) }
    }
}

Stop-Log
