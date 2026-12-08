# Estado de Coolant

Última actualización: 2026-12-07.

## Hecho

- Investigación de la interfaz WMI de Acer y de qué funciona en el ANV15-51: [viabilidad.md](viabilidad.md). Conclusión: viable. Sensores y perfiles (4, sin Turbo) por el GUID gaming; batería 80 % por `BatteryControl`; control de ventiladores plausible (el kernel Linux lo activa para este modelo).
- Reglas de trabajo y seguridad: [AGENTS.md](../AGENTS.md). Visión: [vision.md](vision.md).
- Scripts de solo lectura en `scripts/probe/`: sondeo de clases WMI (01), medición de NitroSense (02) y lectura de sensores/perfil/ventiladores/batería solo con métodos `Get*` (03).

- 2026-12-04: sondeo 01 corrido en el portátil. Las clases `AcerGamingFunction` y `BatteryControl` existen con los métodos esperados. Resultados en viabilidad.md, sección 5.
- 2026-12-04: corregidos dos bugs del script 03 y uno del 02.
- 2026-12-04: scripts 02 y 03 corridos. Los 5 sensores (con la temperatura de la GPU) se leen por WMI; perfiles, modo de ventiladores y estado de batería también. NitroSense: 1,8 s hasta la ventana y unos 830 MB. Detalles en viabilidad.md, sección 6.
- 2026-12-04: **primera escritura OK** (con OK de JP). `04-probar-perfil.ps1`: Rendimiento → Equilibrado con estado 0x0; los ventiladores bajaron de ~3640/3340 a ~2540/2340 RPM en 10 s; el perfil aguantó 30 s sin que el servicio de NitroSense lo pisara (ventana de NitroSense cerrada); restaurado a Rendimiento y verificado. **Meta de viabilidad cumplida.**

- 2026-12-04: scripts de ventiladores listos: `scripts/probe/05-leer-ventiladores.ps1` (solo lectura) y `scripts/escritura/06-probar-ventiladores.ps1` (manual con vuelta a auto garantizada). Corridos el 2026-12-04: **control manual de ventiladores confirmado** (80 % → ~6360/5900 RPM) y vuelta a auto verificada. Detalles en viabilidad.md, sección 8.
- 2026-12-04: esqueleto de la app en `src/Coolant` (.NET 8 WinForms, bandeja + ventana, solo lectura de sensores y perfil, muestra su propia RAM y tiempo de arranque). Compilado y probado por JP el 2026-12-04: lee bien sensores y perfil; **13 MB privados, 57 MB working set, 552 ms** desde que entra en `Main` hasta que muestra la ventana (sin contar la carga del runtime; falta medir desde el doble clic con el `.exe` publicado).

Compilar y ejecutar (en el portátil, PowerShell como admin):
```powershell
winget install Microsoft.DotNet.SDK.8   # si no lo tienes
cd src\Coolant
dotnet run -c Release
```

