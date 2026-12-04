<#
  Coolant - 01 Sondeo WMI de Acer
  SOLO LECTURA: enumera clases, métodos y servicios. No invoca ningún método WMI
  y no cambia nada del sistema. Solo escribe el informe en la carpeta de salida.

  Uso (PowerShell como administrador, para ver todas las clases):
    Set-ExecutionPolicy -Scope Process Bypass
    .\01-sondeo-wmi.ps1
#>
[CmdletBinding()]
param(
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'coolant-probe')
)

$ErrorActionPreference = 'Continue'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$txt = Join-Path $OutDir "01-sondeo-$stamp.txt"
$json = Join-Path $OutDir "01-sondeo-$stamp.json"

# GUIDs conocidos (ver docs/viabilidad.md)
$known = @{
    '7A4DDFE7-5B5D-40B4-8595-4408E0CC7F56' = 'WMID_GUID4 gaming (sensores, perfiles, ventiladores)'
    '676AA15E-6A47-4D9F-A2CC-1E6D18D14026' = 'Eventos Acer (teclas, tecla Nitro)'
    '79772EC5-04B1-4BFD-843C-61E7F77B6CC9' = 'BatteryControl (modo salud 80 %)'
    '61EF69EA-865C-4BC3-A502-A0DEBA0CB531' = 'WMID_GUID3 estado de dispositivos'
    '6AF4F258-B401-42FD-BE91-3D4AC2D7C0D3' = 'WMID_GUID1'
    '95764E09-FB56-4E83-B31A-37761F60994A' = 'WMID_GUID2'
    '67C3371D-95A3-4C37-BB61-DD47B491DAAB' = 'AMW0_GUID1 (antiguo)'
}
$nameHint = 'Acer|Gaming|Battery|Predator|Nitro|WMID|AMW0'

function Norm-Guid($g) { if ($g) { ($g -replace '[{}]', '').Trim().ToUpperInvariant() } }

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
           ).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

$report = [ordered]@{
    fecha   = (Get-Date).ToString('s')
    admin   = $isAdmin
    equipo  = $null
    clases  = @()
    servicios = @()
    procesos  = @()
    nitrosense = $null
}

# --- Equipo ---------------------------------------------------------------
$cs   = Get-CimInstance Win32_ComputerSystem
$bios = Get-CimInstance Win32_BIOS
$os   = Get-CimInstance Win32_OperatingSystem
$report.equipo = [ordered]@{
    fabricante = $cs.Manufacturer
    modelo     = $cs.Model
    sku        = $cs.SystemSKUNumber
    bios       = $bios.SMBIOSBIOSVersion
    biosFecha  = $bios.ReleaseDate
    windows    = "$($os.Caption) $($os.Version) build $($os.BuildNumber)"
    ramGB      = [math]::Round($cs.TotalPhysicalMemory / 1GB, 1)
}

# --- Clases WMI en root\WMI ----------------------------------------------
$classes = Get-CimClass -Namespace 'root/WMI' -ErrorAction SilentlyContinue
foreach ($c in $classes) {
    $guidQ = $c.CimClassQualifiers | Where-Object Name -eq 'guid'
    $guid  = Norm-Guid $guidQ.Value
    $match = ($guid -and $known.ContainsKey($guid)) -or ($c.CimClassName -match $nameHint)
    if (-not $match) { continue }

    $methods = foreach ($m in $c.CimClassMethods) {
        $idQ = $m.Qualifiers | Where-Object Name -eq 'WmiMethodId'
        [ordered]@{
            nombre = $m.Name
            id     = $idQ.Value
            params = @(foreach ($p in $m.Parameters) {
                $dir = @()
                if ($p.Qualifiers.Name -contains 'In')  { $dir += 'in' }
                if ($p.Qualifiers.Name -contains 'Out') { $dir += 'out' }
                $pid_ = ($p.Qualifiers | Where-Object Name -eq 'ID').Value
                [ordered]@{ nombre = $p.Name; tipo = "$($p.CimType)"; dir = ($dir -join '/'); orden = $pid_ }
            })
        }
    }

    # Leer instancias es solo lectura (InstanceName / Active)
    $inst = @(Get-CimInstance -Namespace 'root/WMI' -ClassName $c.CimClassName -ErrorAction SilentlyContinue |
              ForEach-Object { $_.InstanceName })

    $report.clases += [ordered]@{
        clase       = $c.CimClassName
        superclase  = $c.CimSuperClassName
        guid        = $guid
        conocido    = if ($guid) { $known[$guid] } else { $null }
        propiedades = @($c.CimClassProperties | ForEach-Object { "$($_.Name):$($_.CimType)" })
        metodos     = @($methods)
        instancias  = $inst
    }
}

