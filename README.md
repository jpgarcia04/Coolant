<p align="center">
  <img src="docs/img/logo.png" width="96" alt="Logo de Coolant: una gota con una turbina">
</p>

<h1 align="center">Coolant</h1>

<p align="center">
  <b>Control de ventiladores, perfiles y batería para portátiles Acer Nitro.</b><br>
  Una alternativa ligera a NitroSense: abre en medio segundo y ocupa unos 40 MB.
</p>

<p align="center">
  <a href="https://github.com/jpgarcia04/coolant/releases/latest"><img alt="Descargar" src="https://img.shields.io/github/v/release/jpgarcia04/coolant?label=descargar&color=4FD8EB"></a>
  <img alt="Windows 10/11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0F1216">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4">
  <img alt="Probado en Acer Nitro V15 ANV15-51" src="https://img.shields.io/badge/probado%20en-ANV15--51-FFB547">
  <a href="LICENSE"><img alt="Licencia MIT" src="https://img.shields.io/badge/licencia-MIT-4FD8EB"></a>
</p>

<p align="center"><b>Español</b> · <a href="README.en.md">English</a></p>

<p align="center">
  <img src="docs/img/inicio.png" width="860" alt="Pantalla de Inicio de Coolant: temperatura y uso de CPU y GPU, RPM de los ventiladores y RAM">
</p>

---

## Por qué

NitroSense hace su trabajo, pero tarda en abrir, a veces se queda colgado y pesa mucho. Medido en un Nitro V15 ANV15-51:

| | NitroSense | Coolant |
| --- | --- | --- |
| Hasta ver la ventana | ~1,8 s | **~0,45 s** |
| RAM privada con la ventana abierta | ~612 MB (4 procesos) | **~40 MB** (1 proceso) |
| En segundo plano | 17 servicios de Acer, ~220 MB | Un icono en la bandeja |

Coolant habla con el portátil por **las mismas funciones WMI de Acer que usa NitroSense**. No instala drivers ni servicios, no toca el EC y no toca la BIOS.

> Los servicios de Acer siguen instalados y corriendo: Coolant no los quita ni los necesita. Los ~220 MB de la tabla son de Acer, no de Coolant.

## Qué hace

- **Temperaturas y uso en tiempo real.** CPU y GPU con el mismo protagonismo: temperatura, % de uso (calculado igual que el Administrador de tareas), RPM de cada ventilador y RAM del sistema. Si la GPU NVIDIA está apagada (Optimus), lo dice ("Reposo") en vez de despertarla.
- **Perfiles de rendimiento.** Eco, Silencioso, Equilibrado y Rendimiento: solo los que anuncia el firmware de tu modelo.
- **Ventiladores en Automático, Manual o Curva.**
  - Manual: velocidad fija del 30 al 100 %.
  - Curva: cada ventilador sigue su propia temperatura (CPU y GPU por separado). Tres preajustes (Silenciosa, Equilibrada, Agresiva) y un **editor arrastrable** para crear la tuya, con el punto de trabajo en vivo.
  - **Protección siempre activa:** en Manual o con curva, si la CPU llega a 90 °C o la GPU a 85 °C, los ventiladores suben al 100 % hasta que bajen 10 °C; si Coolant deja de poder leer las temperaturas, el firmware vuelve a tomar el control. Al salir, al cerrar sesión o al suspender, los ventiladores vuelven a automático.