- 2026-12-04: la app ya **cambia de perfil** (botones, solo los que anuncia el firmware) y **controla los ventiladores** (Automático / Manual 30-100 %). `FanGuard` vuelve a automático al salir, ante excepciones, al cerrar sesión, y si en manual la CPU llega a 90 °C o la GPU a 85 °C. El menú de la bandeja tiene "Ventiladores en automático". Sin compilar en el entorno de Claude.
- Limitación conocida: si se mata el proceso de Coolant con los ventiladores en manual, se quedan en manual. Pendiente: un vigilante (por ejemplo, una tarea programada que vuelva a auto si Coolant no está corriendo).
- 2026-12-04: preparado `scripts/escritura/07-probar-bateria.ps1` (cambia el modo salud al contrario, vigila y restaura). Corrido con OK de JP el 2026-12-07: al quitar el límite empezó a cargar (~36 W, de 79 a 80 %); restaurado y verificado. `uReturn` = 0 en ambos sentidos.
- 2026-12-07: la app tiene el interruptor **Carga máxima 80 % / 100 %** (ventana y menú de la bandeja), por `BatteryWmi`. Sin compilar en el entorno de Claude.
- 2026-12-07: **atajo global Ctrl+Alt+Mayús+B** para alternar la carga 80/100 sin abrir la ventana (`Platform/GlobalHotkey.cs`, `RegisterHotKey`). Se descartó Ctrl+Alt+B porque Ctrl+Alt equivale a AltGr en teclado español, y Win+Alt+B porque es el atajo de HDR de Windows 11. Si otro programa ya tiene la combinación, Coolant avisa al arrancar. El atajo aparece junto a la opción en el menú de la bandeja. Reutiliza la escritura de batería ya aprobada y probada; no hay escritura nueva.
- 2026-12-07: **icono propio** (gota con ventilador) en `src/Coolant/Assets/coolant.ico`, para la bandeja, la ventana y el `.exe`. Se regenera con `python tools/make-icon.py` (Pillow).
- 2026-12-07: **Iniciar con Windows sin UAC** (`Platform/Autostart.cs`): opción marcable en el menú de la bandeja que crea una tarea programada `Coolant` al iniciar sesión, con privilegios elevados, sin parar con batería, sin límite de tiempo y prioridad normal. Arranca con `--tray` (solo icono, sin ventana) y reintenta abrir WMI durante 20 s por si el servicio aún no está listo. Desactivarla borra la tarea. Revertir a mano: `schtasks /Delete /TN Coolant /F`. Si la tarea apunta a otra copia del `.exe`, avisa y no la cambia sola.
- Aviso de seguridad del inicio con Windows: una tarea elevada que lanza un `.exe` en una carpeta que el usuario puede escribir (Documentos, `bin\`) permite a cualquier programa sustituirlo y obtener admin sin UAC. Por eso la app pregunta antes si no está en `C:\Program Files`. Instalación recomendada (PowerShell como admin, desde la raíz del repo):
  ```powershell
  dotnet publish src\Coolant -c Release -o "C:\Program Files\Coolant"
  & "C:\Program Files\Coolant\Coolant.exe"
  ```
  Después, en la bandeja: "Iniciar con Windows". Para actualizar: salir de Coolant y repetir el `publish`.
- 2026-12-07, primera prueba de JP (publicado en `C:\Program Files\Coolant`): arranca, icono bien en bandeja y ventana, el atajo queda registrado y cambia la carga, pero **no se veía ningún aviso** (las notificaciones de Windows no salían) y **al cerrar la ventana y volver a abrir el .exe no pasaba nada** (la segunda instancia salía en silencio). Arreglado:
  - Aviso propio en pantalla (`OsdForm`, abajo en el centro, sin robar el foco) para toda la información; los avisos importantes van además a las notificaciones de Windows.
  - Abrir `Coolant.exe` con la app ya en marcha muestra su ventana (evento con nombre `Local\Coolant.Show`).
  - Arranque: 1072 ms la primera vez desde Program Files (antes 552 ms con `dotnet run`); pendiente medir una segunda apertura.
  - Probado por JP el 2026-12-07: el aviso en pantalla sale con el atajo y reabrir el .exe muestra la ventana.
- 2026-12-07: **vigilante de ventiladores** (`Hardware/FanWatchdog.cs`). Al pasar a manual, Coolant lanza `Coolant.exe --watchdog <pid>`, un segundo proceso sin interfaz que hereda la elevación. Cada 2 s: si Coolant ya no existe y los ventiladores siguen en manual, los vuelve a automático; si la CPU llega a 90 °C o la GPU a 85 °C en manual (aunque Coolant esté colgado), también. Solo usa la escritura de vuelta a automático, ya probada. Se cierra solo tras 30 s seguidos en automático, y Coolant lo relanza al volver a manual o al mover la velocidad. Registro en `%LOCALAPPDATA%\Coolant\coolant.log`. Coolant detecta si el firmware volvió a automático (dos lecturas seguidas) y actualiza la interfaz con un aviso.
  - Limitación: "Finalizar árbol de procesos" mata también al vigilante. Un apagado forzado tampoco lo cubre, pero el firmware arranca en automático.
  - Reversión de emergencia si algo falla: `.\scripts\escritura\06-probar-ventiladores.ps1 -Confirmo -SoloAuto`, o abrir Coolant y "Ventiladores en automático".
  - **Probado por JP el 2026-12-07**: manual 60 %, proceso principal matado con `Stop-Process -Force`, el vigilante volvió a automático y lo verificó (CPU Auto, GPU Auto). El registro salía con tildes rotas en PowerShell 5.1: ahora se escribe en UTF-8 con BOM (borra `coolant.log` para que se cree de nuevo).
- 2026-12-07: **inicio con Windows probado por JP**: Coolant arranca en la bandeja sin aviso de UAC.
- 2026-12-07: **curvas de ventilador propias** (`Hardware/FanCurve.cs`, `Hardware/FanCurveController.cs`). Modo "Curva" en la ventana con un desplegable: cada ventilador sigue su temperatura (el de la CPU a la CPU, el de la GPU a la GPU) con interpolación lineal. Sube de golpe, baja como mucho 3 puntos por lectura (cada 2 s) y solo escribe si cambia 2 puntos o más. Usa FanGuard, así que siguen valiendo sus límites (CPU 90 °C, GPU 85 °C → automático), la vuelta a auto al salir y el vigilante. Si se vuelve a auto por temperatura, la curva queda en pausa y se reanuda sola 10 °C por debajo de los límites. Si falta una temperatura, va a automático.
  - Curvas en `%LOCALAPPDATA%\Coolant\curvas.json`, que se crea con tres preajustes (Silenciosa, Equilibrada, Agresiva) y se puede editar a mano: `"Nombre": { "cpu": [[°C, %], ...], "gpu": [...] }`. Se lee al arrancar Coolant. Si está mal, se usan los preajustes y se avisa. Los preajustes son valores de partida, no medidos.
  - Única novedad de escritura: CPU y GPU a **porcentajes distintos** (mismo `SetGamingFanSpeed` con los ids 0x01 y 0x04 ya probados, pero antes siempre con el mismo valor). **Probado con OK de JP el 2026-12-07**: curva Equilibrada con CPU 59 °C / GPU 46 °C → CPU 39 % / GPU 31 % → 3353 / 2588 RPM, modo manual en ambos. Funciona.
  - Pendiente: probar Silenciosa/Agresiva, la vuelta a Automático y ajustar los preajustes con uso real.
- 2026-12-07: tabla de curvas del firmware (`Get/SetGamingFanTable`): no hay documentación pública del formato y `GetGamingFanTable()` solo devuelve `0x1`. Script de solo lectura `scripts/probe/08-sondear-tabla-ventiladores.ps1` para ver su firma. No hace falta para las curvas propias.
- 2026-12-07: encontrado **OpenSense** (github.com/archivesteak/opensense), alternativa abierta a NitroSense para Windows (GPL-3.0, .NET 10, WinAppSDK, servicio en segundo plano y driver PawnIO para la temperatura de la CPU). Hace curvas, modos, RGB, batería, etc. No se ha copiado nada de su código; si algún día se reutiliza, Coolant pasaría a GPL-3.0. Tiene un issue abierto del ANV15-51 con BIOS V1.60 sobre el ventilador de la GPU a tope de vez en cuando (no leído en detalle).
- 2026-12-07: **tecla Nitro, investigación**. Dos proyectos abiertos la tratan como tecla de teclado, no como evento WMI: llega con código virtual `0xFF` y un código de rastreo propio (Win11-Key-Remapper-Acer-Nitrosense dice 175; acer_control dice `0x75` extendido, según el modelo). Si un gancho de teclado de bajo nivel (`WH_KEYBOARD_LL`) se la traga, NitroSense no se abre, según el primero. Eso permitiría que Coolant la use sin tocar nada de Acer. No verificado en el ANV15-51. Script de solo lectura `scripts/probe/11-escuchar-tecla-nitro.ps1`: escucha 25 s los eventos WMI de Acer y, del teclado, solo VK `0xFF` o los códigos `0x75`/`0xAF` (no registra lo que se escribe, no bloquea nada).
  - **Implementado** (`Platform/NitroKeyHook.cs`), sin esperar al script: opción "Tecla NitroSense abre Coolant" en la bandeja. Al activarla, Coolant **aprende** el código con una pulsación (la primera tecla con VK `0xFF` en 10 s) y lo guarda en `%LOCALAPPDATA%\Coolant\settings.json`. Desde entonces se traga esa tecla exacta (VK + código de rastreo + bit de extendida) y abre o cierra la ventana. Hay otras teclas de Acer con VK `0xFF` (Fn+Win), y por eso se compara el código completo. Desactivar la opción quita el gancho, y la tecla vuelve a abrir NitroSense. El gancho va en un hilo propio, para que Windows no lo quite si la interfaz se queda ocupada. Si en 10 s no llega nada, avisa de que la tecla funciona de otra forma (ver script 11). **Probado por JP el 2026-12-07 en el ANV15-51: aprende la tecla y abre Coolant en vez de NitroSense.** El código aprendido está en su `settings.json` (no apuntado aquí).
  - Si solo llega por WMI: Coolant puede escucharla, pero no impedir que el servicio de Acer abra NitroSense. Habría que buscar otra vía.
- 2026-12-07: aplicadas dos recomendaciones de docs/curvas.md (sección 6) en las curvas: la subida va como mucho +10 puntos por lectura, salvo con la CPU a 80 °C o más o la GPU a 75 °C o más, donde sube de golpe; y con curva activa solo se avisa la primera vez que FanGuard o el vigilante vuelven a automático. Los límites 90/85 °C no cambian. Sin probar en el portátil.
- 2026-12-07: **prueba de convivencia (script 14)**. Con Coolant abierto, curva activa y gancho de la tecla NitroSense puesto: al despertar de la suspensión el portátil se quedó ~40 s en la pantalla azul de bloqueo, y las teclas pitaban; y la ventana de NitroSense salió vacía (marrón). **Con Coolant cerrado, ninguna de las dos cosas pasa** (probado por JP). Sospechas: (1) Windows congela las apps de escritorio en Modern Standby y, con el gancho de teclado de Coolant congelado, la entrada se atasca al despertar; (2) NitroSense se cuelga al encontrarse los ventiladores en manual. Pendiente de aislar con las pruebas de JP.
  - Registro del script 14 (versión anterior de Coolant, curva activa): desenchufar (3 s, el hub sigue cargando) no cambió nada; tras suspender 44 s, perfil y límite intactos; ~45 s y ~70 s después de despertar **algo puso los ventiladores en automático** y Coolant reaplicó la curva en 3-6 s (según `coolant.log`, **fue el vigilante de Coolant**: la CPU tocó 90 °C en ráfagas al despertar, GPU 56-59 °C; es el comportamiento previsto, no NitroSense). Abrir la ventana de NitroSense no cambió perfil, ventiladores ni límite. **El perfil no lo pisó nadie en ningún momento.**
  - Con el arreglo de energía: **ya no se congela al despertar** (probado por JP). Con los ventiladores en Automático, NitroSense abre (lento, ~20 s congelado y luego normal). Apoya la sospecha (2).
  - Arreglo para (2), primera versión: con la ventana de NitroSense abierta, Coolant le deja los ventiladores al firmware. Probado por JP: NitroSense abre, pero con fallos y unos 15 s congelado (los avisos de Coolant salieron bien). Si se mata NitroSense desde el Administrador de tareas, su ventana se vuelve marrón (eso es suyo).
  - Segunda versión: con la ventana de NitroSense abierta, Coolant **se aparta del todo**. Deja los ventiladores en automático y **no hace ninguna llamada WMI**: solo mira cada 2 s si sigue abierta, sin WMI. Sospecha: los dos leyendo los mismos métodos del firmware a la vez congelan a NitroSense. Al cerrarlo, Coolant vuelve a leer y reanuda la curva. El modo manual no se recupera solo. Probado por JP: NitroSense sigue con fallos y congelándose al abrir, y él solo, con Coolant cerrado, abre algo mejor, pero se queda unos segundos al 78 % de CPU.
  - **Decisión de JP (2026-12-07):** no se sigue persiguiendo los fallos de la ventana de NitroSense. Siempre ha ido mal, y JP no piensa volver a usarla si Coolant funciona. Lo que importa ya está comprobado: sus servicios en segundo plano no pisan perfil, límite ni ventiladores. Se queda el código para apartarse cuando NitroSense está abierto, que no cuesta nada.
  - Arreglo para (1), y seguridad en general (`Platform/PowerWatcher.cs`): con la suspensión (S3 o Modern Standby) o la pantalla apagada, Coolant para las lecturas, quita el gancho y, si los ventiladores estaban en manual o con curva, los devuelve a automático (la curva queda en pausa y se reanuda sola). Con la sesión bloqueada solo quita el gancho. Al volver espera 8 s. El vigilante también espera 8 s si detecta un hueco por suspensión. Sin probar en el portátil.
- 2026-12-07: **JP nota micro-tirones** (Claude y el Administrador de tareas se congelan un momento) en la última media hora con Coolant abierto, y la tecla NitroSense vuelve a abrir NitroSense. Sin aislar todavía (pendiente: ¿siguen con Coolant cerrado?). Sospecha principal: demasiadas consultas WMI (cada una pasa por el controlador embebido). En modo curva, Coolant y el vigilante sumaban unas 6 por segundo. Cambios:
  - Con la ventana cerrada, `ReadLight`: solo temperaturas, más el modo de ventiladores si Coolant los controla (2-3 consultas en vez de 6). El perfil del tooltip sale de la última lectura completa.
  - El vigilante ya no lee temperaturas. Coolant le manda un **latido** (evento `Local\Coolant.Heartbeat`) en cada lectura. El vigilante solo consulta el modo de ventiladores cada 10 s, o si Coolant muere o deja de latir 15 s; en ese caso vuelve a automático. En curva, con la ventana cerrada, se pasa de ~6 a ~1,5 consultas/s.
  - **Medición**: `CallStats` cronometra cada consulta. Cada 5 min (y al salir), `coolant.log` guarda un resumen (cuántas, media, máximo, lentas ≥250 ms), y cada consulta lenta se apunta en el momento.
  - Tecla NitroSense: el gancho se vuelve a poner cada minuto (Windows lo quita sin avisar si no responde a tiempo). Además, `PowerWatcher` sale del estado "suspendido" cuando la pantalla se enciende, por si no llegó el aviso de reanudación; si no, el gancho y las lecturas podían quedarse parados.
  - Reglas de rendimiento nuevas en AGENTS.md.
  - Primera medición en el portátil (15 min, ventana abierta): **~3 consultas/s, media 12 ms, máximo 28 ms, ninguna lenta (≥250 ms)**. El firmware va el ~4 % del tiempo ocupado con Coolant y no hay consultas atascadas: no parece la causa de los tirones.
  - JP (2026-12-07): con Coolant cerrado no hubo tirones; con esta versión, por ahora tampoco, y la tecla NitroSense vuelve a abrir Coolant. Probablemente venían de la versión anterior (el vigilante leyendo todo cada 2 s y el gancho perdido). Si vuelven: LatencyMon con y sin Coolant, y `coolant.log`.
- 2026-12-08: **los tirones volvieron, también con Coolant cerrado.** LatencyMon dio picos de ~5 ms con Coolant abierto (ISR Wdf01000.sys, DPC winhvr.sys = hipervisor) y 0,7 ms cerrado, pero las dos pruebas no eran comparables (5× más fallos de página duros en la primera). Auditoría del portátil en solo lectura, hecha por otra IA con un prompt preparado aquí:
  - **Causa principal: memoria agotada** (commit al 96 %, 39,5/41,2 GB con 16 GB de RAM), con 24 000 páginas/s desde el disco y lecturas de C: de 0,55 s de media. Culpables: fuga en `wlanext.exe` (extensión Intel PROSet de 2023, 7,2 GB), Ollama de otra prueba y 13 días sin reiniciar.
  - **Fuga de identificadores en `AcerCentralService` y `AcerSystemCentralService`** (millones). Medido tras reiniciar: crecen a un ritmo constante de ~250-280/min con y sin Coolant, así que es de Acer y no de Coolant.
  - JP desactivó la tarea `NitroSenseLauncher` (respaldo XML en su equipo; revertir con `Enable-ScheduledTask -TaskName NitroSenseLauncher`), reinició el servicio WLAN (de 7,2 GB a 5 MB, lecturas de disco a ~0) y reinició el equipo. Después, 25 min con Coolant abierto y cerrado **sin un solo tirón**.
  - Pendiente: vigilar `wlanext.exe` (si vuelve a crecer, quitar o actualizar PROSet); actualizar el software de Acer; poner los servicios de Acer en manual solo cuando JP deje NitroSense del todo (decisión suya).
  - El registro viejo sin BOM se borra solo la primera vez, para que las tildes salgan bien.
- 2026-12-07: la app compila sin errores ni avisos en el entorno de Claude (Roslyn 4.11 con los paquetes de referencia de .NET 8 y WindowsDesktop). Aún no probado en el portátil: atajo, icono y tarea programada.

## Pendiente

1. Convivencia con NitroSense: hecho (2026-12-07). Sus servicios no pisan nada, y los fallos de su ventana quedan fuera de alcance por decisión de JP. Más adelante, si JP quiere: comprobar si Coolant funciona igual con los servicios de Acer parados (no desinstalar sin su decisión, AGENTS.md regla 5).
2. Correr `scripts/probe/08-sondear-tabla-ventiladores.ps1` (solo lectura) para ver la firma de la tabla del firmware.
3. Probar las curvas en el portátil y ajustar los preajustes con medidas reales (ruido y temperaturas). Después: editor visual de curvas y recordar el modo elegido entre reinicios.
4. Tecla Nitro: hecho (Fn+Win sigue funcionando con el gancho activo, probado por JP).
5. Hacer configurable el atajo (ahora fijo en el código).

## Decisiones

- Stack: C# / .NET (revisable).
- Solo lectura por defecto; ninguna escritura sin OK explícito de JP y reversión probada; nunca EC ni BIOS. NitroSense se queda instalado.
- Sin plazos.
- Licencia: **pendiente**. GPL-3.0 solo si reutilizamos código GPL.
- Arranque con Windows por tarea programada elevada (no por la clave Run del registro, que mostraría el aviso de UAC en cada inicio). Desactivado por defecto; lo activa JP desde la bandeja.
- Atajo de batería: Ctrl+Alt+Mayús+B.
- 2026-12-07: los fallos de la ventana de NitroSense no se investigan (JP no va a usarla). Coolant se aparta si está abierta.

## Preguntas abiertas

- ¿Los métodos de `root\WMI` funcionan sin administrador? No comprobado (todas las pruebas se hicieron como admin). La app pide admin en el manifiesto y evita el aviso de UAC con la tarea programada elevada, como G-Helper.
- ¿El límite de batería sobrevive a un reinicio?
