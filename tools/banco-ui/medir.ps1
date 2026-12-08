# Banco de pruebas de la interfaz: WPF frente a WinForms.
# NO toca el hardware: no usa WMI ni nada de Acer, y no necesita administrador.
# Uso, desde la raíz del repo:   .\tools\banco-ui\medir.ps1
# Tarda unos 4 minutos. Mientras corre, no uses el portátil (se abren y cierran ventanas solas).
param([int]$Veces = 3, [string[]]$Modos = @('winforms', 'winforms-dibujo', 'wpf'))
$ErrorActionPreference = 'Stop'
$inv = [Globalization.CultureInfo]::InvariantCulture

$salida = Join-Path $env:TEMP 'coolant-banco-ui'
Write-Host 'Compilando en Release con ReadyToRun, igual que Coolant...'
dotnet publish "$PSScriptRoot\BancoUi.csproj" -c Release -o $salida | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Falló la compilación (prueba a correr el dotnet publish a mano para ver el error).' }
$exe = Join-Path $salida 'BancoUi.exe'

$log = Join-Path $env:LOCALAPPDATA 'Coolant\banco-ui.txt'
if (Test-Path $log) { Move-Item $log "$log.old" -Force }
$errores = Join-Path $env:LOCALAPPDATA 'Coolant\banco-ui-error.txt'
if (Test-Path $errores) { Remove-Item $errores }

# Alterna los modos para que ninguno salga favorecido por la caché del disco.
for ($i = 1; $i -le $Veces; $i++) {
    foreach ($modo in ($Modos | ForEach-Object { '--' + $_ })) {
        Write-Host ("Vuelta {0} de {1}: {2} (unos 22 s)..." -f $i, $Veces, $modo.TrimStart('-'))
        Start-Process -FilePath $exe -ArgumentList $modo, '--auto' -Wait
        Start-Sleep -Seconds 2
    }
}

if (Test-Path $errores) { Write-Host 'Alguna vuelta falló. Pégale esto a Claude:' -ForegroundColor Red; Get-Content $errores }
if (-not (Test-Path $log)) { throw 'No se guardó ninguna medida.' }
$filas = Import-Csv $log -Delimiter ';'
Write-Host ''
Write-Host 'Todas las vueltas:'
$filas | Format-Table modo, ventana_creada_ms, maquetada_ms, arranque_proceso_ms, arranque_main_ms, privada_15s_mb, ws_15s_mb, cpu_abierta_pct, privada_cerrada_mb, ws_cerrada_mb -AutoSize

function Media($modo, $campo) {
    # Sin la primera vuelta de cada modo (arranque en frío).
    $v = @($filas | Where-Object modo -eq $modo | Select-Object -Skip 1 | ForEach-Object { [double]::Parse($_.$campo, $inv) })
    if ($v.Count -eq 0) { $v = @($filas | Where-Object modo -eq $modo | ForEach-Object { [double]::Parse($_.$campo, $inv) }) }
    ($v | Measure-Object -Average).Average
}
$res = foreach ($m in $Modos) {
    if (-not ($filas | Where-Object modo -eq $m)) { continue }
    [pscustomobject]@{
        Modo                   = $m
        'Ventana creada (ms)'  = [math]::Round((Media $m 'ventana_creada_ms'))
        'Maquetada (ms)'       = [math]::Round((Media $m 'maquetada_ms'))
        'Arranque (ms)'        = [math]::Round((Media $m 'arranque_proceso_ms'))
        'RAM abierta (MB)'     = [math]::Round((Media $m 'privada_15s_mb'), 1)
        'Working set (MB)'     = [math]::Round((Media $m 'ws_15s_mb'), 1)
        'CPU abierta (%)'      = [math]::Round((Media $m 'cpu_abierta_pct'), 1)
        'RAM cerrada (MB)'     = [math]::Round((Media $m 'privada_cerrada_mb'), 1)
    }
}
Write-Host 'Media sin la primera vuelta:'
$res | Format-Table -AutoSize
Write-Host "Copia todo esto y pégaselo a Claude. El detalle está en $log"
