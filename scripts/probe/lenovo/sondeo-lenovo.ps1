<#
  Coolant - Sondeo de portátiles Lenovo (Legion, LOQ, IdeaPad Gaming)
  SOLO LECTURA. No cambia modos, ventiladores, batería ni ningún ajuste.

  Qué hace:
    1. Apunta el modelo, la versión de BIOS, la CPU, la GPU y la versión de Windows.
    2. Lista las clases WMI de Lenovo con la firma de sus métodos (sin llamarlos).
    3. Lee las tablas en las que el firmware anuncia qué soporta (ventiladores, límites).
    4. Llama solo a los métodos de lectura de $Permitidos: modo actual, temperaturas y RPM.
    5. Apunta qué programas de Lenovo y de monitorización hay, y cuánta RAM usan.

  Por qué una lista cerrada y no "todo lo que empiece por Get": en Lenovo el nombre engaña. Por ejemplo,
  IsRestoreOCValue recibe una entrada descrita como "Clean this flag", así que puede cambiar algo.

  Qué NO guarda: nombre de usuario, nombre del equipo, número de serie, UUID ni rutas de archivos.
  No envía nada a ningún sitio: deja un .zip en el Escritorio y tú decides a quién se lo pasas.

  Uso: doble clic en SONDEAR.cmd, o en PowerShell como administrador:
    Set-ExecutionPolicy -Scope Process Bypass
    .\sondeo-lenovo.ps1                 # todo
    .\sondeo-lenovo.ps1 -SoloEnumerar   # sin llamar a ningún método (pasos 1, 2 y 5)
#>
[CmdletBinding()]
param(
    [switch]$SoloEnumerar,
    [ValidateRange(1, 30)][int]$Repetir = 5,
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'coolant-lenovo'),
    [switch]$Pausa,       # espera una tecla al final (lo usa SONDEAR.cmd)
    [switch]$NoElevar     # no pide permisos de administrador (pruebas)
)

$ErrorActionPreference = 'Stop'
$VERSION_SONDEO = 1

# --- Permisos ---------------------------------------------------------------
$isAdmin = $false
try {
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
               ).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
} catch { }

if (-not $isAdmin -and -not $NoElevar) {
    Write-Host 'Windows va a pedir permiso de administrador: hace falta para leer el firmware.'
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Repetir', $Repetir, '-OutDir', "`"$OutDir`"", '-Pausa')
    if ($SoloEnumerar) { $argList += '-SoloEnumerar' }
    try { Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList $argList }
    catch {
        Write-Warning 'Sin ese permiso no se puede sondear. No se ha leído ni guardado nada.'
        if ($Pausa) { [void](Read-Host 'Pulsa Intro para cerrar') }
    }
    return
}

# --- Lo que se sabe de Lenovo (fuentes en docs/propuestas/multimarca.md) ------
$GUIDS = @{
    '887B54E3-DDDC-4B2C-8B88-68A26A8835D0' = 'Gamezone: modos, temperaturas'
    'DC2A8805-3A8C-41BA-A6F7-092E0089CD3B' = 'Other Mode: RPM, limites de potencia, carga'
    '92549549-4BDE-4F06-AC04-CE8BF898DBAA' = 'Fan Method: tabla de ventiladores'
    '362A3AFE-3D96-4665-8530-96DAD5BB300E' = 'Capacidades 00'
    '7A8F5407-CB67-4D6E-B547-39B3BE018154' = 'Capacidades 01'
    'BBF1F790-6C2F-422B-BC8C-4E7369C7F6AB' = 'Capacidades 02'
    'B642801B-3D21-45DE-90AE-6E86F164FB21' = 'RPM minimas y maximas'
    'D320289E-8FEA-41E0-86F9-611D83151B5F' = 'Evento: cambio de modo (Fn+Q)'
    'D320289E-8FEA-41E0-86F9-911D83151B5F' = 'Evento: modo termico real'
}