# --- Servicios y procesos de Acer -----------------------------------------
$svc = Get-CimInstance Win32_Service | Where-Object {
    $_.Name -match 'Acer|Nitro|Predator|PSSvc|Quick ?Access|^ACCSvc$|^AASSvc$|^ASMSvc$' -or
    $_.DisplayName -match 'Acer|Nitro|Predator' -or $_.PathName -match '\\Acer'
}
$report.servicios = @($svc | ForEach-Object {
    [ordered]@{ nombre = $_.Name; mostrado = $_.DisplayName; estado = $_.State
                inicio = $_.StartMode; pid = $_.ProcessId; ruta = $_.PathName }
})

$report.procesos = @(Get-Process | Where-Object {
    $_.Company -match 'Acer' -or $_.ProcessName -match 'Acer|Nitro|Predator|PSSvc|QuickAccess'
} | ForEach-Object {
    [ordered]@{ nombre = $_.ProcessName; pid = $_.Id; privadaMB = [math]::Round($_.PrivateMemorySize64 / 1MB, 1)
                workingSetMB = [math]::Round($_.WorkingSet64 / 1MB, 1); ruta = $_.Path }
})

$pkg = Get-AppxPackage -Name '*NitroSense*' -ErrorAction SilentlyContinue | Select-Object -First 1
if ($pkg) {
    $report.nitrosense = [ordered]@{ paquete = $pkg.PackageFullName; version = "$($pkg.Version)"; ruta = $pkg.InstallLocation }
}

# --- Salida -----------------------------------------------------------------
$report | ConvertTo-Json -Depth 8 | Set-Content -Path $json -Encoding UTF8

$lines = @()
$lines += "Coolant sondeo WMI  $($report.fecha)   admin=$isAdmin"
$lines += "Equipo: $($report.equipo.fabricante) $($report.equipo.modelo)  BIOS $($report.equipo.bios)  $($report.equipo.windows)"
$lines += ''
foreach ($k in $report.clases) {
    $lines += "== $($k.clase)   guid=$($k.guid)   $($k.conocido)"
    $lines += "   instancias: $($k.instancias -join ', ')"
    foreach ($m in $k.metodos) {
        $ps = ($m.params | ForEach-Object { "$($_.dir) $($_.tipo) $($_.nombre)" }) -join '; '
        $lines += "   [$($m.id)] $($m.nombre)($ps)"
    }
}
$lines += ''
$lines += 'Servicios de Acer:'
$report.servicios | ForEach-Object { $lines += "   $($_.nombre) [$($_.estado), $($_.inicio)] $($_.mostrado)" }
$lines += 'Procesos de Acer:'
$report.procesos | ForEach-Object { $lines += "   $($_.nombre) pid=$($_.pid) privada=$($_.privadaMB) MB ws=$($_.workingSetMB) MB" }
$lines | Set-Content -Path $txt -Encoding UTF8

$lines | Write-Host
Write-Host "`nInforme guardado en:`n  $txt`n  $json" -ForegroundColor Green
if (-not $isAdmin) { Write-Warning 'No eres administrador: puede que falten clases. Repite en una consola como administrador.' }
