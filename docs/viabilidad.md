# Viabilidad de Coolant en el Acer Nitro V15 ANV15-51

Fecha: 2026-12-03. Estado: investigación de escritorio terminada; falta confirmarlo en el portátil con los scripts de `scripts/probe/`.

## Resumen

| Función | Veredicto | Interfaz |
|---|---|---|
| Temperatura CPU y RPM de los dos ventiladores | **Viable** (alta confianza) | WMI gaming, `GetGamingSysInfo` |
| Temperatura GPU | **Probable, con plan B** | WMI gaming (si el bitmap la anuncia) o NVML de NVIDIA |
| Perfiles de rendimiento | **Viable**: Eco, Silencioso, Equilibrado, Rendimiento. **Sin Turbo** | WMI gaming, `SetGamingMiscSetting` índice `0x0B` |
| Límite de carga 80 % / 100 % | **Muy probable** | WMI de batería (`BatteryControl`), otro GUID |
| Control manual de ventiladores | **Plausible** (mejor de lo que se pensaba) | WMI gaming, `SetGamingFanBehavior` + `SetGamingFanSpeed` |
| Tecla Nitro | **Incierto**, para el final | Evento WMI de Acer; probablemente lo captura un servicio de Acer |
| Bandeja, atajos, modos | **Viable**, no depende de Acer | Win32 / .NET |

Conclusión: el proyecto **es viable**. Lo imprescindible (sensores, perfiles y batería) tiene interfaz conocida y documentada por terceros en este mismo modelo. El riesgo real ya no es "Acer no lo expone", sino tres cosas prácticas: que Windows pida **permisos de administrador** para llamar a esos métodos, **convivir con los servicios de NitroSense** y la temperatura de la GPU.

## 1. La interfaz: qué hay debajo de NitroSense

Acer expone su firmware de gaming a través de ACPI-WMI. En Windows aparecen como clases dentro del namespace `root\WMI`, identificadas por GUID. Las que nos importan:

| GUID | Nombre en Linux | Para qué |
|---|---|---|
| `7A4DDFE7-5B5D-40B4-8595-4408E0CC7F56` | `WMID_GUID4` (gaming) | Sensores, perfiles, ventiladores, LEDs |
| `676AA15E-6A47-4D9F-A2CC-1E6D18D14026` | `ACERWMID_EVENT_GUID` | Eventos (teclas de función, tecla de modo/Nitro) |
| `79772EC5-04B1-4BFD-843C-61E7F77B6CC9` | `BatteryControl` | Modo salud de batería (80 %) y calibración |
| `61EF69EA-865C-4BC3-A502-A0DEBA0CB531` | `WMID_GUID3` | Estado de dispositivos (wifi, bluetooth); no lo necesitamos |

El nombre de la clase de Windows para el GUID gaming se suele citar como `AcerGamingFunction`, pero **está por confirmar** en tu portátil: el script de sondeo busca las clases por GUID, no por nombre.

### Métodos del GUID gaming (`WMID_GUID4`)

Todos reciben un entero de 64 bits empaquetado y devuelven otro, cuyo byte bajo es el código de estado (0 = OK). Fuente: `drivers/platform/x86/acer-wmi.c` del kernel Linux.

| ID | Método | Tipo | Entrada | Salida |
|---|---|---|---|---|
| 4 | GetGamingLED | lectura | | |
| 5 | **GetGamingSysInfo** | lectura | `comando \| (sensor << 8)` | bits 7:0 estado, 23:8 lectura |
| 15 | GetGamingFanBehavior | lectura | bitmap de ventiladores (bit 0 CPU, bit 3 GPU) | modo CPU en bits 9:8, GPU en 15:14 |
| 17 | GetGamingFanSpeed | lectura | id de ventilador (1 CPU, 4 GPU) | bits 15:8 = % |
| 23 | **GetGamingMiscSetting** | lectura | índice | bits 15:8 = valor |
| 2 | SetGamingLED | **escritura** | | |
| 14 | SetGamingFanBehavior | **escritura** | bitmap + modo (1 auto, 2 máx., 3 manual) | |
| 16 | SetGamingFanSpeed | **escritura** | id \| (% << 8), 0-100 | |
| 22 | **SetGamingMiscSetting** | **escritura** | índice \| (valor << 8) | |

Comandos de `GetGamingSysInfo`: `0x0000` = bitmap de sensores soportados (bits 39:24 de la salida; sensor N soportado si el bit N-1 está a 1), `0x0001` = leer sensor, `0x0002` = estado de batería.

