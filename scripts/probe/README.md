# Scripts de sondeo (solo lectura)

Ninguno de estos scripts cambia nada del hardware: no llaman a métodos `Set*`, no tocan el EC, la BIOS, el registro ni los servicios. Todos guardan su resultado en `Escritorio\coolant-probe`.

| Script | Qué hace | Admin |
|---|---|---|
| `01-sondeo-wmi.ps1` | Lista las clases WMI de Acer (por GUID), sus métodos y parámetros, y los servicios/procesos de Acer. No invoca métodos. | Sí, recomendado |
| `02-medir-nitrosense.ps1` | Abre NitroSense, mide cuánto tarda en salir la ventana y en estar usable, y la RAM de la app y de los servicios de Acer. Lo cierra con la X. | No |
| `03-leer-sensores.ps1` | Llama solo a métodos `Get*` de una lista blanca: sensores soportados, temperaturas, RPM, perfil actual y soportados, modo de ventiladores y estado del límite de batería. | Sí |
| `05-leer-ventiladores.ps1` | Modo y velocidad de los ventiladores y `GetGamingFanTable` en crudo. | Sí |
| `08-sondear-tabla-ventiladores.ps1` | Firma de `Get/SetGamingFanTable` (sin invocar el `Set`) y `GetGamingFanTable` con varias entradas. | Sí |
| `11-escuchar-tecla-nitro.ps1` | Escucha 25 s los eventos WMI de Acer y, del teclado, solo las teclas con código virtual 0xFF (la de NitroSense). No bloquea nada ni registra lo que escribes. | Sí |
| `12-registrar-curva-fabrica.ps1` | Registra cada 2 s temperaturas, RPM, perfil, modo de ventiladores, carga de CPU y enchufe en un CSV, y resume la curva de fábrica (RPM por tramo de 5 °C). Pasos en [docs/curvas.md](../../docs/curvas.md). | Sí |
| `14-vigilar-nitrosense.ps1` | Cada 2 s lee perfil, modo de ventiladores, límite de carga, enchufe y si NitroSense/Coolant están abiertos; apunta cada cambio y los huecos por suspensión. | Sí |

Estos son para Acer. Para un portátil Lenovo hay un sondeo aparte en [`lenovo/`](lenovo/README.md).

## Cómo correrlos

1. Descarga el repo (o solo la carpeta `scripts/probe`).
2. Abre **PowerShell como administrador** (Inicio → escribe "PowerShell" → clic derecho → Ejecutar como administrador).
3. Ve a la carpeta y permite scripts solo en esta ventana:
   ```powershell
   cd C:\ruta\a\coolant\scripts\probe
   Set-ExecutionPolicy -Scope Process Bypass
   ```
4. Para un informe de compatibilidad bastan estos tres:
   ```powershell
   .\01-sondeo-wmi.ps1
   .\03-leer-sensores.ps1 -Repetir 10
   .\05-leer-ventiladores.ps1
   ```
5. Opcional: corre `03` otra vez con un juego abierto o bajo carga, para ver que las lecturas se mueven.
6. Opcional, para comparar con NitroSense: `.\02-medir-nitrosense.ps1` con NitroSense cerrado (lo abre y lo cierra solo 3 veces). Para el arranque en frío, apaga y enciende, espera a que Windows termine de cargar y corre `.\02-medir-nitrosense.ps1 -Frio -Pasadas 1`.

## Qué devolver

Abre un [informe de compatibilidad](https://github.com/jpgarcia04/coolant/issues/new?template=compatibilidad.yml) y adjunta la carpeta `Escritorio\coolant-probe` comprimida en un .zip (los `.txt`, `.json` y `.csv`). Si algún script da error en rojo, pega también el error.

Los scripts quitan de sus `.txt` el encabezado que pone PowerShell, que lleva tu nombre de usuario y el del equipo. Aun así, échales un vistazo antes de adjuntarlos: el informe es público.

Nota: el script 03 imprime el estado del límite de batería tal cual, sin interpretar más de lo que se sabe. Si algún `Get*` da error, no pasa nada: es información útil.
