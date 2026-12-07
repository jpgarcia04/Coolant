<#
  Coolant - 09 Registrar la curva de fábrica
  SOLO LECTURA: GetGamingSysInfo (temperaturas y RPM), GetGamingMiscSetting(0x0B) (perfil),
  GetGamingFanBehavior (modo de ventiladores), y de Windows: carga de CPU y si está enchufado.
  No escribe nada: no llama a ningún Set*, no toca el EC, la BIOS ni el registro.

  Para qué: ver qué RPM pone el firmware de Acer, en automático, a cada temperatura y con cada
  perfil. Con eso se calibran las curvas de Coolant (docs/curvas.md).

  Requisitos:
    - Ventiladores en AUTOMÁTICO. Si Coolant está abierto, déjalo en "Automático" (o ciérralo).
      Si el script ve modo manual, lo apunta en el CSV y avisa, pero sigue leyendo.
    - La ventana de NitroSense cerrada (sus servicios pueden seguir activos).
    - PowerShell como administrador.

  Uso:
    # Una sesión por fase. -Fase es una etiqueta libre que va a cada fila del CSV.
    .\09-registrar-curva-fabrica.ps1 -Fase reposo   -Minutos 10
    .\09-registrar-curva-fabrica.ps1 -Fase navegar  -Minutos 15
    .\09-registrar-curva-fabrica.ps1 -Fase compilar -Minutos 15
    .\09-registrar-curva-fabrica.ps1 -Fase jugar    -Minutos 30
    # Ctrl+C para parar antes: el CSV ya está guardado fila a fila y el resumen se imprime igual.

    # Resumen de uno o varios CSV ya grabados (no lee el hardware):
    .\09-registrar-curva-fabrica.ps1 -Analizar (Get-ChildItem "$env:USERPROFILE\Desktop\coolant-probe\09-*.csv")

  Salida: Escritorio\coolant-probe\09-curva-<fase>-<fecha>.csv y un resumen en pantalla
  (RPM mediana de cada ventilador por tramo de 5 °C, por perfil).
#>
[CmdletBinding()]
param(
    [string]$Fase = 'sin-etiqueta',
    [ValidateRange(1, 240)][int]$Minutos = 10,
    [ValidateRange(1, 30)][int]$Intervalo = 2,
    [string[]]$Analizar,
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'coolant-probe')
)

$ErrorActionPreference = 'Stop'
$PROFILES = @{ 0 = 'Silencioso'; 1 = 'Equilibrado'; 4 = 'Rendimiento'; 5 = 'Turbo'; 6 = 'Eco' }
$FANMODE = @{ 0 = '?'; 1 = 'auto'; 2 = 'maximo'; 3 = 'manual' }

function Median([double[]]$v) {
    if (-not $v -or $v.Count -eq 0) { return $null }
    $s = $v | Sort-Object
    $n = $s.Count
    if ($n % 2) { return [int]$s[($n - 1) / 2] }
    return [int](($s[$n / 2 - 1] + $s[$n / 2]) / 2)
}

