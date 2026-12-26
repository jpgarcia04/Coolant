# Cambios

Los cambios importantes de cada versión de Coolant, de la más nueva a la más antigua. El formato sigue [Keep a Changelog](https://keepachangelog.com/es-ES/1.1.0/) y las versiones, [Semantic Versioning](https://semver.org/lang/es/).

## [1.4.1] - sin publicar

Arreglos de la revisión de la 1.4.0. Ninguna consulta nueva al firmware.

### Seguridad

- **Si el firmware contesta con error al preguntarle el modo, Coolant sigue vigilando.** Antes tomaba ese error por "ya están en automático": tras dos seguidos dejaba de mirar el límite de temperatura con los ventiladores en Manual o con curva, y el vigilante se cerraba.
- **Un fallo a medias queda vigilado.** Si el firmware acepta el modo manual pero no la velocidad, y tampoco deja volver a automático, Coolant los trata como en manual (límite de temperatura y vigilante).
- **La curva y el Manual no vuelven solos al despertar.** Tras suspender o apagarse la pantalla, los ventiladores se quedan en automático y Coolant lo avisa. Es lo que decía el README, pero la curva se volvía a poner a los pocos segundos.
- **Un firmware atascado no deja congelada la ventana a la espera.** Los botones, abrir la ventana y *Salir* esperan como mucho unos segundos a la consulta en marcha; si no termina, avisan del fallo.

### Corregido

- **Sin lecturas, sin temperaturas.** Si el firmware falla o deja de responder, o NitroSense está abierto, el Inicio borra los últimos valores y dice por qué. Antes los dejaba como si fueran actuales.
- **Con la curva en pausa, el Inicio lo dice**, en vez de "Curva Equilibrada" y "Vigilando".
- **Los avisos cuentan lo que pasó de verdad.** Ya no dicen que los ventiladores quedan en automático si el firmware no lo aceptó.
- **Curvas de serie al día.** Quien instaló Coolant antes del 8 de diciembre seguía con los primeros preajustes. Se cambian por los definitivos si no se han tocado; los editados y la curva Personalizada no cambian.
- **Historial: la gráfica de RPM llega a 8500.** Antes cortaba a 7000 y los ventiladores pasan de 8000.
- **La sugerencia de "carga baja" ya no parpadea** con la CPU rondando el 15 %: aparece por debajo del 15 % y se quita al llegar al 18 %.
- **"Calentando" solo culpa de la temperatura de la NVIDIA a quien la usa**, no a una app que trabaja en la gráfica integrada.

## [1.4.0] - 2026-12-26

### Seguridad

- **En el límite de temperatura, ventiladores al 100 %.** En Manual o con curva, si la CPU llega a 90 °C o la GPU a 85 °C, los ventiladores suben al 100 % y se quedan así hasta que la CPU baja de 80 °C y la GPU de 75 °C; después vuelven a la velocidad de antes (o a lo que pida la curva). Antes volvían a automático, pero en Equilibrado el firmware de Acer los deja en ~54 % a esas temperaturas, así que la protección los bajaba justo en el pico. Si el firmware no deja poner el 100 %, o falta una temperatura, siguen volviendo a automático como antes.

### Añadido

- **Pestaña Procesos.** Las apps que más consumen ahora mismo (hasta 15), con las cifras del Administrador de tareas: CPU, memoria (conjunto de trabajo privado, la columna «Memoria») y GPU. Cada app suma sus procesos, como «Claude (13)», y los de ayuda cuentan para su app. No salen los procesos de Windows ni los servicios (Defender, Windows Update, Administrador de ventanas de escritorio, Secure System...); lo que se esconde se suma en una línea al pie para que las cuentas cuadren. Lo que va en segundo plano sin ventana (Ollama, un servidor de desarrollo) solo sale si consume de verdad. Se ordena por CPU, Memoria o GPU con un clic en la cabecera. Solo lee mientras la pestaña está a la vista (cada 2 s, una llamada a Windows); en otra pestaña o con la ventana cerrada no gasta nada. No toca el firmware ni WMI.
- **Tarjeta «Apps» en el Inicio.** Si la ventana es alta (por ejemplo, en un monitor vertical), bajo los módulos salen las apps que más consumen (de 4 a 8 filas, según el alto), con los mismos datos que la pestaña Procesos. Con la ventana baja no sale y no se lee nada.
- **Quién calienta el portátil.** Con la CPU a 75 °C o más, o la GPU a 70 °C o más, Procesos y la tarjeta del Inicio marcan la app que más la está usando ("Calentando: FC 26 · GPU 85 % → 74 °C"). Con las temperaturas que Coolant ya lee: ninguna consulta nueva al firmware.
- **Aviso de fugas, solo si hay un problema.** Si la memoria o los identificadores de una app crecen sin parar durante 10 minutos (y bastante: +300 MB o +20 000 identificadores), su fila lo marca con ▲. Los servicios de Acer y wlanext.exe se vigilan aunque estén escondidos: si un servicio de Acer pasa de 100 000 identificadores o wlanext.exe de 1 GB, sale una línea de aviso. Si todo va bien, no se ve nada.
- **Historial: cuánto duraron los picos.** El resumen de arriba dice cuántos ratos pasó la CPU de 90 °C en el rango y cuánto duró el más largo (por ejemplo, "≥90 °C: 2 ratos, el más largo ≤20 s"). Unos segundos a 90-99 °C al abrir un juego es el turbo del procesador; minutos seguidos ya no.

### Cambiado

- **Barra de título oscura**, del mismo color que la barra de Coolant (Windows 11; en Windows 10, oscura).
- **El icono lleva la turbina en todos los tamaños.** Antes, por debajo de 32 px (barra de título, bandeja y barra de tareas a escala 100 %) se dibujaba solo la gota, y no se parecía al del menú Inicio.
- **La leyenda de los medidores pasa a un «?»** arriba a la derecha del Inicio: al pasar el ratón explica qué es cada arco, la marca del límite y la gota.
- **Con batería, el Inicio se anima a 30 fps** en vez de 60: la mitad de CPU, mismo movimiento (un poco menos suave). Vuelve a 60 al enchufar.
- **Sugerencias de perfil: las reglas por app se miran cada 10 s** en vez de en cada lectura (cada 2 s con la ventana abierta). La detección de NitroSense abierto sigue en cada lectura.

## [1.3.0] - 2026-12-13

### Añadido

- **Pestaña Ajustes** (icono de la derecha de la barra, o *Ajustes…* en el menú del icono). Reúne las opciones que antes eran casillas del menú del icono: Iniciar con Windows, Animación al abrir, Tecla NitroSense abre Coolant, Sugerencias de perfil (con *Editar reglas por app…*) y Caja negra, más la nueva *Gota con color de temperatura* y el atajo de carga máxima. Cada una funciona igual que antes. Si la ventana es baja o estrecha, la página se desplaza con la rueda del ratón.
- **Acerca de**: versión, autor, memoria en uso, tiempo en abrir, modelo y si su control de ventiladores está probado (lo que piden los informes de fallo), y enlaces al repositorio, a *Informar de un problema* y a la carpeta de datos (`coolant.log`). Los enlaces se abren a través del Explorador de Windows, así que el navegador nunca arranca con los permisos de administrador de Coolant.
- **Gota de la bandeja con color de temperatura.** Con la ventana cerrada, el icono de la bandeja pasa a ámbar, naranja o rojo cuando la CPU o la GPU se calientan, y muestra un "!" si el firmware deja de responder o el detector de EC colgado salta. Al abrir la ventana vuelve a la gota normal. Usa las lecturas que Coolant ya hace (cada 10 s con la ventana cerrada): ninguna consulta nueva al firmware. Solo cambia al cruzar una franja (media de dos lecturas y 3 °C de margen al bajar), así que no parpadea. Se apaga en Ajustes con *Gota con color de temperatura*.

### Cambiado

- El menú del icono se queda con las acciones rápidas: Abrir, Ventiladores en automático, el límite de carga, Ajustes…, la versión y Salir.

## [1.2.0] - 2026-12-10

Revisión a fondo antes de abrir el repositorio: protección de los ventiladores más estricta, .NET 10 y documentación para colaborar.

### Seguridad

- **Sin temperaturas, automático.** Con los ventiladores en Manual o con curva, si Coolant no consigue leer el firmware tres veces seguidas (unos 6 s), los devuelve a automático y avisa. Antes esperaba a que actuara el vigilante.
- **Una temperatura que falta ya no cuenta como 0 °C.** Si el firmware deja de dar la temperatura de la CPU o de la GPU dos lecturas seguidas con los ventiladores en Manual, vuelven a automático. Antes, en ese caso, el límite de 90/85 °C no podía saltar.
- **El vigilante solo recibe señal de vida con lecturas buenas.** Si Coolant sigue abierto pero no lee nada, el vigilante lo trata como colgado y devuelve los ventiladores a automático a los ~15 s.
- **Manual al arrancar, automático.** Si al abrir Coolant los ventiladores ya estaban en manual (por ejemplo, tras un cierre brusco), los pone en automático. Antes solo lo mostraba en la ventana, sin las protecciones activas.
- **Manual y curvas bloqueados en modelos no probados.** En un portátil que no sea el ANV15-51, Coolant pregunta antes de usarlos la primera vez (la respuesta por defecto es No) y recuerda lo que contestes.
- **Una sola consulta al firmware a la vez, también para la batería.** Leer y cambiar el límite de carga pasa por el mismo cerrojo que el resto de consultas.
- **Iniciar con Windows más robusto.** La tarea arranca Coolant como administrador, así que nada de lo que la rodea puede quedar al alcance de otros programas: el instalador siempre instala en `C:\Program Files\Coolant` (ya no deja elegir otra carpeta), y desde una carpeta que cualquier programa puede escribir el instalador no crea la tarea. La definición de la tarea se escribe en un archivo temporal junto al programa, que Coolant comprueba y mantiene abierto mientras se lo pasa a `schtasks`. `schtasks`, el Bloc de notas y el Explorador se lanzan por su ruta completa de Windows, la comprobación de carpeta protegida ya no acepta carpetas que solo empiezan como `C:\Program Files`, y si `schtasks` no responde en 15 s, se corta.
- **DLL solo de System32.** Las DLL de Windows que usa Coolant se cargan siempre de `System32`, nunca de la carpeta del programa.
- **Ajustes sin archivos a medias.** `settings.json` y `curvas.json` se escriben en un archivo temporal y se cambian de golpe: un corte de luz a mitad no los deja dañados.

### Cambiado

- **.NET 10** (con soporte hasta noviembre de 2028). .NET 8 dejó de tener soporte el 10 de noviembre de 2026. El instalador lo sigue llevando dentro: no hay que instalar nada aparte. Coste: unos 4 MB más de RAM (~40 MB con la ventana abierta); el arranque no cambia.
- **La espera de 3 minutos se ve.** Al iniciar con Windows aparece el icono en la bandeja desde el primer segundo, con la cuenta atrás. Si abres Coolant durante la espera, la ventana sale al terminarla; *Salir* lo cierra, y el instalador también puede cerrarlo. Antes no se veía nada en esos 3 minutos.
- **Números más claros:** RPM sin separador de miles ("4350 rpm") y decimales con el separador de tu región.
- **`coolant.log` más útil:** los errores se apuntan con su detalle, y al pasar de 256 KB el registro se guarda como `coolant.old.log` y empieza de nuevo.
- Algunos textos de la app hablaban del desarrollador: ahora sirven para cualquier usuario.

### Añadido

- `CONTRIBUTING.md`, `SECURITY.md` y este `CHANGELOG.md`, con plantillas para avisar de fallos, para informes de compatibilidad y para PR.
- `Coolant.sln`, para abrir la app y las pruebas en Visual Studio o Rider.
- 38 pruebas sin hardware de la curva de ventiladores y de los límites de temperatura (`tests/FanCurve.Tests`).
- CI: cada batería de pruebas se comprueba por separado, permisos mínimos, la etiqueta tiene que coincidir con la versión del proyecto, y cada Release publica las notas de este archivo y el SHA-256 del instalador (`SHA256SUMS.txt`).

## [1.1.0] - 2026-12-09

### Añadido

- **Caja negra.** Guarda 48 h de temperaturas, uso de CPU, RAM, RPM y qué hacía Coolant con los ventiladores, una fila cada 10 s, en `%LOCALAPPDATA%\Coolant\historial.bin` (unos 270 KB, nunca crece). No añade consultas al firmware. Se apaga desde la bandeja.
- **Pestaña Historial:** rangos de 1, 6, 24 y 48 h, huecos rayados cuando Coolant no estaba corriendo y exportación a CSV.

### Arreglado

- Las turbinas de la pantalla de Inicio daban un tirón al llegar cada lectura. Ahora las lecturas del firmware y el fondo se calculan en otro hilo.
- En el editor de curvas, un punto tapaba la etiqueta «Automático» de la zona roja.

## [1.0.0] - 2026-12-09

Primera versión.

- Temperatura y % de uso de CPU y GPU, RPM y RAM en tiempo real. La GPU NVIDIA apagada sale como "Reposo", sin despertarla.
- Perfiles de rendimiento: los que anuncia el firmware (Eco, Silencioso, Equilibrado y Rendimiento en el ANV15-51).
- Ventiladores en Automático, Manual (30-100 %) o Curva, con tres preajustes y un editor arrastrable.
- Protecciones: vuelta a automático a 90 °C de CPU o 85 °C de GPU, al salir, al cerrar sesión y al suspender, y un vigilante en otro proceso por si Coolant se cierra de golpe.
- Límite de carga 80 % / 100 %, con el atajo global Ctrl+Alt+Mayús+B.
- La tecla NitroSense puede abrir Coolant (opcional).
- Sugerencias de perfil discretas. Coolant nunca cambia el perfil solo.
- Detector de EC colgado, que avisa y dice qué hacer.
- Iniciar con Windows sin aviso de UAC, con una espera de 3 minutos tras iniciar sesión.
- Instalador autocontenido (no hace falta instalar .NET).
