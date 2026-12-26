# AGENTS.md

Reglas para cualquier agente (Claude, Antigravity u otro) que trabaje en Coolant. Léelas completas antes de tocar nada.

## Qué es Coolant

Una alternativa ligera a NitroSense para el Acer Nitro V15 ANV15-51 (Windows). Visión completa en [docs/vision.md](docs/vision.md). Lo que se sabe del hardware, en [docs/viabilidad.md](docs/viabilidad.md).

## Seguridad (innegociable)

El código habla con el firmware de un portátil real, el único que tiene JP. Un error puede dejarlo sin ventilación o en un estado raro.

1. **Primero, solo lectura.** Todo sondeo empieza enumerando clases y llamando únicamente a métodos `Get*`.
2. **Ninguna escritura sin el OK explícito de JP**, dado en la conversación para esa escritura concreta. Escritura = cualquier método `Set*` (perfiles, ventiladores, batería, LEDs) o cualquier cosa que cambie estado del hardware.
3. **Cada escritura necesita una reversión probada antes.** Leer y guardar el valor actual, escribir, leer de nuevo y tener a mano el comando que restaura el valor anterior. Para ventiladores, la reversión es volver a modo automático (`SetGamingFanBehavior` con modo `1`), y debe probarse antes que cualquier velocidad manual.
4. **Nunca escribir directamente en el EC** (puertos de E/S, RW-Everything, WinRing0, drivers de acceso a memoria) **ni tocar la BIOS o el firmware**. Solo las mismas interfaces WMI que usa NitroSense o Acer Care Center.
5. **NitroSense sigue instalado** hasta que Coolant funcione. No proponer desinstalarlo ni desactivar sus servicios. Documentar cómo convivir con ellos.
6. Los scripts que solo leen llevan `solo lectura` en su cabecera. Un script que escribe va en otra carpeta, nunca mezclado.

## Rendimiento (que Coolant nunca ralentice el portátil)

Cada consulta WMI de Acer la ejecuta el controlador embebido del portátil. Muchas, o muy seguidas, se pueden notar como tirones. Reglas:

1. **Mínimas consultas.** Con la ventana cerrada solo se lee lo imprescindible (temperaturas y, si Coolant controla los ventiladores, su modo). RPM, perfil y demás, solo con la ventana abierta. Nada de sondear "por si acaso".
2. **Nada pesado en el hilo de la interfaz ni en el gancho de teclado.** El gancho solo compara y pasa el trabajo a otro hilo; vive en su propio hilo.
3. **Quieto cuando no hace falta:** al suspender, con la pantalla apagada o bloqueado, y con NitroSense abierto.
4. **Medir antes de añadir.** `coolant.log` guarda cada 5 min un resumen de consultas (cuántas, media, máximo y lentas ≥250 ms). Cualquier función nueva que consulte el firmware tiene que mostrar en ese resumen que no sube la carga sin motivo.
5. Si JP nota tirones o lentitud, lo primero es comprobar si siguen **con Coolant cerrado**, y mirar `coolant.log`.

## Forma de trabajar

- **El contexto vive en el repo.** Al terminar cada sesión o hilo, actualiza [docs/estado.md](docs/estado.md) con lo hecho, lo pendiente y las decisiones tomadas, de modo que otro agente retome sin que JP tenga que explicar nada.
- JP crea los repos vacíos; el agente hace el push. Trabajar en ramas y abrir PR; no hacer push directo a `main`.
- Las pruebas de hardware solo se pueden hacer en el portátil de JP. Cuando algo depende de una prueba, prepara el script, explica qué devolver y espera el resultado. No inventes resultados.
- Si una decisión cambia el objetivo (stack, licencia, alcance), pregúntale a JP. Si se puede deshacer, hazla y avisa.
- Dile a JP cuando algo de su plan está mal planteado, con argumentos y fuentes.
- Idioma: español. Código e identificadores en inglés.

## Stack (revisable)

C# / .NET en Windows, inspirándose en la arquitectura de G-Helper. Licencia: **MIT** (decidido por JP el 2026-12-08). No copiar código GPL (G-Helper, OpenSense, Linuwu Sense): obligaría a cambiar de licencia.

## Mapa del repo

- `docs/vision.md`: por qué, objetivos, funciones y plan.
- `docs/viabilidad.md`: interfaz WMI de Acer y qué funciona en el ANV15-51, con fuentes.
- `docs/estado.md`: estado vivo del proyecto.
- `docs/curvas.md`: de dónde salen los valores de las curvas de ventilador y cómo medirlos.
- `docs/propuestas/`: análisis de funciones propuestas antes de implementarlas.
- `scripts/probe/`: scripts PowerShell de solo lectura para sondear y medir.
- `scripts/escritura/`: scripts que escriben (cada uno con su reversión).
- `src/Coolant/`: la app (.NET 10 WinForms). `Hardware/` habla con WMI; `Platform/` con Windows (atajo global, tarea programada, uso de CPU/GPU/RAM, lista de procesos de la pestaña Procesos); `History/` es la caja negra (historial de 48 h, sin consultas nuevas al firmware); `UI/` dibuja la interfaz a mano (GDI+).
- `tests/`: pruebas sin hardware, que corre el CI en cada PR (`FanCurve.Tests`: curva de ventiladores y límites de temperatura en manual; `FanGuard.Tests`: el `FanGuard` de verdad con un firmware falso, y el cerrojo del firmware; `FanEditor.Tests`: editor de curvas y detector de EC colgado; `ProfileAdvisor.Tests`: lógica de las sugerencias de perfil; `BlackBox.Tests`: formato y anillo de la caja negra; `AppGroups.Tests`: agrupar procesos por app y esconder los de Windows). `Coolant.sln` abre la app y las pruebas.
- `tools/`: utilidades de desarrollo (generar el icono; `banco-ui/`, banco de pruebas de la interfaz: WPF, WinForms y WinForms dibujado a mano, sin hardware; `banco-procesos/`, mide la pestaña Procesos y saca capturas en un Windows de GitHub con `.github/workflows/banco-procesos.yml`).
- `installer/`: instalador (Inno Setup, `coolant.iss`); lo compila `.github/workflows/instalador.yml`, que también corre las pruebas y, con una etiqueta `v*`, publica la Release con las notas de `CHANGELOG.md`.
- `.github/`: CI y plantillas de issue (fallo, compatibilidad) y de PR.
- `CHANGELOG.md` (cambios por versión: añade ahí lo que cambie para el usuario), `CONTRIBUTING.md` (cómo colaborar, para personas) y `SECURITY.md` (avisos de seguridad en privado).
- `design/`: maquetas de la interfaz (HTML, se abren en el navegador). Decisiones de diseño en `docs/diseno.md`.