- **Vigilante.** Mientras los ventiladores están en manual o con curva, un proceso aparte vigila a Coolant. Si Coolant se cierra de golpe o deja de responder, en unos 15 s devuelve los ventiladores a automático.
- **Límite de carga 80 % / 100 %.** Un clic, o el atajo global **Ctrl+Alt+Mayús+B**, para alternar entre cuidar la batería en casa y cargarla entera antes de salir.
- **Tecla NitroSense.** Opcional: la tecla dedicada del teclado abre Coolant en lugar de NitroSense. Al desactivarlo, vuelve a abrir NitroSense.
- **Sugerencias de perfil, sin cambiar nada solo.** Una línea discreta en la ventana: "llevas 5 minutos en Rendimiento casi sin carga, ¿Equilibrado?", o la regla que tú pongas para un juego. Tú decides si aplicarla. Coolant **nunca cambia el perfil por su cuenta**.
- **Detector de EC colgado.** Si el controlador del portátil empieza a dar datos imposibles (CPU a 25 °C con carga, ventiladores parados con la CPU caliente), Coolant avisa y te dice qué hacer. Ver [Problemas conocidos](#problemas-conocidos).
- **Historial (caja negra).** Guarda las últimas 48 h de temperaturas, uso y modo de los ventiladores en un archivo fijo de ~270 KB, sin consultas extra al firmware. La pestaña Historial lo enseña en gráficas y lo exporta a CSV: sirve para ver qué pasó cuando algo fue raro.
- **Procesos.** Las apps que más consumen, con las mismas cifras que el Administrador de tareas (CPU, memoria y GPU), agrupadas por app ("Claude (13)") y sin los procesos de Windows ni los servicios. Solo lee mientras están a la vista: en su pestaña o, con la ventana alta, en la tarjeta «Apps» del Inicio.
- **Iniciar con Windows** en la bandeja, sin aviso de UAC en cada arranque.
- **La gota de la bandeja cambia de color** (ámbar, naranja, rojo) cuando la CPU o la GPU se calientan con la ventana cerrada, sin consultas extra al firmware. En Windows 11, arrastra el icono a la barra de tareas para tenerlo siempre a la vista.
- **Ligero de verdad.** Con la ventana cerrada solo lee lo imprescindible, y se queda quieto al suspender, con la pantalla apagada o mientras NitroSense está abierto.

<p align="center">
  <img src="docs/img/ventiladores.png" width="860" alt="Pestaña Ventiladores con el editor de curvas arrastrable">
</p>

## Modelos compatibles

| Modelo | Estado |
| --- | --- |
| **Acer Nitro V15 ANV15-51** (i5-13420H, RTX 4050) | ✅ Probado a fondo: sensores, perfiles, ventiladores, batería y tecla NitroSense |
| Otros Nitro / Predator | ❓ Sin probar |

Otros Acer con NitroSense usan la misma interfaz WMI (`AcerGamingFunction`), así que **es posible** que funcione, pero no está comprobado. Coolant solo muestra los perfiles que el firmware dice tener, y en un modelo no probado **el modo Manual y las curvas están bloqueados** hasta que los actives tú (lo pregunta la primera vez): usan los identificadores de ventilador del ANV15-51, que en otros modelos pueden ser otros. Si lo pruebas en otro modelo, abre un [informe de compatibilidad](https://github.com/jpgarcia04/coolant/issues/new?template=compatibilidad.yml): es la mejor forma de ampliar esta lista. Cómo hacerlo, en [CONTRIBUTING.md](CONTRIBUTING.md).

## Instalación

1. Descarga **`Coolant-Setup.exe`** de la [última versión](https://github.com/jpgarcia04/coolant/releases/latest).
2. Ejecútalo. Windows pedirá permiso de administrador: Coolant lo necesita para hablar con el firmware, igual que NitroSense.
3. El instalador lo deja en `C:\Program Files\Coolant`, con acceso directo en el menú Inicio (y en el escritorio, si lo marcas). La casilla **Iniciar Coolant con Windows** viene marcada: arranca en la bandeja, sin aviso de UAC. Al iniciar sesión espera 3 minutos antes de hablar con el firmware (ver [Problemas conocidos](#problemas-conocidos)); mientras, el icono muestra la cuenta atrás.
4. El icono de la gota aparece junto al reloj. En **Ajustes** (el icono de la derecha de la ventana, o *Ajustes…* en el menú del icono) puedes activar **Tecla NitroSense abre Coolant** y el resto de opciones. En *Acerca de* están la versión y los enlaces para informar de un problema.

**El instalador todavía no está firmado**, así que Windows SmartScreen puede avisar de "editor desconocido". Cada versión publica el SHA-256 de `Coolant-Setup.exe` para que compruebes que es el original: `Get-FileHash .\Coolant-Setup.exe` tiene que dar el mismo valor (más en [SECURITY.md](SECURITY.md)).

**Requisitos:** Windows 10 u 11 de 64 bits (probado en Windows 11) y un portátil Acer con NitroSense (ver [Modelos compatibles](#modelos-compatibles)). No hace falta instalar .NET: el instalador lo lleva dentro.

**Actualizar o desinstalar:** ejecuta el instalador nuevo encima, o desinstala desde *Configuración > Aplicaciones*. En los dos casos Coolant se cierra limpio y deja los ventiladores en automático. Tus ajustes se quedan en `%LOCALAPPDATA%\Coolant\` (`settings.json`, `curvas.json`, `perfiles-por-app.json`, el historial `historial.bin` y el registro `coolant.log`, con su copia anterior `coolant.old.log`); borra esa carpeta a mano si no los quieres.

**No hace falta desinstalar NitroSense.** Pueden convivir: los servicios de Acer no pisan el perfil, el límite de batería ni los ventiladores que pone Coolant. Si abres la ventana de NitroSense, Coolant deja los ventiladores en automático y se aparta hasta que la cierres.

## Seguridad

Coolant controla los ventiladores de un portátil real. Por eso se ha hecho con reglas estrictas, y conviene que las conozcas:

- **Solo usa las funciones WMI de Acer**, las mismas que NitroSense. Nunca escribe directamente en el controlador embebido (EC), no usa drivers de acceso a memoria ni puertos (WinRing0, RW-Everything...) y **no toca la BIOS ni el firmware**.
- **Cada función que escribe se probó primero con su vuelta atrás.** Para los ventiladores, la vuelta atrás es el modo automático del firmware, y está detrás de todo: límites de temperatura, salida, suspensión y el vigilante.
- **Al arrancar, siempre automático.** Coolant no reaplica un modo manual o una curva al encender ni al despertar, y si al abrirse encuentra los ventiladores en manual, los devuelve a automático.
- Aun así, **úsalo bajo tu propia responsabilidad**. Es un proyecto personal, no está afiliado a Acer ni respaldado por Acer, y solo se ha probado en un modelo.
- ¿Has encontrado un fallo de seguridad? Avisa en privado, como explica [SECURITY.md](SECURITY.md).

## Problemas conocidos

**El EC a veces se cuelga después de reiniciar.** En el ANV15-51 se ha visto dos veces que, justo después de un *Reiniciar* de Windows, el controlador del portátil da lecturas congeladas: la CPU marca ~25 °C con carga y los ventiladores 0 RPM. **Pasa también en NitroSense**, y la primera vez Coolant ni siquiera estaba abierto. La causa está en investigación.

- **Qué hacer:** guarda lo que tengas abierto y haz un **Apagar** completo (no *Reiniciar*). Al volver a encender, todo vuelve a la normalidad. Mientras tanto la CPU se protege sola (baja frecuencia a 100 °C y, si hace falta, se apaga).
- Coolant lo detecta y avisa, y con *Iniciar con Windows* espera 3 minutos tras iniciar sesión antes de hablar con el firmware, para no coincidir con los servicios de Acer en el arranque.
- No hay indicios de daño permanente.

## Compilar desde el código

Necesitas el [SDK de .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) en Windows. `Coolant.sln` abre la app y las pruebas en Visual Studio o Rider.

```powershell
git clone https://github.com/jpgarcia04/coolant
cd coolant

# Ejecutar (PowerShell como administrador)
dotnet run --project src\Coolant -c Release

# Publicar en Program Files (PowerShell como administrador)
dotnet publish src\Coolant -c Release -o "C:\Program Files\Coolant"
```

Para generar el instalador hace falta además [Inno Setup 6](https://jrsoftware.org/isinfo.php):

```powershell
dotnet publish src\Coolant -c Release -r win-x64 --self-contained true -o publish
& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\coolant.iss   # → installer\Output\Coolant-Setup.exe
```

GitHub Actions corre las pruebas y compila el instalador (`.github/workflows/instalador.yml`) en cada PR y en cada push a `main`. Al subir una etiqueta `v*`, lo publica en Releases con su SHA-256 y las notas de [CHANGELOG.md](CHANGELOG.md).

Si publicas a mano, instálalo en `C:\Program Files` si vas a usar *Iniciar con Windows*: la tarea de inicio se ejecuta con permisos de administrador, y una carpeta que cualquier programa puede escribir (Documentos, `bin\`) permitiría sustituir el `.exe`.

Pruebas sin hardware (curvas y límites de temperatura, editor de curvas y detector de EC, sugerencias de perfil, caja negra, protección de ventiladores y agrupación de apps):

```powershell
dotnet run --project tests\FanCurve.Tests
dotnet run --project tests\FanEditor.Tests
dotnet run --project tests\ProfileAdvisor.Tests
dotnet run --project tests\BlackBox.Tests
dotnet run --project tests\FanGuard.Tests
dotnet run --project tests\AppGroups.Tests
```

### Cómo está hecho

- C# / .NET 10 con WinForms, y la interfaz **dibujada a mano con GDI+**: WPF ocupaba ~180 MB solo con la pantalla de Inicio; así se queda en ~40 MB. Detalles en [docs/diseno.md](docs/diseno.md).
- `src/Coolant/Hardware/`: todo lo que habla con el firmware por WMI (perfiles, ventiladores, batería, curvas, vigilante, detector de EC).
- `src/Coolant/Platform/`: Windows (atajo global, tecla NitroSense, tarea de inicio, uso de CPU/GPU/RAM, suspensión).
- `src/Coolant/History/`: la caja negra (historial de 48 h).
- `scripts/probe/`: scripts de PowerShell de **solo lectura** para investigar la interfaz WMI en tu portátil. Los que escriben están aparte, en `scripts/escritura/`, cada uno con su vuelta atrás.
- Qué se sabe de la interfaz WMI de Acer y de dónde sale: [docs/viabilidad.md](docs/viabilidad.md). Cómo se calcularon las curvas: [docs/curvas.md](docs/curvas.md).

## Contribuir

Lo más útil ahora mismo son **pruebas en otros modelos de Acer**. Cómo hacerlas, las reglas de seguridad (valen para todo el mundo) y cómo compilar y probar están en [CONTRIBUTING.md](CONTRIBUTING.md). Los fallos de seguridad se avisan en privado: [SECURITY.md](SECURITY.md). Qué cambia en cada versión: [CHANGELOG.md](CHANGELOG.md). El diario de desarrollo, con cada decisión y medición, está en [docs/estado.md](docs/estado.md).

## Agradecimientos

- [G-Helper](https://github.com/seerge/g-helper), la referencia de app ligera para portátiles ASUS. Coolant sigue su idea para Acer (no reutiliza su código).
- El driver [`acer-wmi`](https://github.com/torvalds/linux/blob/master/drivers/platform/x86/acer-wmi.c) del kernel Linux y [Linuwu Sense](https://github.com/PXDiv/Div-Linuwu-Sense), por documentar la interfaz WMI de Acer.
- Fuentes [Manrope](https://github.com/sharanda/manrope) y [Unbounded](https://github.com/googlefonts/unbounded), con licencia SIL Open Font License.

Coolant no está afiliado a Acer. Acer, Nitro, Predator y NitroSense son marcas de Acer Inc.

## Licencia

[MIT](LICENSE). Puedes usar, modificar y redistribuir Coolant libremente manteniendo el aviso de copyright. Se entrega tal cual, sin garantía de ningún tipo.

Las fuentes Manrope y Unbounded que van con la app tienen su propia licencia (SIL Open Font License, en `src/Coolant/Assets/fonts/`).
