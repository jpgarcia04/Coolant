# Diseño de la interfaz

Estado: **propuesta, pendiente del OK de JP**. La app de producción (`src/Coolant`, WinForms) no se ha tocado.

Maqueta interactiva: [`design/prototipo/index.html`](../design/prototipo/index.html). Se abre con doble clic en cualquier navegador; los datos son simulados (abajo hay controles para simular carga, cambiar el acento y repetir la animación de arranque).

## Idea

Coolant es una app de refrigeración, así que el color es información: **el acento de toda la interfaz sigue a la temperatura**. En reposo es azul hielo (`#4FD8EB`), sube a ámbar (`#FFB547`) hacia 64 °C y llega a rojo brasa (`#FF5A36`) a partir de 86 °C. Sin abrir ningún número se sabe si el portátil está frío o caliente. Para quien prefiera un color fijo, hay un acento "Ámbar" en Ajustes.

Es lo que lo separa de NitroSense (naranja fijo, fondo fotográfico, marcos biselados): aquí el fondo son **isotermas** (líneas de temperatura como un mapa de calor), el logo es una **gota con una turbina** y los medidores son de instrumento, no de videojuego.

## Piezas

- **Logo**: gota de refrigerante con una turbina de cinco álabes dentro. Se usa en la barra de título, en Ajustes y en la tecla NitroSense.
- **Animación de arranque** (unos 3 s): el anillo térmico se dibuja, aparece el contorno de la gota, la turbina arranca a tope y se frena como un ventilador real, el refrigerante llena la gota, se escribe "coolant" y el logo vuela a la barra de título. En la app (2026-12-08): solo al abrir Coolant con ventana (nunca al arrancar en la bandeja con Windows), se quita en la bandeja con "Animación al abrir" y no sale si Windows tiene desactivados los efectos de animación. Un clic la adelanta.
- **Momento Nitro**: al pasar a Rendimiento, una onda sale del núcleo y la turbina del título da un giro.
- **Inicio** (v2, tras el primer comentario de JP): **CPU y GPU con el mismo protagonismo**, dos medidores gemelos. En cada uno: anillo exterior = temperatura (con su límite de protección, 90 °C la CPU y 85 °C la GPU), anillo interior = **porcentaje de uso**, la temperatura grande en el centro, las RPM de su ventilador abajo y una turbina detrás que gira según esas RPM. En medio, **la gota de Coolant** con su turbina, que se llena según el **porcentaje de RAM** usada (con los GB debajo). Debajo, cuatro módulos: perfil, ventiladores, batería y protección.
- **Ventiladores**: dos turbinas que giran a velocidad proporcional a sus RPM, modo Automático / Manual / Curva, y **editor de curvas arrastrable** (CPU y GPU por separado, con los preajustes reales de `FanCurve.cs`, la zona de vuelta a automático marcada y el punto de trabajo en vivo).
- **Modos**: los cuatro perfiles del firmware con iconos propios (un medidor con la aguja más o menos a la derecha), el modo juego como "Próximamente" y la tecla NitroSense.
- **Batería**: 80/100 con el atajo, una batería grande con la marca del límite y un hueco para la salud de la batería (datos de Windows, aún por leer).
- **Ajustes**: inicio con Windows, tecla NitroSense, animación, acento, atajo y "acerca de" con la RAM y el tiempo de arranque. En la app (1.3.0, `UI/SettingsPage.cs`): sin "acento" ni animación de tres opciones (no existían; ajustes nuevos solo con el OK de JP); con sugerencias de perfil y caja negra, y "Acerca de" con autor, modelo y enlaces.
- **Panel de supervisión** siempre visible a la derecha: temperaturas con gráfica del último minuto, RPM, perfil, modo de ventiladores, batería, RAM del sistema y lo que ocupa Coolant.
- Avisos en pantalla abajo en el centro, como `OsdForm`.

## Tokens

| Uso | Valor |
| --- | --- |
| Fondo / panel / borde | `#0F1216` / `#161A20` / `#242A32` |
| Texto / secundario | `#E9EDF1` / `#9AA4B0` |
| Escala térmica | `#4FD8EB` → `#FFB547` → `#FF5A36` |
| Tipografía de marca y números | Unbounded (OFL) |
| Tipografía de interfaz | Manrope (OFL) |

Las dos fuentes son libres (SIL Open Font License) y se pueden incluir en la app.

## Cómo está hecho en la app (decidido 2026-12-08)

**WinForms dibujado a mano con GDI+**, como G-Helper (WPF descartado por RAM: ver resultados abajo). Código en `src/Coolant/UI/` y `MainForm.cs`:

