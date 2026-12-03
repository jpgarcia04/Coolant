# Estado de Coolant

Última actualización: 2026-12-03.

## Hecho

- Investigación de la interfaz WMI de Acer y de qué funciona en el ANV15-51: [viabilidad.md](viabilidad.md). Conclusión: viable. Sensores y perfiles (4, sin Turbo) por el GUID gaming; batería 80 % por `BatteryControl`; control de ventiladores plausible (el kernel Linux lo activa para este modelo).
- Reglas de trabajo y seguridad: [AGENTS.md](../AGENTS.md). Visión: [vision.md](vision.md).
- Scripts de solo lectura en `scripts/probe/`: sondeo de clases WMI (01), medición de NitroSense (02) y lectura de sensores/perfil/ventiladores/batería solo con métodos `Get*` (03).

## Pendiente

1. JP corre los scripts 01, 02 y 03 en su portátil y devuelve los archivos de `Escritorio\coolant-probe` (ver `scripts/probe/README.md`).
2. Con esos datos: confirmar el nombre de las clases, el formato de los parámetros y si la temperatura de la GPU sale por WMI o hace falta NVML.
3. Primera escritura, con el OK de JP: cambiar el perfil una vez y volver al anterior (`SetGamingMiscSetting` índice `0x0B`).
4. Comprobar si el servicio de NitroSense pisa el perfil que pongamos (NitroSense cerrado, servicios activos).
5. Ventiladores: primero probar la vuelta a automático, luego una velocidad manual, siempre con el OK de JP.
6. Investigar la recepción del evento de la tecla Nitro en Windows.

## Decisiones

- Stack: C# / .NET (revisable).
- Solo lectura por defecto; ninguna escritura sin OK explícito de JP y reversión probada; nunca EC ni BIOS. NitroSense se queda instalado.
- Sin plazos.
- Licencia: **pendiente**. GPL-3.0 solo si reutilizamos código GPL.

## Preguntas abiertas

- ¿Los métodos de `root\WMI` exigen administrador en este portátil? Si sí, ¿tarea programada elevada al iniciar sesión, como G-Helper?
- ¿El límite de batería sobrevive a un reinicio?
