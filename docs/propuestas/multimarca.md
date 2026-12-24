# Propuesta: Coolant multimarca, empezando por Lenovo

Fecha: 2026-12-24. Solo plan y sondeo: **la app no cambia todavía**. Lo pidió JP para el portátil gaming Lenovo de un amigo. El modelo aún no se sabe.

## Resumen

- **Se puede, en el mismo repo y con un solo `.exe`** que mira la marca al arrancar. No hacen falta versiones separadas: serían dos instaladores y dos juegos de pruebas para ahorrar unos KB.
- **La interfaz se aprovecha casi entera.** Lo que solo sirve para Acer son 4 archivos (`AcerWmi`, `BatteryWmi`, `NitroKeyHook`, `ModelSupport`): unas 530 líneas de 7 200. El trabajo está en separar lo que hoy los usa directamente (`FanGuard`, `FanWatchdog`, `TrayContext`, `Program`, `MainForm`).
- **Temperaturas, RPM y modos: viable** en la gama gaming (Legion, LOQ, IdeaPad Gaming). Están documentados en el kernel Linux.
- **Ventiladores: depende del modelo**, y funcionan de otra manera que en Acer. Es lo que decide el sondeo.
- **Ya existe una alternativa hecha:** [Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit) (GPL-3.0, activo). Dice cubrir de la 6.ª a la 11.ª generación, con curvas desde la 7.ª. Si el amigo necesita una solución ya, que la pruebe primero. Coolant para Lenovo tiene sentido como proyecto propio, no porque no haya nada.

## Qué se sabe de Lenovo

| Función | Interfaz WMI (`root\WMI`) | Estado |
|---|---|---|
| Modo (Silencioso 1, Equilibrado 2, Rendimiento 3, Extremo 0xE0, Personalizado 0xFF) | `LENOVO_GAMEZONE_DATA`: `Get/SetSmartFanMode` | Documentado [1][2] |
| Temperatura de CPU y GPU | `LENOVO_GAMEZONE_DATA`: `GetCPUTemp`, `GetGPUTemp` | Documentado [1] |
| RPM | `LENOVO_OTHER_METHOD.GetFeatureValue(0x0403000N)`, si `LENOVO_CAPABILITY_DATA_00` lo anuncia [3]. En algún modelo anterior solo va `LENOVO_FAN_METHOD.Fan_GetCurrentFanSpeed` [4] | Depende del modelo |
| Curva de ventiladores | `LENOVO_FAN_METHOD.Fan_Set_Table`: 10 puntos | Depende del modelo |
| Límite de batería | Modo conservación. En muchos modelos va por el dispositivo ACPI `VPC2004`, no por WMI [5]; en otros, por `GetFeatureValue(0x03010001)` [3] | Sin aclarar en Windows |
| Tecla Fn+Q | La atiende el firmware y avisa con un evento | Coolant solo tendría que refrescar el modo |

Avisos sobre los ventiladores, de casos concretos de otros proyectos:

- **La curva la guarda y la aplica el firmware.** En Acer la calcula Coolant cada 2 s y necesita un vigilante. En Lenovo se escribiría una tabla una vez.
- En un Legion Pro 5 16IRX8, la tabla solo tiene efecto en modo Personalizado, los valores son **niveles de 0 a 10, no porcentajes**, las temperaturas de cada punto no se pueden cambiar y la tabla sigue puesta hasta que se escribe otra [6].
- En un Legion Go, los 10 valores se envían sin escalar y dejan de tener efecto por encima de 115 [7]. Mismo método, otra escala: **no se puede dar por hecha la de otro modelo.**
- En un Legion 5 15ACH6A, `Fan_Set_Table` existe pero **no hace nada** [8]. Que el método aparezca no basta.
- El nombre de un método no dice si es de lectura: `IsRestoreOCValue` recibe una entrada descrita como «Clean this flag» [1].

## Cómo separar la marca

```
Program ── HardwareFactory (marca del registro, sin tocar el firmware)
              ├─ Acer   → AcerHardware   (AcerWmi + BatteryWmi, tal cual)
              ├─ Lenovo → LenovoHardware
              └─ otra   → aviso claro y salir
TrayContext / MainForm / FanGuard ── solo conocen ILaptopHardware
```

