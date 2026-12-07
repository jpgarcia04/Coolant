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

## Forma de trabajar

- **El contexto vive en el repo.** Al terminar cada sesión o hilo, actualiza [docs/estado.md](docs/estado.md) con lo hecho, lo pendiente y las decisiones tomadas, de modo que otro agente retome sin que JP tenga que explicar nada.
- JP crea los repos vacíos; el agente hace el push. Trabajar en ramas y abrir PR; no hacer push directo a `main`.
- Las pruebas de hardware solo se pueden hacer en el portátil de JP. Cuando algo depende de una prueba, prepara el script, explica qué devolver y espera el resultado. No inventes resultados.
- Si una decisión cambia el objetivo (stack, licencia, alcance), pregúntale a JP. Si se puede deshacer, hazla y avisa.
- Dile a JP cuando algo de su plan está mal planteado, con argumentos y fuentes.
- Idioma: español. Código e identificadores en inglés.

## Stack (revisable)

C# / .NET en Windows, inspirándose en la arquitectura de G-Helper. Licencia pendiente: GPL-3.0 solo si se reutiliza código GPL (ver docs/viabilidad.md, sección de riesgos).

## Mapa del repo

- `docs/vision.md`: por qué, objetivos, funciones y plan.
- `docs/viabilidad.md`: interfaz WMI de Acer y qué funciona en el ANV15-51, con fuentes.
- `docs/estado.md`: estado vivo del proyecto.
- `docs/curvas.md`: de dónde salen los valores de las curvas de ventilador y cómo medirlos.
- `scripts/probe/`: scripts PowerShell de solo lectura para sondear y medir.
- `scripts/escritura/`: scripts que escriben (cada uno con su reversión).
- `src/Coolant/`: la app (.NET 8 WinForms). `Hardware/` habla con WMI; `Platform/` con Windows (atajo global, tarea programada).
- `tools/`: utilidades de desarrollo (generar el icono).
