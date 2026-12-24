<#
  Pruebas del sondeo de Lenovo sin hardware: sustituye los cmdlets de WMI por un portátil simulado.
  Comprueba que solo se llama a lecturas permitidas y que el informe no lleva datos personales.
  Uso: powershell -ExecutionPolicy Bypass -File tests\SondeoLenovo.Tests\pruebas.ps1
#>
$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot '../../scripts/probe/lenovo/sondeo-lenovo.ps1'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('coolant-test-' + [guid]::NewGuid().ToString('N'))
$global:Llamadas = New-Object System.Collections.ArrayList
$global:Fabricante = 'LENOVO'
$global:FanSpeedConDosEntradas = $false
$fallos = 0

function Check([string]$que, [bool]$ok) {
    if ($ok) { Write-Host "  ok    $que" } else { Write-Host "  FALLO $que" -ForegroundColor Red; $script:fallos++ }
}
function global:New-Q($name, $value = $true) { [pscustomobject]@{ Name = $name; Value = $value } }
function global:New-P($name, $dir) { [pscustomobject]@{ Name = $name; CimType = 'UInt32'; Qualifiers = @(New-Q $dir) } }
function global:New-M($id, $name, $params) { [pscustomobject]@{ Name = $name; Qualifiers = @(New-Q 'WmiMethodId' $id); Parameters = @($params) } }
function global:New-C($name, $guid, $props, $methods) {
    [pscustomobject]@{
        CimClassName = $name; CimClassQualifiers = @(New-Q 'guid' "{$guid}")
        CimClassProperties = @($props | ForEach-Object { [pscustomobject]@{ Name = $_; CimType = 'UInt32' } })
        CimClassMethods = @($methods)
    }
}

function global:Get-CimClass {
    param($Namespace)
    $get = { param($id, $n) New-M $id $n @(New-P 'Data' 'Out') }
    New-C 'MSAcpi_ThermalZoneTemperature' '00000000-0000-0000-0000-000000000000' @('InstanceName') @()
    New-C 'LENOVO_GAMEZONE_DATA' '887b54e3-dddc-4b2c-8b88-68a26a8835d0' @('InstanceName', 'Active') @(
        (& $get 18 'GetCPUTemp'), (& $get 19 'GetGPUTemp'), (& $get 43 'IsSupportSmartFan'), (& $get 45 'GetSmartFanMode'),
        (& $get 46 'GetSmartFanSetting'), (& $get 47 'GetPowerChargeMode'), (& $get 55 'GetThermalMode'),
        (New-M 44 'SetSmartFanMode' @(New-P 'Data' 'In')),
        (New-M 54 'IsRestoreOCValue' @((New-P 'idx' 'In'), (New-P 'Data' 'Out'))),
        (New-M 66 'NotifyDGPUStatus' @((New-P 'status' 'In'), (New-P 'Data' 'Out'))))
    New-C 'LENOVO_OTHER_METHOD' 'dc2a8805-3a8c-41ba-a6f7-092e0089cd3b' @('InstanceName') @(
        (New-M 17 'GetFeatureValue' @((New-P 'IDs' 'In'), (New-P 'value' 'Out'))),
        (New-M 18 'SetFeatureValue' @((New-P 'IDs' 'In'), (New-P 'value' 'In'))))
    $fanIn = @(New-P 'FanID' 'In')
    if ($global:FanSpeedConDosEntradas) { $fanIn += New-P 'Otro' 'In' }
    New-C 'LENOVO_FAN_METHOD' '92549549-4bde-4f06-ac04-ce8bf898dbaa' @('InstanceName') @(
        (New-M 6 'Fan_Set_Table' @(New-P 'FanTable' 'In')),
        (New-M 1 'Fan_GetCurrentFanSpeed' ($fanIn + (New-P 'CurrentFanSpeed' 'Out'))),
        (New-M 2 'Fan_GetCurrentSensorTemperature' @((New-P 'SensorID' 'In'), (New-P 'CurrentSensorTemperature' 'Out'))))
    New-C 'LENOVO_CAPABILITY_DATA_00' '362a3afe-3d96-4665-8530-96dad5bb300e' @('InstanceName', 'IDs', 'Capability', 'DefaultValue') @()
    New-C 'LENOVO_FAN_TABLE_DATA' '11111111-1111-1111-1111-111111111111' @('InstanceName', 'Mode', 'Fan_Id', 'Sensor_ID', 'FanTable_Data') @()
}