`ILaptopHardware` ofrece lo que hoy usa la app (lectura ligera, lectura completa, perfil, ventiladores en automático) y unas **capacidades** que la interfaz consulta en vez de preguntar por la marca:

- **Perfiles** que hay y cómo se llaman.
- **Ventiladores:** `Ninguno`, `PorcentajeDirecto` (Acer: Manual, curva de Coolant y vigilante) o `TablaDelFirmware` (Lenovo).
- **Límites de temperatura** de protección.
- **Batería:** si hay límite y de cuánto (80 % en Acer; en Lenovo, conservación al 60-80 % según el modelo [5]).
- **App del fabricante** ante la que apartarse: NitroSense, o Vantage y Legion Space.

Cuatro cosas que saldrían mal si solo se cambiara una clase por otra:

1. **Los números de perfil no coinciden.** `PerformanceProfile` usa los valores de Acer (1 = Equilibrado, 4 = Rendimiento) y en Lenovo 1 es Silencioso. El enum queda como identificador interno, sin cambiar sus valores porque la caja negra ya los guarda, y cada marca traduce.
2. **Los límites 90/85 °C de `FanGuard` son del ANV15-51.** Con otra CPU pueden saltar todo el rato o llegar tarde.
3. **`EcHangDetector` está ajustado con los cuelgues del ANV15-51.** En Lenovo empieza apagado.
4. **`FanWatchdog` abre `AcerWmi` por su cuenta** en otro proceso: también tiene que pasar por la fábrica.

## Etapas

1. **Sondeo (este PR).** El amigo corre [`scripts/probe/lenovo`](../../scripts/probe/lenovo/README.md), de solo lectura, y manda el .zip.
2. **Separar Acer sin cambiar nada visible.** Después de cerrar la 1.4.0. Se prueba en el portátil de JP: tiene que ir igual, con las mismas consultas en `coolant.log`, RAM y arranque.
3. **Lenovo, solo lectura.** Temperaturas, RPM y modo. Todo lo demás, oculto.
4. **Cambiar de modo.** Primera escritura: script aparte que guarda el modo actual, lo cambia y lo restaura.
5. **Ventiladores y batería**, solo si el sondeo y una prueba con reversión lo permiten en ese modelo.

Las etapas 4 y 5 necesitan el OK de JP **y el del amigo**, con el portátil delante: el riesgo es suyo. La regla 4 de AGENTS.md («solo las interfaces WMI que usa NitroSense») tendrá que nombrar también las de Lenovo; se cambia en la etapa 3.

## Qué falta

- Modelo exacto y .zip del sondeo.
- Qué dos programas usa. En Lenovo podrían ser Vantage y Legion Space, pero es una suposición: el sondeo los apunta con su RAM.
- Si es un Lenovo que no es de la gama gaming, casi todo lo de arriba puede no existir.

## Licencia

Coolant es MIT. Lenovo Legion Toolkit y los drivers del kernel son GPL: se consultan los datos (nombres, identificadores, comportamiento), **no se copia código**.

## Fuentes

1. [Kernel Linux: lenovo-wmi-gamezone](https://docs.kernel.org/wmi/devices/lenovo-wmi-gamezone.html)
2. Valores de los modos: [`wmi-helpers.h`](https://github.com/torvalds/linux/blob/master/drivers/platform/x86/lenovo/wmi-helpers.h)
3. [Kernel Linux: lenovo-wmi-other](https://docs.kernel.org/wmi/devices/lenovo-wmi-other.html) e identificadores en [`wmi-other.c`](https://github.com/torvalds/linux/blob/master/drivers/platform/x86/lenovo/wmi-other.c)
4. [Legion R9000K 2021H, 82N6](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit-Plugins/issues/5)
5. [`ideapad-laptop.c`](https://github.com/torvalds/linux/blob/master/drivers/platform/x86/lenovo/ideapad-laptop.c)
6. [Legion Pro 5 16IRX8, 82WK](https://github.com/johnfanv2/LenovoLegionLinux/issues/564)
7. [Parche del kernel para Legion Go](https://ratatoskr.run/platform-driver-x86/2026/08/17447214/t) (propuesta en revisión)
8. [Legion 5 15ACH6A, 82NW](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit/issues/529)