# Los únicos métodos que este script puede llamar. Clase -> método -> número exacto de entradas.
$Permitidos = @{
    'LENOVO_GAMEZONE_DATA' = @{
        'IsSupportSmartFan'  = 0
        'GetSmartFanMode'    = 0
        'GetSmartFanSetting' = 0
        'GetThermalMode'     = 0
        'GetPowerChargeMode' = 0
        'GetCPUTemp'         = 0
        'GetGPUTemp'         = 0
    }
    'LENOVO_OTHER_METHOD' = @{ 'GetFeatureValue' = 1 }
    'LENOVO_FAN_METHOD'   = @{ 'Fan_GetCurrentFanSpeed' = 1; 'Fan_GetCurrentSensorTemperature' = 1 }
}

# Tablas de datos que se leen (no son métodos: el firmware anuncia en ellas qué soporta).
$NOMBRES_TABLAS = @('LENOVO_CAPABILITY_DATA_00', 'LENOVO_CAPABILITY_DATA_01', 'LENOVO_CAPABILITY_DATA_02',
                    'LENOVO_FAN_TABLE_DATA', 'LENOVO_FAN_TEST_DATA')

$MODOS = @{ 1 = 'Silencioso'; 2 = 'Equilibrado'; 3 = 'Rendimiento'; 224 = 'Extremo'; 255 = 'Personalizado' }

# --- Utilidades --------------------------------------------------------------
function Get-Prop($obj, [string]$name) {
    if ($null -eq $obj) { return $null }
    $p = $obj.PSObject.Properties[$name]
    if ($p) { return $p.Value }
    return $null
}

# Quita de un mensaje de error lo que pueda identificar a alguien (los mensajes de Windows a veces llevan rutas).
function Hide-Personal([string]$text) {
    foreach ($s in @($env:USERPROFILE, $env:USERNAME, $env:COMPUTERNAME)) {
        if ($s -and $s.Length -ge 2) { $text = $text -replace [regex]::Escape($s), '***' }
    }
    return $text
}

$errores = New-Object System.Collections.ArrayList
function Add-Fallo([string]$donde, $err) {
    [void]$errores.Add("${donde}: $(Hide-Personal $err.Exception.Message)")
}

function Format-Hex($v) { if ($null -eq $v) { return '-' }; return '0x{0:X}' -f [uint64]$v }

$clases = @{}       # nombre de clase -> definición
$instancias = @{}   # nombre de clase -> instancia para llamar a sus métodos

# La única función del script que llama a un método del firmware.
function Invoke-Lectura([string]$clase, [string]$metodo, [object[]]$entradas = @()) {
    if (-not $Permitidos.ContainsKey($clase) -or -not $Permitidos[$clase].ContainsKey($metodo)) {
        throw "$clase.$metodo no está en la lista de lecturas permitidas."
    }
    if (-not $clases.ContainsKey($clase)) { return $null }
    $m = @($clases[$clase].CimClassMethods | Where-Object { $_.Name -ceq $metodo }) | Select-Object -First 1
    if (-not $m) { return $null }

    $in = @($m.Parameters | Where-Object { @($_.Qualifiers | ForEach-Object { $_.Name }) -contains 'In' })
    $esperadas = $Permitidos[$clase][$metodo]
    if ($in.Count -ne $esperadas -or $entradas.Count -ne $esperadas) {
        throw "$clase.$metodo tiene $($in.Count) entradas y se esperaban $esperadas; no se llama."
    }

    $argsWmi = @{}
    for ($i = 0; $i -lt $in.Count; $i++) {
        $argsWmi[$in[$i].Name] = switch ("$($in[$i].CimType)") {
            'UInt8'  { [byte]$entradas[$i] }
            'UInt16' { [uint16]$entradas[$i] }
            'UInt32' { [uint32]$entradas[$i] }
            default  { throw "$clase.$metodo espera una entrada $_; no se llama." }
        }
    }

    if (-not $instancias.ContainsKey($clase)) {
        $instancias[$clase] = Get-CimInstance -Namespace 'root/WMI' -ClassName $clase | Select-Object -First 1
    }
    if (-not $instancias[$clase]) { return $null }

    Start-Sleep -Milliseconds 100   # sin ráfagas: cada lectura la atiende el controlador del portátil
    $r = Invoke-CimMethod -InputObject $instancias[$clase] -MethodName $metodo -Arguments $argsWmi
    $out = @($m.Parameters | Where-Object { @($_.Qualifiers | ForEach-Object { $_.Name }) -contains 'Out' }) | Select-Object -First 1
    if (-not $out) { return $null }
    return Get-Prop $r $out.Name
}