function global:Get-CimInstance {
    param([Parameter(Position = 0)]$ClassName, $Namespace, $Property, $Filter)
    # PSComputerName y SerialNumber son trampas: no pueden salir en el informe.
    $extra = @{ PSComputerName = 'PC-DE-PEPE'; SerialNumber = 'PF3SERIE' }
    $rows = switch ($ClassName) {
        'Win32_Processor'       { @{ Name = 'Intel Core i7-13700HX' } }
        'Win32_VideoController' { @{ Name = 'NVIDIA GeForce RTX 4060' } }
        'Win32_OperatingSystem' { @{ Caption = 'Windows 11'; BuildNumber = '26200'; TotalVisibleMemorySize = 16777216; RegisteredUser = 'pepe' } }
        'Win32_Service'         { @{ Name = 'LenovoVantageService'; DisplayName = 'Lenovo Vantage'; State = 'Running'; StartMode = 'Auto'; PathName = 'C:\Users\pepe\v.exe' } }
        'Win32_PnPEntity'       { @{ DeviceID = 'ACPI\VPC2004\0'; Name = 'Lenovo ACPI-Compliant Virtual Power Controller' } }
        'LENOVO_CAPABILITY_DATA_00' {
            @{ IDs = [uint32]0x04030001; Capability = [uint32]7; DefaultValue = 0 }
            @{ IDs = [uint32]0x04030002; Capability = [uint32]1; DefaultValue = 0 }   # existe, pero no es legible
            @{ IDs = [uint32]0x03010001; Capability = [uint32]3; DefaultValue = 0 }
        }
        'LENOVO_FAN_TABLE_DATA' {
            @{ Mode = 255; Fan_Id = 1; Sensor_ID = 4; FanTable_Data = @(1600, 2000, 4400) }
            @{ Mode = 255; Fan_Id = 2; Sensor_ID = 5; FanTable_Data = @(1600, 2000, 4400) }
        }
        default { @{ InstanceName = 'ACPI\PNP0C14\GMZN_0'; Clase = $ClassName } }
    }
    foreach ($r in $rows) { [pscustomobject]($r + $extra) }
}

function global:Invoke-CimMethod {
    param($InputObject, $MethodName, $Arguments)
    [void]$global:Llamadas.Add("$MethodName($(@($Arguments.Values | ForEach-Object { '0x{0:X}' -f $_ }) -join ','))")
    switch ($MethodName) {
        'GetGPUTemp' { throw "Error generico en C:\Users\$($env:USERNAME)\algo" }
        'GetSmartFanMode' { [pscustomobject]@{ Data = 2 } }
        'GetFeatureValue' { [pscustomobject]@{ value = 2400 } }
        'Fan_GetCurrentFanSpeed' { [pscustomobject]@{ CurrentFanSpeed = 2300 } }
        'Fan_GetCurrentSensorTemperature' { [pscustomobject]@{ CurrentSensorTemperature = 51 } }
        default { [pscustomobject]@{ Data = 6 } }
    }
}
function global:Get-ItemProperty {
    param($Path)
    if ($Path -like '*DESCRIPTION*') {
        [pscustomobject]@{ SystemManufacturer = $global:Fabricante; SystemProductName = '82WK'; SystemFamily = 'Legion Pro 5 16IRX8'
                           SystemVersion = 'Legion Pro 5 16IRX8'; BIOSVersion = 'KWCN54WW'; BIOSReleaseDate = '01/01/2026'; SystemSerialNumber = 'PF3SERIE' }
    } elseif ($Path -like 'HKCU*') {
        [pscustomobject]@{ DisplayName = 'Lenovo Legion Space'; DisplayVersion = '2.1'; InstallLocation = 'C:\Users\pepe\ls' }
        [pscustomobject]@{ DisplayName = 'Programa privado'; DisplayVersion = '1' }
        [pscustomobject]@{ SinNombre = 1 }
    }
}
function global:Get-AppxPackage { [pscustomobject]@{ Name = 'E046963F.LenovoCompanion'; Version = '10.1' } }

