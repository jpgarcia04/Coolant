# Estado de Coolant

Última actualización: 2026-12-04.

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


1. Convivencia con NitroSense a más largo plazo: ¿pisa el perfil al cambiar de enchufe a batería, al despertar o al abrir su ventana?
2. Probar `SetGamingFanTable`/`GetGamingFanTable` (curvas) solo leyendo primero.
3. Ventiladores: decidir el diseño de curvas propias en la app (temperatura → %), con vuelta a auto si la app se cierra o falla.
4. Investigar la recepción del evento de la tecla Nitro en Windows.
5. Empezar el esqueleto de la app en C# (solo lectura de sensores) en paralelo.

## Decisiones

- Stack: C# / .NET (revisable).
- Solo lectura por defecto; ninguna escritura sin OK explícito de JP y reversión probada; nunca EC ni BIOS. NitroSense se queda instalado.
- Sin plazos.
- Licencia: **pendiente**. GPL-3.0 solo si reutilizamos código GPL.

## Preguntas abiertas

- ¿Los métodos de `root\WMI` exigen administrador en este portátil? Si sí, ¿tarea programada elevada al iniciar sesión, como G-Helper?
- ¿El límite de batería sobrevive a un reinicio?