Sensores: `0x01` temp. CPU, `0x02` RPM ventilador CPU, `0x03` temp. externa, `0x06` RPM ventilador GPU, `0x0A` temp. GPU.

Índices de `MiscSetting`: `0x0A` = perfiles soportados (bitmap; el kernel avisa de que "no es fiable en algunos modelos"), `0x0B` = perfil actual. Valores de perfil: `0x00` Silencioso, `0x01` Equilibrado, `0x04` Rendimiento, `0x05` Turbo, `0x06` Eco.

## 2. Qué se sabe del ANV15-51 en concreto

- **El kernel Linux tiene una entrada específica para el ANV15-51** (`quirk_acer_nitro_anv15_51`, en la rama principal a fecha de hoy) con `cpu_fans = 1`, `gpu_fans = 1`, `hwmon`, `platform_profile` y **`pwm`**. Es decir: sensores, perfiles y control manual de ventiladores activados para este modelo exacto.
- En el hilo del parche original (julio 2026), el autor lo probó en un ANV15-51 con BIOS V1.60:
  - Perfiles: `low-power`, `quiet`, `balanced` y `balanced-performance` funcionan y "cambian audiblemente el comportamiento de los ventiladores". `performance` (Turbo) lo rechaza el firmware. El bitmap `0x0A` lee `0x53` = bits 0, 1, 4 y 6 = Silencioso, Equilibrado, Rendimiento y Eco. Sin Turbo, coherente con que el ANV15-51 no tiene botón Turbo.
  - Sensores: dos ventiladores con RPM (3024 y 2685) y **una sola temperatura** (`temp1`). No se vio temperatura de GPU por WMI.
  - Dice haber comprobado en Windows que **NitroSense cambia de perfil con `SetGamingMiscSetting` índice `0x0B` y los mismos valores**. Esto es justo lo que necesitamos: la misma interfaz que NitroSense, sin tocar el EC.
  - En ese hilo el control PWM aún no estaba probado (el revisor lo pidió). La rama principal actual sí lo activa, así que se dio por bueno después; **no he podido leer la confirmación**, por eso lo marco como "plausible".