function Invoke-Sondeo([hashtable]$opciones) {
    $global:Llamadas.Clear()
    $dir = Join-Path $tmp ([guid]::NewGuid().ToString('N'))
    & $script -NoElevar -Repetir 1 -OutDir $dir @opciones 3>$null 6>$null | Out-Null
    $txt = Get-Content -Raw -Encoding UTF8 (Get-ChildItem $dir -Filter *.txt).FullName
    $json = Get-Content -Raw -Encoding UTF8 (Get-ChildItem $dir -Filter *.json).FullName
    @{ txt = $txt; json = $json; datos = $json | ConvertFrom-Json; zip = @(Get-ChildItem $dir -Filter *.zip).Count; llamadas = @($global:Llamadas) }
}

$usuario = $env:USERNAME
$env:USERNAME = 'pepe'
try {
    Write-Host 'Legion simulado'
    $r = Invoke-Sondeo @{}
    $ok = '^(IsSupportSmartFan|GetSmartFanMode|GetSmartFanSetting|GetThermalMode|GetPowerChargeMode|GetCPUTemp|GetGPUTemp)\(\)$|^GetFeatureValue\(0x(4030001|3010001)\)$|^Fan_GetCurrentFanSpeed\(0x[12]\)$|^Fan_GetCurrentSensorTemperature\(0x[45]\)$'
    Check 'solo llama a lecturas permitidas, con identificadores que anuncia el firmware' (@($r.llamadas | Where-Object { $_ -notmatch $ok }).Count -eq 0)
    Check 'hace las 13 lecturas esperadas' ($r.llamadas.Count -eq 13)
    Check 'lee el modo' ($r.txt -match 'Modo actual: 2 \(Equilibrado\)')
    Check 'lee las RPM por las dos vías' ($r.datos.muestras[0].Other_RPM_1 -eq 2400 -and $r.datos.muestras[0].Fan_RPM_2 -eq 2300)
    Check 'guarda la tabla de ventiladores' (@($r.datos.tablas.LENOVO_FAN_TABLE_DATA[0].FanTable_Data).Count -eq 3)
    Check 'lista los métodos de escritura sin llamarlos' ($r.txt -match 'SetSmartFanMode\(in UInt32 Data\)')
    Check 'un error del firmware no corta el sondeo' ($r.txt -match 'GetGPUTemp\(\): Error' -and $r.txt -match 'PROGRAMAS')
    Check 'encuentra los programas de Lenovo' ($r.txt -match 'Legion Space 2.1' -and $r.txt -match 'LenovoCompanion')
    Check 'no apunta otros programas' ($r.txt -notmatch 'Programa privado')
    Check 'sin usuario, equipo ni número de serie' (($r.txt + $r.json) -notmatch 'pepe|PF3SERIE')
    Check 'deja un .zip' ($r.zip -eq 1)

    Write-Host 'Solo enumerar'
    $r = Invoke-Sondeo @{ SoloEnumerar = $true }
    Check 'no llama a ningún método' ($r.llamadas.Count -eq 0)
    Check 'lista las clases' (@($r.datos.clases).Count -eq 5)

    Write-Host 'Firma distinta de la esperada'
    $global:FanSpeedConDosEntradas = $true
    $r = Invoke-Sondeo @{}
    Check 'no llama a un método con otra firma' (@($r.llamadas -match 'Fan_GetCurrentFanSpeed').Count -eq 0 -and $r.txt -match 'se esperaban 1')
    $global:FanSpeedConDosEntradas = $false

    Write-Host 'Otra marca'
    $global:Fabricante = 'Acer'
    $r = Invoke-Sondeo @{}
    Check 'no llama a ningún método' ($r.llamadas.Count -eq 0)
}
finally {
    $env:USERNAME = $usuario
    if (Test-Path $tmp) { Remove-Item -Recurse -Force $tmp }
}
if ($fallos) { Write-Host "$fallos pruebas fallan" -ForegroundColor Red; exit 1 }
Write-Host 'Todo bien'
exit 0