- `UI/Theme.cs` (`Gfx`): colores, gradiente térmico, fuentes Unbounded/Manrope (en `Assets/fonts/`, se copian junto al .exe en `fonts\`, se cargan la primera vez que se pinta), la gota y la turbina como `GraphicsPath`.
- `UI/HomeHero.cs`: medidores gemelos y gota. Fondo en un mapa de bits fijo, datos en otro que solo se rehace mientras los valores se deslizan (~0,3 s tras cada lectura), y cada fotograma (60 fps) solo se repintan las zonas de las turbinas. Cuando el color del fondo cambia con la temperatura, el fondo nuevo se dibuja en otro hilo (sin fuentes; los números de la escala van en la capa de datos) y se cambia al terminar. Las turbinas giran a una velocidad que sigue a las RPM en ~0,5 s.
- `UI/DrawnPanel.cs`: panel pintado con zonas clicables/arrastrables (los botones píldora y el deslizador son dibujo, no controles).
- `MainForm.cs`: pestañas Inicio y Ventiladores (Modos y Batería se añadirán cuando tengan contenido propio; hoy perfil y batería están en Inicio), panel de supervisión con gráficas de 2 min, y la RAM y arranque de Coolant abajo.
- `UI/SettingsPage.cs`: pestaña Ajustes, que se abre con el icono de deslizadores de la barra (como la maqueta). Filas medidas y dibujadas a mano (título, texto que se parte en líneas, interruptor o teclas a la derecha); dos columnas desde 820 px de contenido, una por debajo (Acerca de debajo). Si no cabe, se desplaza con la rueda (`DrawnPanel.Wheel`) y sale una barra fina. Solo pinta y lanza eventos: TrayContext aplica los cambios con los mismos métodos que tenían las casillas del menú.
- `UI/SplashForm.cs`: animación de arranque. `SplashScene` dibuja los fotogramas (misma coreografía y tiempos que la maqueta, curvas `cubic-bezier` incluidas; sin el desenfoque de las letras). `SplashForm` es una ventana sin borde ni foco, con transparencia, encima del área de cliente: la ventana principal ya está abierta y pintando debajo, y al desvanecerse se ve la interfaz real sin capturas. Antes del vuelo solo se repinta el centro. Al terminar se cierra y apunta su coste en `coolant.log` (línea `arranque:`).
- `Platform/SystemStats.cs`: uso de CPU (`GetSystemTimes`, la fórmula del Administrador de tareas desde Windows 11 24H2; `% Processor Utility` daba el doble), RAM (`GlobalMemoryStatusEx`) y uso de la GPU NVIDIA (contadores "GPU Engine": el motor más ocupado de cualquier tipo, como el Administrador de tareas; la GPU se identifica una vez por DXGI, sin crear dispositivos). Cada segundo, solo con la ventana abierta, los contadores fuera del hilo de la interfaz.
- Editor de curvas (pestaña Ventiladores, `MainForm.DrawCurveCard`, lógica en `Hardware/CurveEdit.cs`): como la maqueta. Curvas guardadas, CPU/GPU, otra curva punteada, zona "Automático" desde el límite de protección, punto de trabajo en vivo, puntos arrastrables (`DrawnPanel.Hit2D`). Arrastrar crea la "Personalizada" y al soltar se guarda en `curvas.json`.

Reglas que se cumplen:

- La interfaz **no añade consultas WMI**: pinta lo que ya lee `ReadAll`/`ReadLight`.
- Ventana oculta o minimizada: **ninguna animación**, se sueltan los mapas de bits y los contadores de la GPU. (La ventana se oculta, no se destruye: TrayContext la usa para avisos; el banco mostró que con los mapas de bits fuera queda ~1-3 MB por encima de la ventana vieja.)
- Escalado por DPI: todo se dibuja en píxeles lógicos y se escala con la transformación.
- Ventana estrecha (monitor vertical, pedido por JP el 2026-12-08): por debajo de 1300 px lógicos de ancho se oculta el panel de supervisión (lo que muestra ya está en el Inicio; la RAM y el arranque de Coolant pasan a la barra de arriba), los medidores se encogen sin cortarse, los botones de los módulos bajan de fila y el panel de módulos crece lo justo. El aviso de EC colgado va en una franja roja bajo la barra, visible en cualquier tamaño. Ancho mínimo: 860 px.

Pendiente de comprobar en el portátil: que el uso de GPU coincida con el Administrador de tareas, el coste real de leer los contadores de GPU, y que DXGI no despierte la GPU NVIDIA (icono "Actividad de GPU" del panel de NVIDIA). Si algo de esto falla, plan B para la GPU: NVML. Sin teclado todavía (los botones dibujados no reciben foco).

## Resultados del banco (2026-12-08, portátil de JP)

Media de varias vueltas, ventana de 1380×860, datos simulados:

| Modo | Arranque | RAM privada abierta | CPU abierta | RAM privada cerrada |
| --- | --- | --- | --- | --- |
| WinForms, controles normales | 0,3 s | 16,8 MB | 0,2 % | 17,5 MB |
| **WinForms, Inicio dibujado a mano (GDI+)** | **0,26 s** | **23,2 MB** | **0,6 %** | **18,7 MB** |
| WinForms dibujado, v2 (botones, gráficas, arcos que se deslizan) | 0,36 s | 25 MB | 1,2 % | 20 MB |
| WPF, ventana vacía | 0,7 s | 90 MB | 0 % | 93 MB |
| WPF, Inicio completo | 16 s* | 179 MB | 4,2 % | 163 MB |
| WPF, Inicio sin GPU | 16 s* | 58 MB | 8,7 % | 56 MB |

\* Los 16 s solo salen con animaciones (con o sin GPU). La maquetación termina a los 0,6 s, así que casi seguro es un fallo de medida (las animaciones arrancan antes del primer pintado y retrasan `ContentRendered`). No cambia la conclusión.

**Conclusión:** WPF cuesta en este portátil unos 90 MB solo por existir (5 veces Coolant entero) y rompe el objetivo de menos de 50 MB. Las fuentes no son el problema (con Segoe UI sale igual). Se siguió en WinForms dibujando a mano medidores, gota y turbinas (modo `winforms-dibujo`): +6,4 MB abierta, +1,2 MB cerrada, mismo arranque y 0,6 % de CPU con las turbinas a 30 fps. **Camino elegido: WinForms + GDI+.** JP vio la v2 en pantalla y le parece bien (casi igual que la WPF). Si hiciera falta más calidad, plan C: SkiaSharp.
