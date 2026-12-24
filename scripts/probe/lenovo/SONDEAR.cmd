@echo off
rem Coolant: sondeo de solo lectura para portatiles Lenovo. Abre sondeo-lenovo.ps1, que pide permiso de administrador.
if not exist "%~dp0sondeo-lenovo.ps1" (
  echo Extrae primero todo el .zip en una carpeta y vuelve a abrir SONDEAR.cmd.
  pause
  exit /b 1
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0sondeo-lenovo.ps1" -Pausa