function Read-Seguro([string]$clase, [string]$metodo, [object[]]$entradas = @()) {
    try { return Invoke-Lectura $clase $metodo $entradas }
    catch { Add-Fallo "$clase.$metodo($($entradas -join ','))" $_; return $null }
}

# --- 1. Equipo ----------------------------------------------------------------
# Del registro y con propiedades sueltas: así el número de serie ni siquiera se llega a leer.
Write-Host '1/5 Equipo...'
$equipo = [ordered]@{}
try {
    $b = Get-ItemProperty -Path 'HKLM:\HARDWARE\DESCRIPTION\System\BIOS'
    $equipo.fabricante = Get-Prop $b 'SystemManufacturer'
    $equipo.modelo     = Get-Prop $b 'SystemProductName'   # p. ej. 82WK
    $equipo.familia    = Get-Prop $b 'SystemFamily'        # p. ej. Legion Pro 5 16IRX8
    $equipo.version    = Get-Prop $b 'SystemVersion'
    $equipo.bios       = Get-Prop $b 'BIOSVersion'
    $equipo.biosFecha  = Get-Prop $b 'BIOSReleaseDate'
} catch { Add-Fallo 'modelo' $_ }
try { $equipo.cpu = @(Get-CimInstance Win32_Processor -Property Name | ForEach-Object { "$($_.Name)".Trim() }) } catch { Add-Fallo 'cpu' $_ }
try { $equipo.gpu = @(Get-CimInstance Win32_VideoController -Property Name | ForEach-Object { $_.Name }) } catch { Add-Fallo 'gpu' $_ }
try {
    $os = Get-CimInstance Win32_OperatingSystem -Property Caption, BuildNumber, TotalVisibleMemorySize
    $equipo.windows = "$($os.Caption) (build $($os.BuildNumber))"
    $equipo.ramGB   = [math]::Round($os.TotalVisibleMemorySize / 1MB, 1)
} catch { Add-Fallo 'windows' $_ }
$esLenovo = "$($equipo.fabricante)" -match 'LENOVO'

# --- 2. Clases WMI (solo definiciones) ------------------------------------------
Write-Host '2/5 Clases WMI de Lenovo...'
$listaClases = @()
try {
    foreach ($c in Get-CimClass -Namespace 'root/WMI') {
        $q = @($c.CimClassQualifiers | Where-Object { $_.Name -eq 'guid' }) | Select-Object -First 1
        $guid = if ($q) { ("$($q.Value)" -replace '[{}]', '').Trim().ToUpperInvariant() } else { $null }
        if (-not ($guid -and $GUIDS.ContainsKey($guid)) -and $c.CimClassName -notmatch '^LENOVO') { continue }
        $clases[$c.CimClassName] = $c
        $listaClases += [ordered]@{
            clase       = $c.CimClassName
            guid        = $guid
            que_es      = if ($guid -and $GUIDS.ContainsKey($guid)) { $GUIDS[$guid] } else { $null }
            propiedades = @($c.CimClassProperties | ForEach-Object { "$($_.Name):$($_.CimType)" })
            metodos     = @(foreach ($m in $c.CimClassMethods) {
                $id = @($m.Qualifiers | Where-Object { $_.Name -eq 'WmiMethodId' }) | Select-Object -First 1
                $ps = @(foreach ($p in $m.Parameters) {
                    $n = @($p.Qualifiers | ForEach-Object { $_.Name })
                    $dir = @(if ($n -contains 'In') { 'in' }; if ($n -contains 'Out') { 'out' }) -join '/'
                    "$dir $($p.CimType) $($p.Name)"
                })
                [ordered]@{ id = if ($id) { $id.Value } else { $null }; nombre = $m.Name; parametros = $ps }
            })
        }
    }
} catch { Add-Fallo 'clases WMI' $_ }
$listaClases = @($listaClases | Sort-Object { $_.clase })

