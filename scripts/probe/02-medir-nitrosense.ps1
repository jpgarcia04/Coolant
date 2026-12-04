<#
  Coolant - 02 Medir NitroSense (el listón)
  SOLO LECTURA respecto al hardware: abre NitroSense como lo harías tú desde el
  menú Inicio, mide, y lo cierra con el botón de cerrar normal (CloseMainWindow).
  No toca servicios, registro ni WMI.

  Mide en cada pasada:
    - ventana: segundos hasta que aparece la ventana principal
    - usable:  segundos hasta que además responde y su CPU baja (deja de "estar colgado")
    - RAM de NitroSense y de los servicios/procesos de Acer (privada y working set),
      a los -EsperaRam segundos de abrir.

  Uso (no hace falta administrador, pero con admin se ven las rutas de los servicios):
    Set-ExecutionPolicy -Scope Process Bypass
    .\02-medir-nitrosense.ps1              # 3 pasadas en caliente
    .\02-medir-nitrosense.ps1 -Frio -Pasadas 1   # justo después de reiniciar
#>
[CmdletBinding()]
param(
    [int]$Pasadas = 3,
    [int]$EsperaRam = 15,
    [int]$TimeoutS = 60,
    [switch]$Frio,
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'coolant-probe')
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$csv = Join-Path $OutDir "02-nitrosense-$stamp.csv"
$ram = Join-Path $OutDir "02-nitrosense-ram-$stamp.csv"

# --- Localizar NitroSense --------------------------------------------------
$app = Get-StartApps | Where-Object Name -match 'NitroSense' | Select-Object -First 1
if (-not $app) { throw 'No encuentro NitroSense en el menú Inicio (Get-StartApps).' }
$pkg = Get-AppxPackage -Name '*NitroSense*' | Select-Object -First 1
$root = if ($pkg) { $pkg.InstallLocation } else { $null }
Write-Host "NitroSense: $($app.Name)  AppID=$($app.AppID)"
if ($root) { Write-Host "Instalado en: $root" }

function Get-NsProcs {
    Get-Process | Where-Object {
        ($root -and $_.Path -and $_.Path.StartsWith($root, 'OrdinalIgnoreCase')) -or
        $_.ProcessName -match '^NitroSense'
    }
}
function Get-AcerProcs {
    Get-Process | Where-Object {
        $_.Company -match 'Acer' -or $_.ProcessName -match 'Acer|Nitro|Predator|PSSvc|QuickAccess' -or
        ($root -and $_.Path -and $_.Path.StartsWith($root, 'OrdinalIgnoreCase'))
    }
}
function Snapshot-Ram($etiqueta) {
    Get-AcerProcs | ForEach-Object {
        [pscustomobject]@{
            momento      = $etiqueta
            proceso      = $_.ProcessName
            pid          = $_.Id
            privadaMB    = [math]::Round($_.PrivateMemorySize64 / 1MB, 1)
            workingSetMB = [math]::Round($_.WorkingSet64 / 1MB, 1)
            esNitroSense = [bool]((Get-NsProcs).Id -contains $_.Id)
        }
    }
}

# NitroSense deja procesos en segundo plano aunque cierres la ventana: esos cuentan como
# coste fijo. Solo pedimos que no haya una ventana abierta.
if (Get-NsProcs | Where-Object { $_.MainWindowHandle -ne 0 }) {
    Write-Warning 'La ventana de NitroSense está abierta. Ciérrala (botón X) y vuelve a lanzar el script.'
    return
}

$ramRows = @()
$ramRows += Snapshot-Ram 'cerrado (solo servicios)'

$results = @()
for ($i = 1; $i -le $Pasadas; $i++) {
    Write-Host "`nPasada $i de $Pasadas..."
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Start-Process "shell:AppsFolder\$($app.AppID)"

    $tVentana = $null; $tUsable = $null; $lastCpu = $null; $calmas = 0
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutS) {
        Start-Sleep -Milliseconds 100
        $p = Get-NsProcs | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
        if (-not $p) { continue }
        if (-not $tVentana) { $tVentana = $sw.Elapsed.TotalSeconds }
        $p.Refresh()
        $cpu = $p.TotalProcessorTime.TotalMilliseconds
        if ($p.Responding -and $null -ne $lastCpu) {
            # "calmada" = menos de 10 ms de CPU por cada 100 ms, cinco veces seguidas
            if (($cpu - $lastCpu) -lt 10) { $calmas++ } else { $calmas = 0 }
            if ($calmas -ge 5) { $tUsable = $sw.Elapsed.TotalSeconds - 0.5; break }
        }
        $lastCpu = $cpu
    }
    $sw.Stop()

    if ($tVentana) {
        $restante = $EsperaRam - $sw.Elapsed.TotalSeconds
        if ($restante -gt 0) { Start-Sleep -Seconds ([math]::Ceiling($restante)) }
        $ramRows += Snapshot-Ram "abierto pasada $i"
    }

    $results += [pscustomobject]@{
        pasada     = $i
        tipo       = if ($Frio -and $i -eq 1) { 'frio' } else { 'caliente' }
        ventana_s  = if ($tVentana) { [math]::Round($tVentana, 2) } else { 'timeout' }
        usable_s   = if ($tUsable)  { [math]::Round($tUsable, 2) }  else { 'timeout' }
    }
    $results[-1] | Format-Table -AutoSize | Out-String | Write-Host

    # Cerrar como con la X, sin matar procesos
    Get-NsProcs | ForEach-Object { [void]$_.CloseMainWindow() }
    $t = 0; while ((Get-NsProcs | Where-Object MainWindowHandle -ne 0) -and $t -lt 20) { Start-Sleep 1; $t++ }
    Start-Sleep -Seconds 5
}

$results | Export-Csv -Path $csv -NoTypeInformation -Encoding UTF8
$ramRows | Export-Csv -Path $ram -NoTypeInformation -Encoding UTF8

Write-Host "`n== Tiempos =="; $results | Format-Table -AutoSize
Write-Host "== RAM total por momento (MB) =="
$ramRows | Group-Object momento | ForEach-Object {
    [pscustomobject]@{
        momento   = $_.Name
        privadaMB = [math]::Round(($_.Group | Measure-Object privadaMB -Sum).Sum, 1)
        wsMB      = [math]::Round(($_.Group | Measure-Object workingSetMB -Sum).Sum, 1)
        procesos  = ($_.Group.proceso | Sort-Object -Unique) -join ', '
    }
} | Format-Table -AutoSize -Wrap

Write-Host "Guardado en:`n  $csv`n  $ram" -ForegroundColor Green