- **Batería**: el proyecto `acer-wmi-battery` lista el "Nitro V15 ANV15-51" como modelo que funciona (issue #71, informe de usuario). La interfaz es un interruptor encendido/apagado de "modo salud", que limita al 80 %. **No permite elegir otro porcentaje**, pero para tu caso (80 % normalmente, 100 % al salir) es exactamente un interruptor. Esta interfaz la usa **Acer Care Center**, no NitroSense. Falta saber si el ajuste sobrevive a un reinicio.

## 3. Veredicto por función

1. **Sensores**: viable. Temperatura de CPU y RPM de ambos ventiladores por `GetGamingSysInfo`. Para la GPU: si el bitmap no anuncia el sensor `0x0A` (lo más probable, a juzgar por Linux), usamos NVML (la librería de NVIDIA, `nvml.dll`). Ojo: consultar la GPU NVIDIA puede **despertarla** cuando está dormida (Optimus) y gastar batería; hay que leerla solo si ya está activa o si la ventana está visible.
2. **Perfiles**: viable, con 4 perfiles (Eco, Silencioso, Equilibrado, Rendimiento). Turbo no existe en este modelo. NitroSense usa la misma llamada.
3. **Batería 80/100**: muy probable, por la interfaz `BatteryControl`. Se confirma con el sondeo (solo lectura de `GetBatteryHealthControlStatus`).
4. **Ventiladores**: plausible, y es prioridad para JP. Mucho mejor que el "probablemente no" que teníamos: Linux activa el control manual para este modelo con `SetGamingFanBehavior` (modo 3 = manual) + `SetGamingFanSpeed` (0-100 % por ventilador, id 1 = CPU, id 4 = GPU). El script 03 ya lee el modo y la velocidad objetivo actuales, sin escribir. Sigue siendo la función más arriesgada (si el firmware no vuelve a automático, el portátil se puede calentar), así que va al final, con reversión probada antes (modo auto = 1).
5. **Tecla Nitro**: el firmware manda un evento WMI (`676AA15E…`, función `0x7`, tecla `0x4`/`0x5`). En Windows se puede escuchar como evento WMI, pero es casi seguro que el servicio de Acer también lo recibe y abre NitroSense. Va al final.
6. **Bandeja, atajos, modos**: no dependen de Acer. Viables.

## 4. Riesgos y cosas a decidir

- **Permisos de administrador**. Los métodos de `root\WMI` normalmente exigen ejecutar como administrador. Eso choca con "abrir en menos de 1 segundo, sin servicios". G-Helper lo resuelve arrancando con permisos elevados mediante una tarea programada al iniciar sesión (sin aviso UAC). Propuesta: hacer lo mismo. Lo confirma el sondeo (paso 3, lecturas).
- **Convivencia con NitroSense**. NitroSense sigue instalado. Su servicio (`PSSvc` u otro) puede reaplicar su perfil cuando cambia la alimentación o al despertar, y pisar el nuestro. Plan: probar siempre con la ventana de NitroSense cerrada pero sus servicios activos, y anotar si el perfil "se nos cambia solo". No desinstalar nada.
- **El estado vive en el firmware**. Leer antes de escribir y guardar el valor anterior es nuestra forma de revertir: por ejemplo, perfil anterior `0x01` → volver a escribir `0x01`.
- **NitroSensual** (Python) no habla con el firmware directamente: cambia la configuración del registro de NitroSense y deja que su servicio la aplique. Funciona, pero depende de NitroSense. Coolant debe hablar WMI directamente, que es lo que hacen el kernel y G-Helper (en ASUS).
- **Licencia**. Los GUIDs, IDs de método y formatos de bits son datos de interoperabilidad, no código. Usarlos no obliga a GPL. Solo si copiamos código de G-Helper (GPL-3.0) u otro proyecto GPL, el repo será GPL-3.0. `acer-wmi-battery` es GPL-2.0, que no se puede mezclar libremente con GPL-3.0 si es "solo v2". **Decidido (2026-12-08): MIT**, sin copiar código GPL de ningún proyecto.

## 5. Resultados del sondeo en el portátil (2026-12-04)

Script 01, como administrador. Equipo: Acer Nitro ANV15-51, **BIOS V1.26**, Windows 11 build 26300.

- **`AcerGamingFunction`** (GUID gaming) existe, con instancia `ACPI\PNP0C14\APGe_0` y 25 métodos. Están todos los que usa el kernel, con los mismos IDs: `GetGamingSysInfo` (5), `Set/GetGamingFanBehavior` (14/15), `Set/GetGamingFanSpeed` (16/17) y `Set/GetGamingMiscSetting` (22/23). Entradas `UInt32`/`UInt64` llamadas `gmInput`, salidas `gmOutput`.
- Métodos extra que Linux no usa: **`SetGamingFanTable`/`GetGamingFanTable` (18/19)**, que apuntan a curvas de ventilador; también `Set/GetGamingProfile` (1/3), `Set/GetGamingProfileSetting` (8/9), RGB del teclado y overclocking de CPU (24/25).
- **`BatteryControl`** existe con los métodos 19-23, igual que en la documentación del kernel.
- Eventos: `APGeEvent` (GUID `676AA15E…`, el de la tecla Nitro) y `AcerGenericEvent`.
- **`AcerBiosConfigurationTool`** expone `SetBiosOptions`. **Prohibido** por AGENTS.md; no se toca.
- El parche de Linux se probó con BIOS V1.60. JP tiene V1.26, así que el comportamiento puede variar (por ejemplo, el bitmap de perfiles). Actualizar la BIOS es decisión de JP, por las vías oficiales de Acer; Coolant nunca la toca.

Coste de Acer en memoria, con la ventana de NitroSense abierta:
- NitroSense: 4 procesos, unos **612 MB privados** (uno solo, 422 MB).
- Servicios y procesos de Acer en segundo plano: unos 24 procesos y unos **220 MB privados**, siempre encendidos (17 servicios).
- Total: unos 830 MB, coherente con los ~800 MB que observa JP.

## 6. Resultados de los scripts 02 y 03 (2026-12-04)

**Sensores (script 03, solo lectura): todo funciona por WMI.**
- Bitmap de sensores `0x227`: los 5 sensores soportados, **incluida la temperatura de la GPU**. No hace falta NVML (ni despertar la GPU).
- Lecturas reales: CPU 56-63 °C, GPU 50-51 °C, externa 54 °C, ventilador CPU 3600-4170 RPM, ventilador GPU 3330-3800 RPM.
- Perfil actual `0x04` (Rendimiento). Soportados `0x53` = Silencioso, Equilibrado, Rendimiento y Eco: igual que con BIOS V1.60.
- Ventiladores en modo auto/auto (`GetGamingFanBehavior` = `0x4100`). `GetGamingFanSpeed` devuelve 90 % en ambos estando en auto. Probablemente es el último valor manual o un tope, no la velocidad real: por confirmar.
- Batería: `uFunctionList = 3` (modo salud y calibración soportados), `uFunctionStatus[0] = 1`, es decir, **el límite del 80 % está activo ahora mismo**.

**NitroSense (script 02), el listón:**
- Ventana visible: **1,75-1,85 s** en caliente. La primera pasada no detectó ventana en 60 s (causa sin aclarar).
- "Usable" (responde y su CPU baja de ~10 % de un núcleo durante 0,5 s): **nunca en 60 s**. NitroSense no deja de gastar CPU mientras está abierto.
- RAM privada: servicios de Acer solos, **219 MB**; con NitroSense abierto, **1045-1050 MB**. Es decir, NitroSense añade unos **830 MB**.

Objetivos de Coolant frente a esto: ventana en menos de 1 s, menos de 50 MB, CPU en reposo de verdad.

## 7. Primera escritura: cambio de perfil (2026-12-04)

Con el OK de JP, `scripts/escritura/04-probar-perfil.ps1 -Confirmo`:
- `SetGamingMiscSetting(0x0B, 1)` (Equilibrado) → estado `0x0`. Lectura posterior: perfil 1.
- Efecto real: ventilador CPU de ~3640 a ~2540 RPM y GPU de ~3340 a ~2340 RPM en unos 10 s.
- 30 s sin que nada lo cambiara, con la ventana de NitroSense cerrada y sus servicios activos.
- Restauración a Rendimiento (`0x04`) → estado `0x0`, verificada.

**Viabilidad confirmada en Windows**: Coolant lee sensores y cambia perfiles con la misma interfaz que NitroSense, sin tocar el EC.

## 8. Control manual de ventiladores (2026-12-04)

Con el OK de JP, `scripts/escritura/06-probar-ventiladores.ps1 -Confirmo` (80 %, 15 s):
- Reversión probada primero: `SetGamingFanBehavior(ambos, auto)` → estado `0x0`.
- `SetGamingFanBehavior(ambos, manual)` y `SetGamingFanSpeed(1|4, 80)` → estado `0x0`.
- Efecto: ventilador CPU de ~3330 a **~6360 RPM**; GPU de ~2870 a **~5900 RPM** en 2 s. CPU de 55 a 49 °C.
- Vuelta a auto → estado `0x0`, verificada; las RPM empiezan a bajar enseguida.

**El control manual de ventiladores funciona en Windows en el ANV15-51**, por WMI, sin EC.

Otras lecturas (script 05): `GetGamingFanSpeed` devuelve 90 % estando en auto (no es la velocidad real). `GetGamingFanTable()` devuelve `0x1`: formato desconocido, quizá un indicador de "tabla activa". Las curvas propias se pueden implementar en la app (leer temperatura → fijar %), sin depender de `SetGamingFanTable`.

## 9. Límite de carga de batería (2026-12-07)

Con el OK de JP, `scripts/escritura/07-probar-bateria.ps1 -Confirmo`, enchufado al 79 %:
- `SetBatteryHealthControl(mask 0x01, status 0)` → `uReturn = 0`; relectura: límite desactivado. La batería empezó a cargar a ~36 W en unos 6 s.
- Restaurado con `status 1` → `uReturn = 0`, verificado.
- 30 s sin que ningún servicio de Acer pisara el ajuste.

**El interruptor 80/100 funciona en Windows**, por la misma interfaz que Acer Care Center.

## Fuentes

- Driver `acer-wmi` del kernel Linux (rama principal, leído el 2026-12-03): https://github.com/torvalds/linux/blob/master/drivers/platform/x86/acer-wmi.c
- Parche "acer-wmi: Add support for Acer Nitro ANV15-51" (LKML, julio 2026): https://lkml.iu.edu/2607.3/11762.html · respuesta del revisor: https://lkml.iu.edu/2607.3/12660.html · seguimiento: https://lkml.iu.edu/2607.3/13387.html y https://lkml.iu.edu/2607.3/15105.html
- Documentación del kernel, `acer-wmi-battery`: https://docs.kernel.org/wmi/devices/acer-wmi-battery.html
- `acer-wmi-battery` y su lista de modelos: https://github.com/frederik-h/acer-wmi-battery
- Linuwu Sense (fork mantenido, GPL-3.0): https://github.com/PXDiv/Div-Linuwu-Sense
- NitroSensual: https://github.com/KRWCLASSIC/NitroSensual
- Mensajes de las mejoras de perfiles y sensores de `acer-wmi`: https://lkml.iu.edu/hypermail/linux/kernel/2501.1/11012.html · https://lkml.indiana.edu/2502.1/11301.html

No verificado por mí: la afirmación de Notebookcheck sobre el bloqueo de ventiladores en el Nitro V 17, y el código fuente de Linuwu Sense (su web bloquea la lectura automática; leí solo el README).