# --- 3 y 4. Tablas y lecturas ---------------------------------------------------
$tablas = [ordered]@{}
$lecturas = [ordered]@{}
$muestras = @()
$leer = $esLenovo -and -not $SoloEnumerar
if ($leer) {
    Write-Host '3/5 Tablas de capacidades...'
    foreach ($t in $NOMBRES_TABLAS) {
        if (-not $clases.ContainsKey($t)) { continue }
        try {
            $tablas[$t] = @(foreach ($i in Get-CimInstance -Namespace 'root/WMI' -ClassName $t) {
                $fila = [ordered]@{}
                # Solo las propiedades que declara la clase (Get-CimInstance añade otras, como el nombre del equipo).
                foreach ($p in $clases[$t].CimClassProperties) {
                    if ($p.Name -in 'InstanceName', 'Active') { continue }
                    $v = Get-Prop $i $p.Name
                    $fila[$p.Name] = if ($v -is [array]) { @($v | ForEach-Object { [uint64]$_ }) } else { $v }
                }
                $fila
            })
        } catch { Add-Fallo $t $_ }
    }

    Write-Host '4/5 Modo, temperaturas y RPM...'
    foreach ($m in 'IsSupportSmartFan', 'GetSmartFanMode', 'GetSmartFanSetting', 'GetThermalMode', 'GetPowerChargeMode') {
        $lecturas[$m] = Read-Seguro 'LENOVO_GAMEZONE_DATA' $m
    }

    # A GetFeatureValue solo se le piden los identificadores que el firmware anuncia como legibles (bits 0 y 1).
    $legibles = @()
    if ($tablas.Contains('LENOVO_CAPABILITY_DATA_00')) {
        $legibles = @($tablas['LENOVO_CAPABILITY_DATA_00'] | Where-Object { ([uint32]$_['Capability'] -band 3) -eq 3 } | ForEach-Object { [uint32]$_['IDs'] })
    }
    $idsRpm = @(1..4 | ForEach-Object { [uint32](0x04030000 + $_) } | Where-Object { $legibles -contains $_ })
    $idCarga = [uint32]0x03010001
    if ($legibles -contains $idCarga) { $lecturas['TipoDeCarga'] = Read-Seguro 'LENOVO_OTHER_METHOD' 'GetFeatureValue' @($idCarga) }

    # Y a Fan Method, solo los ventiladores y sensores que salen en su propia tabla.
    $fanIds = @(); $sensorIds = @()
    if ($tablas.Contains('LENOVO_FAN_TABLE_DATA')) {
        $fanIds    = @($tablas['LENOVO_FAN_TABLE_DATA'] | ForEach-Object { $_['Fan_Id'] }    | Where-Object { $null -ne $_ } | Sort-Object -Unique)
        $sensorIds = @($tablas['LENOVO_FAN_TABLE_DATA'] | ForEach-Object { $_['Sensor_ID'] } | Where-Object { $null -ne $_ } | Sort-Object -Unique)
    }

    for ($n = 1; $n -le $Repetir; $n++) {
        $s = [ordered]@{ hora = Get-Date -Format 'HH:mm:ss' }
        $s['CPU_C'] = Read-Seguro 'LENOVO_GAMEZONE_DATA' 'GetCPUTemp'
        $s['GPU_C'] = Read-Seguro 'LENOVO_GAMEZONE_DATA' 'GetGPUTemp'
        foreach ($id in $idsRpm)    { $s["Other_RPM_$($id -band 0xFF)"] = Read-Seguro 'LENOVO_OTHER_METHOD' 'GetFeatureValue' @($id) }
        foreach ($id in $fanIds)    { $s["Fan_RPM_$id"]  = Read-Seguro 'LENOVO_FAN_METHOD' 'Fan_GetCurrentFanSpeed' @($id) }
        foreach ($id in $sensorIds) { $s["Sensor_${id}_C"] = Read-Seguro 'LENOVO_FAN_METHOD' 'Fan_GetCurrentSensorTemperature' @($id) }
        $muestras += $s
        if ($n -lt $Repetir) { Start-Sleep -Seconds 1 }
    }
}
elseif (-not $esLenovo) { Write-Warning 'Este equipo no es Lenovo: no se llama a ningún método.' }

