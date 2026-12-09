<#
  Coolant - 03 Leer sensores, perfil, ventiladores y batería
  SOLO LECTURA: invoca únicamente métodos Get* de las clases WMI de Acer, de una
  lista blanca cerrada. Si un método no empieza por "Get", el script se niega.
  Nada de Set*. No cambia perfiles, ventiladores ni batería.

  Requisito: haber corrido 01-sondeo-wmi.ps1 (para saber que las clases existen).
  Uso (PowerShell como administrador):
    Set-ExecutionPolicy -Scope Process Bypass
    .\03-leer-sensores.ps1
    .\03-leer-sensores.ps1 -Repetir 10     # 10 lecturas, una por segundo
#>
[CmdletBinding()]
param(
    [int]$Repetir = 1,
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'coolant-probe')
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$LogPath = Join-Path $OutDir ("03-sensores-{0}.txt" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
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

$GUID_GAMING  = '7A4DDFE7-5B5D-40B4-8595-4408E0CC7F56'
$GUID_BATTERY = '79772EC5-04B1-4BFD-843C-61E7F77B6CC9'
# Lista blanca: GUID -> IDs de método permitidos (todos Get*)
# Ojo: PowerShell no distingue mayúsculas en nombres de variable, por eso los GUID llevan prefijo.
$ALLOWED = @{ $GUID_GAMING = @(4, 5, 15, 17, 23); $GUID_BATTERY = @(20) }

function Find-ClassByGuid($guid) {
    Get-CimClass -Namespace 'root/WMI' | Where-Object {
        $q = $_.CimClassQualifiers | Where-Object Name -eq 'guid'
        $q -and (($q.Value -replace '[{}]', '').ToUpperInvariant() -eq $guid)
    } | Select-Object -First 1
}

function Convert-Arg($value, $cimType) {
    switch -Wildcard ("$cimType") {
        'UInt8'      { return [byte]$value }
        'UInt16'     { return [uint16]$value }
        'UInt32'     { return [uint32]$value }
        'UInt64'     { return [uint64]$value }
        'UInt8Array' { return [byte[]]$value }
        default      { return $value }
    }
}

# Invoca un Get* por ID de método. $inputs = valores en el orden de los parámetros "in".
function Invoke-AcerGet($cls, $guid, [int]$methodId, [object[]]$inputs) {
    if ($ALLOWED[$guid] -notcontains $methodId) { throw "Método $methodId no está en la lista blanca." }
    $m = $cls.CimClassMethods | Where-Object { ($_.Qualifiers | Where-Object Name -eq 'WmiMethodId').Value -eq $methodId }
    if (-not $m) { throw "La clase $($cls.CimClassName) no tiene método con id $methodId." }
    if ($m.Name -notlike 'Get*') { throw "Me niego: $($m.Name) no es un Get*." }

    $ins = @($m.Parameters | Where-Object { $_.Qualifiers.Name -contains 'In' } |
             Sort-Object { [int](($_.Qualifiers | Where-Object Name -eq 'ID').Value) })
    $args_ = @{}
    for ($k = 0; $k -lt $ins.Count; $k++) {
        $v = if ($k -lt $inputs.Count) { $inputs[$k] } else { 0 }
        $args_[$ins[$k].Name] = Convert-Arg $v $ins[$k].CimType
    }
    $inst = Get-CimInstance -Namespace 'root/WMI' -ClassName $cls.CimClassName | Select-Object -First 1
    $r = Invoke-CimMethod -InputObject $inst -MethodName $m.Name -Arguments $args_
    $outs = @($m.Parameters | Where-Object { $_.Qualifiers.Name -contains 'Out' })
    $res = [ordered]@{ _metodo = $m.Name }
    foreach ($o in $outs) { $res[$o.Name] = $r.($o.Name) }
    return $res
}

function First-Out($res) { foreach ($k in $res.Keys) { if ($k -ne '_metodo') { return [uint64]$res[$k] } } }
function Hex($v) { '0x{0:X}' -f [uint64]$v }

$gaming = Find-ClassByGuid $GUID_GAMING
$battery = Find-ClassByGuid $GUID_BATTERY
Write-Host "Clase gaming:  $(if ($gaming) { $gaming.CimClassName } else { 'NO ENCONTRADA' })"
Write-Host "Clase batería: $(if ($battery) { $battery.CimClassName } else { 'NO ENCONTRADA' })"

# Hashtable normal: en un [ordered], $x[1] es la posición 1, no la clave 1.
$SENSOR_IDS = @(0x01, 0x02, 0x03, 0x06, 0x0A)
$SENSORS = @{ 0x01 = 'Temp CPU (°C)'; 0x02 = 'Ventilador CPU (RPM)'; 0x03 = 'Temp externa (°C)'
              0x06 = 'Ventilador GPU (RPM)'; 0x0A = 'Temp GPU (°C)' }
$PROFILES = @{ 0 = 'Silencioso'; 1 = 'Equilibrado'; 4 = 'Rendimiento'; 5 = 'Turbo'; 6 = 'Eco' }
$FANMODE = @{ 1 = 'auto'; 2 = 'máximo'; 3 = 'manual' }

if ($gaming) {
    # Sensores soportados: GetGamingSysInfo(0x0000) -> bits 39:24
    try {
        $o = First-Out (Invoke-AcerGet $gaming $GUID_GAMING 5 @(0x0000))
        $bitmap = ($o -shr 24) -band [uint64]0xFFFF
        Write-Host "`nSensores soportados: salida=$(Hex $o) bitmap=$(Hex $bitmap) estado=$(Hex ($o -band 0xFF))"
        $supported = @($SENSOR_IDS | Where-Object { $bitmap -band ([uint64]1 -shl ($_ - 1)) })
        $SENSOR_IDS | ForEach-Object { Write-Host ("   {0,-22} {1}" -f $SENSORS[$_], $(if ($supported -contains $_) { 'sí' } else { 'no' })) }
    } catch { Write-Warning "GetGamingSysInfo(soportados) falló: $_"; $supported = $SENSOR_IDS }

    # Perfil actual y perfiles soportados: GetGamingMiscSetting(0x0B) y (0x0A)
    foreach ($idx in 0x0B, 0x0A) {
        try {
            $o = First-Out (Invoke-AcerGet $gaming $GUID_GAMING 23 @($idx))
            $val = ($o -shr 8) -band 0xFF
            if ($idx -eq 0x0B) { Write-Host "`nPerfil actual: $(Hex $val) = $($PROFILES[[int]$val])  (estado $(Hex ($o -band 0xFF)))" }
            else {
                $names = @($PROFILES.Keys | Sort-Object | Where-Object { $val -band (1 -shl $_) } | ForEach-Object { $PROFILES[$_] })
                Write-Host "Perfiles soportados: $(Hex $val) = $($names -join ', ')  (estado $(Hex ($o -band 0xFF)))"
            }
        } catch { Write-Warning "GetGamingMiscSetting($(Hex $idx)) falló: $_" }
    }

    # Modo de ventiladores: GetGamingFanBehavior(bit0 CPU | bit3 GPU)
    try {
        $o = First-Out (Invoke-AcerGet $gaming $GUID_GAMING 15 @(0x0009))
        Write-Host ("Modo ventiladores: CPU={0} GPU={1}  (salida {2})" -f $FANMODE[[int](($o -shr 8) -band 3)], $FANMODE[[int](($o -shr 14) -band 3)], (Hex $o))
    } catch { Write-Warning "GetGamingFanBehavior falló: $_" }

    for ($n = 1; $n -le $Repetir; $n++) {
        $line = @((Get-Date -Format 'HH:mm:ss'))
        foreach ($s in $supported) {
            try {
                $o = First-Out (Invoke-AcerGet $gaming $GUID_GAMING 5 @(0x0001 -bor ($s -shl 8)))
                $st = $o -band 0xFF
                $line += "{0}={1}{2}" -f $SENSORS[$s], (($o -shr 8) -band 0xFFFF), $(if ($st) { " (estado $(Hex $st))" } else { '' })
            } catch { $line += "$($SENSORS[$s])=error" }
        }
        foreach ($fan in 1, 4) {
            try {
                $o = First-Out (Invoke-AcerGet $gaming $GUID_GAMING 17 @($fan))
                $line += "Vel. objetivo vent.{0}={1}%" -f $fan, (($o -shr 8) -band 0xFF)
            } catch { }
        }
        Write-Host ($line -join '  |  ')
        if ($n -lt $Repetir) { Start-Sleep -Seconds 1 }
    }
}

if ($battery) {
    # GetBatteryHealthControlStatus(uBatteryNo=1, uFunctionQuery=1, uReserved=[0,0])
    try {
        $r = Invoke-AcerGet $battery $GUID_BATTERY 20 @(1, 1, [byte[]](0, 0))
        Write-Host "`nBatería (GetBatteryHealthControlStatus):"
        foreach ($k in $r.Keys) { Write-Host ("   {0} = {1}" -f $k, (@($r[$k]) -join ',')) }
        Write-Host '   Lectura: uFunctionList bit0=modo salud soportado, bit1=calibración; uFunctionStatus[0]!=0 => límite 80 % activo.'
    } catch { Write-Warning "GetBatteryHealthControlStatus falló: $_" }
}

Stop-Log
Write-Host "`nGuardado en: $LogPath" -ForegroundColor Green
