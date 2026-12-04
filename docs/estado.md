# Estado de Coolant

Última actualización: 2026-12-04.

## Hecho

- Investigación de la interfaz WMI de Acer y de qué funciona en el ANV15-51: [viabilidad.md](viabilidad.md). Conclusión: viable. Sensores y perfiles (4, sin Turbo) por el GUID gaming; batería 80 % por `BatteryControl`; control de ventiladores plausible (el kernel Linux lo activa para este modelo).
- Reglas de trabajo y seguridad: [AGENTS.md](../AGENTS.md). Visión: [vision.md](vision.md).
- Scripts de solo lectura en `scripts/probe/`: sondeo de clases WMI (01), medición de NitroSense (02) y lectura de sensores/perfil/ventiladores/batería solo con métodos `Get*` (03).

- 2026-12-04: sondeo 01 corrido en el portátil. Las clases `AcerGamingFunction` y `BatteryControl` existen con los métodos esperados. Resultados en viabilidad.md, sección 5.
- 2026-12-04: corregidos dos bugs del script 03 y uno del 02.
- 2026-12-04: scripts 02 y 03 corridos. Los 5 sensores (con la temperatura de la GPU) se leen por WMI; perfiles, modo de ventiladores y estado de batería también. NitroSense: 1,8 s hasta la ventana y unos 830 MB. Detalles en viabilidad.md, sección 6.
- Preparado `scripts/escritura/04-probar-perfil.ps1`: primera escritura (cambiar perfil y restaurarlo). Pendiente del OK de JP.

## Pendiente

1. Primera escritura, con el OK de JP: correr `scripts/escritura/04-probar-perfil.ps1 -Confirmo` (cambia a Equilibrado 30 s y restaura).
2. Comprobar si el servicio de NitroSense pisa el perfil que pongamos (NitroSense cerrado, servicios activos).
3. Ventiladores: primero probar la vuelta a automático, luego una velocidad manual, siempre con el OK de JP.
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
