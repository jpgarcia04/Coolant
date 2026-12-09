# Contribuir a Coolant

<p><b>Español</b> · <a href="#english">English</a></p>

Gracias por echar una mano. Coolant controla los ventiladores de portátiles reales, así que aquí la seguridad va antes que las funciones nuevas.

## Lo más útil ahora mismo: probar en otros modelos

Coolant solo se ha probado a fondo en el **Acer Nitro V15 ANV15-51**. Si tienes otro Acer con NitroSense:

1. Corre los scripts de **solo lectura** de [`scripts/probe/`](scripts/probe/README.md) (`01`, `03` y `05`). No cambian nada del hardware.
2. Abre un [informe de compatibilidad](https://github.com/jpgarcia04/coolant/issues/new?template=compatibilidad.yml) con el modelo exacto, la versión de BIOS y lo que devuelven los scripts.
3. Si quieres ir más allá, usa Coolant con normalidad: sensores, perfiles y límite de carga se adaptan a lo que anuncia el firmware. El modo Manual y las curvas están bloqueados en modelos no probados hasta que los actives tú, porque en otros modelos los identificadores de ventilador pueden ser otros.

Para que un modelo pase a la lista de probados (`src/Coolant/Hardware/ModelSupport.cs`) hace falta probar el control manual con [`scripts/escritura/06-probar-ventiladores.ps1`](scripts/escritura/06-probar-ventiladores.ps1), que prueba primero la vuelta a automático y vuelve siempre a automático al terminar.

## Reglas de seguridad (innegociables)

Valen para cualquier cambio, lo haga una persona o una IA. Están completas en [AGENTS.md](AGENTS.md).

- **Solo las funciones WMI de Acer** que usan NitroSense o Acer Care Center. Nunca escribir directamente en el EC (puertos de E/S, WinRing0, RW-Everything, drivers de acceso a memoria) ni tocar la BIOS o el firmware.
- **Primero solo lectura.** Una escritura nueva (cualquier `Set*`) necesita antes un script de prueba con su vuelta atrás probada, y entra en la lista blanca de `AcerWmi.Set`.
- **Automático siempre a mano.** Todo lo que pone los ventiladores en manual pasa por `FanGuard`: límites de temperatura, vuelta a automático al salir, suspender o fallar, y el vigilante en otro proceso.
- **Nada de consultas "por si acaso".** Cada consulta WMI la ejecuta el controlador del portátil; muchas se notan como tirones. `coolant.log` guarda cada 5 minutos un resumen de consultas: un cambio que consulte el firmware tiene que mostrar ahí que no sube la carga sin motivo.
- **Ligera de verdad.** Un cambio no puede subir la RAM más de ~3 MB ni empeorar el arranque sin una buena razón.

## Compilar y probar

Necesitas Windows y el [SDK de .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0). `Coolant.sln` abre la app y las pruebas en Visual Studio o Rider.

```powershell
dotnet run --project src\Coolant -c Release     # PowerShell como administrador

# Pruebas sin hardware (las mismas que corre GitHub Actions en cada PR)
dotnet run --project tests\ProfileAdvisor.Tests
dotnet run --project tests\FanEditor.Tests
dotnet run --project tests\BlackBox.Tests
dotnet run --project tests\FanCurve.Tests
```

La lógica que decide sobre los ventiladores (curva, límites de temperatura, detector de EC colgado) está separada del hardware para poder probarla así. Si tocas esa lógica, añade pruebas.

## Pull requests

- Un tema por PR, con una descripción de qué cambia y **cómo lo has probado**: sin hardware, o en qué modelo y con qué pasos.
- Si el cambio añade consultas o escrituras al firmware, dilo en la descripción y explica cómo se vuelve atrás.
- El CI tiene que pasar: compila el instalador y corre las pruebas.
- La interfaz está en español, y los comentarios del código también (explican el porqué, no el qué). Identificadores en inglés.

## Fallos de seguridad

No abras un issue público: sigue [SECURITY.md](SECURITY.md).

---

<a id="english"></a>

## English

Thanks for helping. Coolant drives the fans of real laptops, so safety comes before new features.

- **Most useful right now: test on other Acer models.** Run the read-only scripts in [`scripts/probe/`](scripts/probe/README.md) (`01`, `03`, `05`) and open a [compatibility report](https://github.com/jpgarcia04/coolant/issues/new?template=compatibilidad.yml) with your exact model, BIOS version and the script output. On untested models, Manual mode and curves stay locked until you enable them yourself.
- **Safety rules (non-negotiable, full list in [AGENTS.md](AGENTS.md)):** only Acer's WMI functions, never direct EC access, BIOS or firmware; any new write needs a test script with a proven way back first; anything that sets the fans to manual goes through `FanGuard`; no polling "just in case"; keep it light (no more than ~3 MB of extra RAM, no slower startup).
- **Build and test:** Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). `Coolant.sln` opens everything; the hardware-free tests run with `dotnet run --project tests\<name>.Tests`.
- **Pull requests:** one topic each, say how you tested it (no hardware, or which model and steps), and mention any new firmware reads or writes. The UI and code comments are in Spanish; identifiers in English.
- **Security issues:** don't open a public issue, see [SECURITY.md](SECURITY.md).