# --- 5. Programas -----------------------------------------------------------------
# Solo Lenovo y una lista cerrada de programas de monitorización. Nombres y versiones, sin rutas.
Write-Host '5/5 Programas de Lenovo y de monitorización...'
$reApps = 'Lenovo|Legion|Vantage|Nerve ?Center|LOQ|Afterburner|HWiNFO|HWMonitor|Core Temp|FanControl|ThrottleStop|NZXT CAM|GeForce Experience|NVIDIA App'
$programas = @()
foreach ($k in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
               'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
               'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*') {
    try {
        foreach ($p in Get-ItemProperty -Path $k -ErrorAction SilentlyContinue) {
            $n = Get-Prop $p 'DisplayName'
            if ($n -and $n -match $reApps) { $programas += "$n $(Get-Prop $p 'DisplayVersion')".Trim() }
        }
    } catch { Add-Fallo 'programas' $_ }
}
try {
    foreach ($p in Get-AppxPackage) { if ($p.Name -match $reApps) { $programas += "$($p.Name) $($p.Version) (Store)" } }
} catch { Add-Fallo 'apps de la Store' $_ }
$programas = @($programas | Sort-Object -Unique)

$procesos = @()
try {
    $procesos = @(Get-Process | Where-Object { $_.ProcessName -match $reApps -or "$(Get-Prop $_ 'Company')" -match 'Lenovo' } |
        Group-Object ProcessName | ForEach-Object {
            [ordered]@{
                nombre    = $_.Name
                cuantos   = $_.Count
                privadaMB = [math]::Round(($_.Group | Measure-Object PrivateMemorySize64 -Sum).Sum / 1MB, 1)
            }
        })
} catch { Add-Fallo 'procesos' $_ }

$servicios = @()
try {
    $servicios = @(Get-CimInstance Win32_Service -Property Name, DisplayName, State, StartMode |
        Where-Object { "$($_.Name) $($_.DisplayName)" -match 'Lenovo|Legion|Vantage|LOQ' } |
        ForEach-Object { [ordered]@{ nombre = $_.Name; mostrado = $_.DisplayName; estado = $_.State; inicio = $_.StartMode } })
} catch { Add-Fallo 'servicios' $_ }

# Driver de energía de Lenovo (VPC2004): por ahí va el modo conservación de la batería en muchos modelos.
$vpc = $null
try { $vpc = @(Get-CimInstance Win32_PnPEntity -Property DeviceID, Name -Filter "DeviceID LIKE 'ACPI\\VPC2004%'").Count -gt 0 } catch { Add-Fallo 'VPC2004' $_ }

# --- Informe -------------------------------------------------------------------------
$informe = [ordered]@{
    sondeo = $VERSION_SONDEO; fecha = Get-Date -Format 'yyyy-MM-dd HH:mm'; admin = $isAdmin; soloEnumerar = [bool]$SoloEnumerar
    equipo = $equipo; vpc2004 = $vpc; clases = $listaClases; tablas = $tablas; lecturas = $lecturas; muestras = $muestras
    programas = $programas; procesos = $procesos; servicios = $servicios; errores = @($errores)
}

$L = New-Object System.Collections.ArrayList
function Add-Linea([string]$s = '') { [void]$L.Add($s) }
function Test-Metodo([string]$clase, [string]$metodo) {
    if (-not $clases.ContainsKey($clase)) { return 'no' }
    if (@($clases[$clase].CimClassMethods | Where-Object { $_.Name -ceq $metodo }).Count) { return 'sí' }
    return 'no'
}

