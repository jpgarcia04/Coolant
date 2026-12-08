# Diseño de la interfaz

Estado: **propuesta, pendiente del OK de JP**. La app de producción (`src/Coolant`, WinForms) no se ha tocado.

Maqueta interactiva: [`design/prototipo/index.html`](../design/prototipo/index.html). Se abre con doble clic en cualquier navegador; los datos son simulados (abajo hay controles para simular carga, cambiar el acento y repetir la animación de arranque).

## Idea

Coolant es una app de refrigeración, así que el color es información: **el acento de toda la interfaz sigue a la temperatura**. En reposo es azul hielo (`#4FD8EB`), sube a ámbar (`#FFB547`) hacia 64 °C y llega a rojo brasa (`#FF5A36`) a partir de 86 °C. Sin abrir ningún número se sabe si el portátil está frío o caliente. Para quien prefiera un color fijo, hay un acento "Ámbar" en Ajustes.

Es lo que lo separa de NitroSense (naranja fijo, fondo fotográfico, marcos biselados): aquí el fondo son **isotermas** (líneas de temperatura como un mapa de calor), el logo es una **gota con una turbina** y los medidores son de instrumento, no de videojuego.

## Piezas

- **Logo**: gota de refrigerante con una turbina de cinco álabes dentro. Se usa en la barra de título, en Ajustes y en la tecla NitroSense.
- **Animación de arranque** (unos 3 s): el anillo térmico se dibuja, aparece el contorno de la gota, la turbina arranca a tope y se frena como un ventilador real, el refrigerante llena la gota, se escribe "coolant" y el logo vuela a la barra de título. Configurable: siempre, solo al iniciar Windows o nunca. Desactivada si Windows tiene reducidas las animaciones.
- **Momento Nitro**: al pasar a Rendimiento, una onda sale del núcleo y la turbina del título da un giro.
- **Inicio** (v2, tras el primer comentario de JP): **CPU y GPU con el mismo protagonismo**, dos medidores gemelos. En cada uno: anillo exterior = temperatura (con su límite de protección, 90 °C la CPU y 85 °C la GPU), anillo interior = **porcentaje de uso**, la temperatura grande en el centro, las RPM de su ventilador abajo y una turbina detrás que gira según esas RPM. En medio, **la gota de Coolant** con su turbina, que se llena según el **porcentaje de RAM** usada (con los GB debajo). Debajo, cuatro módulos: perfil, ventiladores, batería y protección.
- **Ventiladores**: dos turbinas que giran a velocidad proporcional a sus RPM, modo Automático / Manual / Curva, y **editor de curvas arrastrable** (CPU y GPU por separado, con los preajustes reales de `FanCurve.cs`, la zona de vuelta a automático marcada y el punto de trabajo en vivo).
- **Modos**: los cuatro perfiles del firmware con iconos propios (un medidor con la aguja más o menos a la derecha), el modo juego como "Próximamente" y la tecla NitroSense.
- **Batería**: 80/100 con el atajo, una batería grande con la marca del límite y un hueco para la salud de la batería (datos de Windows, aún por leer).
- **Ajustes**: inicio con Windows, tecla NitroSense, animación, acento, atajo y "acerca de" con la RAM y el tiempo de arranque.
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

## Cómo llevarlo a la app (por decidir con JP)

WinForms dibuja con GDI+, que no está acelerado por GPU: animaciones a 60 fps, degradados y antialiasing fino cuestan CPU y se ven peor. Para este diseño la opción natural es **WPF** (mismo C# y .NET 8, gráficos vectoriales acelerados, animaciones integradas). El núcleo de hardware (`Hardware/`, `Platform/`) no cambia; solo se sustituye `MainForm`.

Reglas para que no rompa los objetivos de la visión (menos de 50 MB, nada de tirones):

- La ventana se **destruye al cerrarla** a la bandeja, no se oculta; así la RAM vuelve a la de ahora con la ventana cerrada.
- Con la ventana cerrada o minimizada, **ninguna animación corre**.
- El uso de CPU, el de GPU y la RAM **no salen del firmware de Acer**, sino de Windows (contadores de rendimiento, `GlobalMemoryStatusEx`), así que no cargan el controlador embebido. El uso de GPU por contadores de Windows ("GPU Engine") puede ser caro de leer: hay que medirlo, y si pesa, usar NVML de NVIDIA.
- La interfaz **no añade consultas WMI**: pinta lo que ya lee `ReadFull`/`ReadLight`. Las turbinas giran con las RPM de la última lectura, interpoladas.
- Medir RAM y arranque con la ventana WPF antes de darla por buena (hoy: 13 MB privados, 1,1 s). Para eso está el **banco de pruebas** `tools/banco-ui/` (`medir.ps1`): la pantalla de Inicio en WPF con datos simulados frente a una ventana WinForms como la actual, sin tocar el hardware. Mide arranque, RAM y CPU con la ventana abierta, y RAM con la ventana cerrada.
- Ojo: al cerrar la ventana, la memoria de la ventana se libera, pero las librerías de WPF ya cargadas se quedan hasta salir de Coolant. Con la ventana cerrada no vuelve del todo a lo de ahora; el banco lo mide.
- WPF no funciona con `InvariantGlobalization` (lo usa Coolant hoy): pasar a WPF obliga a quitarlo, y eso también cuesta algo de RAM. El banco lo quita en los dos modos para comparar igual.
- Plan B si WPF sale caro: seguir en WinForms y dibujar los medidores con SkiaSharp (acelerado por GPU).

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