function Show-Summary($rows) {
    $rows = @($rows | Where-Object { $_.modoCpu -eq 'auto' -and $_.modoGpu -eq 'auto' })
    if ($rows.Count -eq 0) { Write-Warning 'No hay filas en automático que resumir.'; return }
    foreach ($perfil in ($rows | Group-Object perfil)) {
        Write-Host ("`n=== Perfil {0} ({1} lecturas en auto) ===" -f $perfil.Name, $perfil.Count) -ForegroundColor Cyan
        foreach ($fan in @(@('CPU', 'tCpu', 'rpmCpu'), @('GPU', 'tGpu', 'rpmGpu'))) {
            Write-Host ("Ventilador {0} según temperatura de la {0}:" -f $fan[0])
            Write-Host '  tramo °C   lecturas   RPM mín   RPM mediana   RPM máx'
            $perfil.Group | Where-Object { [int]$_.($fan[1]) -gt 0 } |
                Group-Object { [math]::Floor([int]$_.($fan[1]) / 5) * 5 } |
                Sort-Object { [int]$_.Name } | ForEach-Object {
                    $rpm = @($_.Group | ForEach-Object { [double]$_.($fan[2]) })
                    Write-Host ('  {0,3}-{1,-3}   {2,8}   {3,7}   {4,11}   {5,7}' -f $_.Name, ([int]$_.Name + 4), $rpm.Count,
                        [int]($rpm | Measure-Object -Minimum).Minimum, (Median $rpm), [int]($rpm | Measure-Object -Maximum).Maximum)
                }
        }
        $t = $perfil.Group
        Write-Host ('Temperatura máxima: CPU {0} °C, GPU {1} °C.  Lecturas con CPU >= 90 °C: {2}; con GPU >= 85 °C: {3}.' -f `
            ($t | Measure-Object -Property tCpu -Maximum).Maximum, ($t | Measure-Object -Property tGpu -Maximum).Maximum,
            @($t | Where-Object { [int]$_.tCpu -ge 90 }).Count, @($t | Where-Object { [int]$_.tGpu -ge 85 }).Count)
    }
    $manual = @($rows | Where-Object { $_.modoCpu -ne 'auto' }).Count
    if ($manual) { Write-Host "(Se ignoraron $manual lecturas en modo manual.)" }
}

# ---------------------------------------------------------------- solo resumen
if ($Analizar) {
    $all = foreach ($f in $Analizar) { Import-Csv -Path $f }
    Show-Summary $all
    return
}

# ---------------------------------------------------------------- registro
$GUID_GAMING = '7A4DDFE7-5B5D-40B4-8595-4408E0CC7F56'
$cls = Get-CimClass -Namespace 'root/WMI' | Where-Object {
    $q = $_.CimClassQualifiers | Where-Object Name -eq 'guid'
    $q -and (($q.Value -replace '[{}]', '').ToUpperInvariant() -eq $GUID_GAMING)
} | Select-Object -First 1
if (-not $cls) { throw 'No encuentro AcerGamingFunction. ¿PowerShell como administrador?' }
$inst = Get-CimInstance -Namespace 'root/WMI' -ClassName $cls.CimClassName | Select-Object -First 1

function Call-Get([string]$method, [uint32]$arg) {
    if ($method -notlike 'Get*') { throw "Me niego: $method no es Get*." }
    $r = Invoke-CimMethod -InputObject $inst -MethodName $method -Arguments @{ gmInput = $arg }
    return [uint64]$r.gmOutput
}
function Sensor([int]$id) {
    $o = Call-Get 'GetGamingSysInfo' (0x0001 -bor ($id -shl 8))
    if (($o -band 0xFF) -ne 0) { return '' }
    return [int](($o -shr 8) -band 0xFFFF)
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$safeFase = ($Fase -replace '[^\w-]', '_')
$csv = Join-Path $OutDir ("09-curva-{0}-{1}.csv" -f $safeFase, (Get-Date -Format 'yyyyMMdd-HHmmss'))
$hasBattery = [bool](Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue)

Write-Host "Registrando cada $Intervalo s durante $Minutos min (fase '$Fase'). Ctrl+C para parar."
Write-Host "CSV: $csv`n"
$rows = New-Object System.Collections.Generic.List[object]
$end = (Get-Date).AddMinutes($Minutos)
$warned = $false
try {
    while ((Get-Date) -lt $end) {
        $tick = Get-Date
        $p = Call-Get 'GetGamingMiscSetting' 0x0B
        $fb = Call-Get 'GetGamingFanBehavior' 0x9
        $load = (Get-CimInstance Win32_PerfFormattedData_Counters_ProcessorInformation -Filter "Name='_Total'" -ErrorAction SilentlyContinue).PercentProcessorUtility
        $ac = if ($hasBattery) { (Get-CimInstance Win32_Battery).BatteryStatus -ne 1 } else { $true }
        $row = [pscustomobject]@{
            hora    = $tick.ToString('HH:mm:ss')
            fase    = $Fase
            perfil  = $PROFILES[[int](($p -shr 8) -band 0xFF)]
            modoCpu = $FANMODE[[int](($fb -shr 8) -band 3)]
            modoGpu = $FANMODE[[int](($fb -shr 14) -band 3)]
            tCpu    = Sensor 0x01
            tGpu    = Sensor 0x0A
            tExt    = Sensor 0x03
            rpmCpu  = Sensor 0x02
            rpmGpu  = Sensor 0x06
            cargaCpu = if ($null -ne $load) { [math]::Min([int]$load, 100) } else { '' }
            enchufado = $ac
        }
        $rows.Add($row)
        $row | Export-Csv -Path $csv -Append -NoTypeInformation -Encoding UTF8
        if (-not $warned -and ($row.modoCpu -ne 'auto' -or $row.modoGpu -ne 'auto')) {
            Write-Warning 'Los ventiladores no están en automático: estas filas no sirven para la curva de fábrica. Pon Coolant en Automático.'
            $warned = $true
        }
        Write-Host ('{0}  {1,-11} {2}/{3}  CPU {4,3} °C  GPU {5,3} °C  ext {6,3} °C  ventCPU {7,5}  ventGPU {8,5}  carga {9,3} %' -f `
            $row.hora, $row.perfil, $row.modoCpu, $row.modoGpu, $row.tCpu, $row.tGpu, $row.tExt, $row.rpmCpu, $row.rpmGpu, $row.cargaCpu)
        $wait = $Intervalo - ((Get-Date) - $tick).TotalSeconds
        if ($wait -gt 0) { Start-Sleep -Milliseconds ([int]($wait * 1000)) }
    }
}
finally {
    Show-Summary $rows
    Write-Host "`nCSV guardado en $csv"
}