Add-Linea "Coolant, sondeo Lenovo v$VERSION_SONDEO   $($informe.fecha)   administrador: $(if ($isAdmin) { 'sí' } else { 'no' })"
Add-Linea "Equipo:  $($equipo.fabricante) $($equipo.familia) ($($equipo.modelo))   BIOS $($equipo.bios) ($($equipo.biosFecha))"
Add-Linea "CPU:     $($equipo.cpu -join ', ')"
Add-Linea "GPU:     $($equipo.gpu -join ', ')"
Add-Linea "Windows: $($equipo.windows), $($equipo.ramGB) GB de RAM"
Add-Linea
Add-Linea 'RESUMEN'
Add-Linea "  Gamezone (modos y temperaturas): $(if ($clases.ContainsKey('LENOVO_GAMEZONE_DATA')) { 'sí' } else { 'no' })"
Add-Linea "  Cambiar de modo (SetSmartFanMode, no se llama): $(Test-Metodo 'LENOVO_GAMEZONE_DATA' 'SetSmartFanMode')"
Add-Linea "  Tabla de ventiladores (Fan_Set_Table, no se llama): $(Test-Metodo 'LENOVO_FAN_METHOD' 'Fan_Set_Table')"
Add-Linea "  Other Mode (GetFeatureValue): $(Test-Metodo 'LENOVO_OTHER_METHOD' 'GetFeatureValue')"
Add-Linea "  Driver de energía VPC2004: $(if ($null -eq $vpc) { '?' } elseif ($vpc) { 'sí' } else { 'no' })"
if ($leer) {
    $modo = $lecturas['GetSmartFanMode']
    $nombreModo = if ($null -ne $modo -and $MODOS.ContainsKey([int]$modo)) { $MODOS[[int]$modo] } else { 'desconocido' }
    Add-Linea "  Versión de SmartFan: $($lecturas['IsSupportSmartFan'])"
    Add-Linea "  Modo actual: $modo ($nombreModo)"
    Add-Linea
    Add-Linea 'LECTURAS'
    foreach ($k in $lecturas.Keys) { Add-Linea "  $k = $($lecturas[$k])" }
    foreach ($s in $muestras) { Add-Linea ('  ' + (@($s.Keys | ForEach-Object { "$_=$($s[$_])" }) -join '  ')) }
    Add-Linea
    Add-Linea 'TABLAS'
    foreach ($t in $tablas.Keys) {
        Add-Linea "  $t ($(@($tablas[$t]).Count) filas)"
        foreach ($f in $tablas[$t]) {
            Add-Linea ('    ' + (@($f.Keys | ForEach-Object {
                $v = $f[$_]
                "$_=" + $(if ($v -is [array]) { '[' + ($v -join ',') + ']' } elseif ($_ -eq 'IDs') { Format-Hex $v } else { "$v" })
            }) -join '  '))
        }
    }
}
Add-Linea
Add-Linea 'CLASES WMI'
foreach ($c in $listaClases) {
    Add-Linea "  $($c.clase)  {$($c.guid)}  $($c.que_es)"
    foreach ($m in $c.metodos) { Add-Linea "    [$($m.id)] $($m.nombre)($($m.parametros -join '; '))" }
}
if (-not $listaClases.Count) { Add-Linea '  Ninguna.' }
Add-Linea
Add-Linea 'PROGRAMAS'
foreach ($p in $programas) { Add-Linea "  $p" }
Add-Linea 'PROCESOS (RAM privada)'
foreach ($p in $procesos) { Add-Linea "  $($p.nombre) x$($p.cuantos): $($p.privadaMB) MB" }
Add-Linea 'SERVICIOS'
foreach ($p in $servicios) { Add-Linea "  $($p.nombre) [$($p.estado), $($p.inicio)] $($p.mostrado)" }
if ($errores.Count) {
    Add-Linea
    Add-Linea 'ERRORES (son información útil, no un problema)'
    foreach ($e in $errores) { Add-Linea "  $e" }
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$base = 'sondeo-lenovo-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
$txt  = Join-Path $OutDir "$base.txt"
$json = Join-Path $OutDir "$base.json"
$zip  = Join-Path $OutDir "$base.zip"
$L | Set-Content -LiteralPath $txt -Encoding UTF8
$informe | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $json -Encoding UTF8
Compress-Archive -LiteralPath $txt, $json -DestinationPath $zip -Force

Write-Host
$L | Select-Object -First 16 | ForEach-Object { Write-Host $_ }
Write-Host "`nListo. No se ha cambiado nada. Pasa este archivo:`n  $zip" -ForegroundColor Green
if ($Pausa) { [void](Read-Host "`nPulsa Intro para cerrar") }
