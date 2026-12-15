# Curvas de ventilador: de dónde salen los valores

Última actualización: 2026-12-07.

Los preajustes del PR 3 (Silenciosa, Equilibrada, Agresiva) se inventaron como punto de partida. Este documento los fundamenta con datos públicos del hardware y de reviews de este mismo modelo, propone una **versión 2** (ya en `FanCurve.cs`) y explica cómo llegar a una **versión 3 medida en el portátil de JP**, que es la que vale de verdad.

Resumen:

- Los límites de Coolant (CPU 90 °C, GPU 85 °C) están bien elegidos. El de la CPU **se va a superar en ráfagas aunque los ventiladores vayan al 100 %**, porque así trabaja este procesador también con la curva de Acer. No es peligroso: FanGuard devuelve el control al firmware, que a esas temperaturas pone los ventiladores al máximo.
- Los preajustes v1 no eran disparatados. La v2 cambia sobre todo la parte baja: un tramo plano al 30 % para que los picos de temperatura de la CPU al abrir programas no aceleren los ventiladores.
- Ya medido (script 13): qué RPM da cada % y que el firmware no redondea. Falta medir qué curva usa Acer en Automático en cada perfil (script 12, solo lectura). El ruido absoluto no se pudo medir con el móvil; se usa la ley de los ventiladores con las RPM reales.

## 1. El hardware

### CPU: Intel Core i5-13420H

| Dato | Valor | Fuente |
|---|---|---|
| Núcleos | 4 P + 4 E, 12 hilos, hasta 4,6 GHz | Intel ARK |
| Potencia base / turbo máxima | 45 W / 115 W | Intel ARK |
| **TjMax** (temperatura a la que el propio chip empieza a bajar frecuencia) | **100 °C** | Intel ARK |
| Límites que pone Acer según el perfil (PL1 sostenido / PL2 ráfaga) | Silencioso 35/64 W, Equilibrado 45/115 W, Rendimiento 55/115 W | Notebookcheck (ANV15-51 RTX 4050) |

Comportamiento real en este chasis (LaptopMedia, ANV15-51 con el mismo i5-13420H y RTX 3050, perfil Rendimiento, curva de Acer, carga máxima de CPU):

| Momento | Potencia | Temperatura CPU |
|---|---|---|
| 2-10 s | 104 W | 96 °C |
| 15-30 s | 79 W | 97 °C |
| 10-15 min | 55 W | 87 °C |

Con los ventiladores a unos **7000 RPM, que es el máximo**. Es decir: con la curva de fábrica y los ventiladores a tope, la CPU pasa de 90 °C durante el primer medio minuto de carga fuerte. Intel lo considera normal: estar a la temperatura máxima con carga "no es necesariamente un motivo de preocupación" y el chip se protege solo bajando frecuencia y, en último caso, apagándose.

Otra cosa importante: la temperatura de la CPU **sube y baja de golpe** (10-20 °C en un segundo al abrir un programa), porque el turbo mete mucha potencia de repente. Si la curva reacciona a cada pico, el ventilador "bombea" (sube y baja sin parar), que es justo de lo que se quejan dueños de este modelo con la curva de Acer.

### GPU: NVIDIA RTX 4050 Laptop (6 GB)

| Dato | Valor | Fuente |
|---|---|---|
| TGP en el ANV15-51 | 75 W (60 W + 15 W de Dynamic Boost) | Notebookcheck |
| Temperatura objetivo / máxima de funcionamiento | **87 °C** en portátiles NVIDIA recientes (lo que muestra `nvidia-smi` como *Target* o *Max Operating Temp*); por encima, la GPU baja frecuencia | Foros de desarrolladores de NVIDIA (dos portátiles distintos) |
| Temperaturas de ralentización / apagado | 95-102 °C / 98-105 °C según el modelo | Mismas fuentes |

No he encontrado el valor exacto de esta GPU en este portátil. Se puede leer en Windows con `nvidia-smi -q -d TEMPERATURE` (solo lectura, viene con el driver de NVIDIA). El límite de FanGuard (85 °C) queda 2 °C por debajo del objetivo típico: correcto.

Además, la GPU va ajustando su frecuencia con la temperatura antes de llegar al límite, así que mantenerla más fría da algo más de rendimiento sostenido, pero poco (Notebookcheck: Rendimiento es "bastante más ruidoso pero no mucho más rápido" que Equilibrado).

### Ventiladores y ruido

Lo que se sabe de este modelo:

| Situación | RPM (aprox.) | Ruido | Fuente |
|---|---|---|---|
| Reposo | parados o moderados | 25-30 dB(A) | Notebookcheck |
| Juego, Silencioso | | 37 dB(A) | Notebookcheck (Witcher 3) |
| Juego, Equilibrado | 3600-3900 | 49 dB(A) | LaptopMedia / Notebookcheck |
| Juego, Rendimiento | ~4400 | 59 dB(A) | LaptopMedia / Notebookcheck |
| Carga fuerte de CPU, Rendimiento | ~7000 (máximo) | | LaptopMedia |
| Portátil de JP, Rendimiento casi en reposo (56-63 °C) | 3600-4170 / 3330-3800 | | script 03 |
| Portátil de JP, Equilibrado casi en reposo | ~2540 / ~2340 | | script 04 |
| Portátil de JP, manual 31 % (GPU) / 39 % (CPU) | 2588 / 3353 | | prueba de curvas |
| Portátil de JP, manual 80 % | 6360 / 5900 | | script 06 |

Notebookcheck y LaptopMedia miden con unidades y métodos distintos, así que estas cifras orientan pero no se pueden mezclar con precisión.

**Barrido medido en el portátil de JP** (script 13, 2026-12-07, en reposo, 20 s por paso, mediana de los últimos 5 s):

| % | RPM CPU | RPM GPU | +dB teóricos sobre el 30 % (ventilador CPU) | dB medidos (móvil, sin calibrar) |
|---|---|---|---|---|
| 30 | 2570 | 2478 | 0 | 45 |
| 35 | 2994 | 2863 | +3,3 | 45 |
| 40 | 3433 | 3237 | +6,3 | 46 |
| 45 | 3823 | 3575 | +8,6 | 46 |
| 50 | 4195 | 3978 | +10,6 | 46 |
| 60 | 4979 | 4647 | +14,4 | 47 |
| 70 | 5674 | 5284 | +17,2 | 48 |
| 80 | 6417 | 5907 | +19,9 | 49 |
| 90 | 7116 | 6455 | +22,1 | 50 |
| 100 | 7840 | 7092 | +24,2 | 51 |

- Casi lineal: **CPU ≈ 74,7 × % + 421 RPM**, **GPU ≈ 65,6 × % + 617 RPM** (error máximo ~100 RPM).
- **El firmware respeta los valores intermedios** (35 % y 45 % dan RPM propias): no redondea a decenas como el AN515-57. Las curvas pueden usar cualquier %.
- El máximo real es 7840 / 7092 RPM, algo más que los ~7000 de LaptopMedia.
- Los dB del móvil no sirven por debajo del 60 %: el ruido de fondo (portátil en reposo en automático) ya marcaba 46 dB, así que el sonómetro no distingue nada por debajo de eso. Del 30 al 100 % la teoría da +24 dB y el móvil midió +6. Se usan los dB teóricos (columna 4) para comparar curvas.

Consecuencias:

- El mínimo de Coolant (30 %) equivale a lo que pone Acer en **Equilibrado casi en reposo**. No se puede hacer más silencioso que eso con una curva propia; si el firmware para los ventiladores en reposo, en reposo el Automático es más silencioso que cualquier curva.
- **Rendimiento de fábrica va al ~45-50 % ya en reposo.** Una curva propia con Rendimiento como perfil puede ser mucho más silenciosa en reposo y navegación sin perder nada.
- En juego, Equilibrado de fábrica se queda en ~42-46 %.

Cómo crece el ruido con la velocidad: por las leyes de los ventiladores, el caudal crece con las RPM y la presión con su cuadrado; aplicadas a la fórmula de potencia sonora de un ventilador (*L = 40 + 10 log Q + 20 log p*, Engineering ToolBox), el ruido sube unos **50 · log10(RPM2 / RPM1) dB**. En la práctica:

- +10 % de RPM ≈ +2 dB. Doblar las RPM ≈ +15 dB.
- Del 30 al 45 % (2570 → 3823 RPM medidos) hay unos +8,6 dB: es el salto que más se nota. Por eso la parte baja de la curva importa tanto.
- Es una aproximación (no cuenta el ruido tonal ni el de la carcasa); el sonómetro del script 13 manda.

### Refrigeración compartida

En los portátiles de este tipo los dos ventiladores suelen compartir heatpipes entre CPU y GPU, así que cada ventilador enfría un poco de las dos. Coolant hace que el de la CPU siga a la CPU y el de la GPU a la GPU, que es lo más simple y lo que permite el firmware. Si el registro del script 12 muestra que Acer mueve los dos ventiladores juntos (por ejemplo, el de la CPU sube cuando solo se calienta la GPU), conviene que cada curva use `máx(temperatura propia, temperatura de la otra − margen)`. Por verificar.

## 2. Qué hacen otras herramientas

- **NitroSense**: en este modelo, por lo que se sabe, no tiene curvas editables; solo Automático, Máximo y Personalizado (un % fijo). La curva de Automático la decide el firmware y depende del perfil.
- **OpenSense** (GPL-3.0, no se ha copiado código): solo ofrece curvas en seis modelos Nitro 5 donde Acer tiene tabla de firmware (no en el ANV15-51); manda los porcentajes en **pasos de 10 %** porque el controlador del AN515-57 ignora los valores intermedios; y tiene un "anti-throttle" que pone los ventiladores a tope cuando el procesador se acerca a su límite, y devuelve el control al firmware si algo falla. La idea coincide con FanGuard.
- **Linux (acer-wmi)**: el soporte del ANV15-51 está en revisión (2026); los perfiles funcionan y el mantenedor pidió probar el control de ventiladores. Nadie publica curvas para este modelo.
- **Foros**: hay hilos de la comunidad de Acer sobre el ventilador de la GPU subiendo y bajando o a tope tras actualizar la BIOS (V1.26, V1.31, V1.60), pero ninguno comparte curvas con números. En Linux, CoolerControl y NBFC no tienen perfil para este modelo.

Conclusión: **no hay curvas de referencia para el ANV15-51.** Las tenemos que sacar nosotros.

## 3. Criterios de diseño

1. **Tramo plano abajo.** 30 % hasta ~55-60 °C de CPU y ~50-55 °C de GPU, para que abrir programas o navegar no acelere los ventiladores.
2. **Llegar al 100 % antes de los límites de FanGuard**: CPU como muy tarde a 88 °C, GPU a 83 °C. Si aun así se pasan, FanGuard pone los ventiladores al 100 % y la curva vuelve 10 °C por debajo (desde la 1.4; antes volvía a automático, ver sección 6.3).
3. **Las curvas de CPU apenas importan con carga fuerte de CPU**: el procesador va a pasar de 90 °C en ráfagas con cualquier curva. Donde se nota la diferencia es en juego y uso medio, que es donde la GPU manda.
4. **Cada curva tiene un ruido objetivo en juego** (temperaturas típicas en juego en este chasis: GPU 65-75 °C, CPU 70-85 °C):
   - Silenciosa: ~35-40 % (menos que Equilibrado de fábrica). Pensada para usarla con el perfil Silencioso o Equilibrado, que calientan menos.
   - Equilibrada: ~40-50 %, como Equilibrado de fábrica, pero sin el ruido de Rendimiento en reposo.
   - Agresiva: ~55-65 %, como Rendimiento de fábrica o más, para temperaturas bajas.
5. **Suavizar la entrada** (cambio en la app, sección 6).

## 4. Preajustes v2 (en `FanCurve.cs`; validados como definitivos en la sección 5b)

Formato de `curvas.json`: `[°C, %]`.

| Curva | Ventilador | v1 (PR 3) | **v2** |
|---|---|---|---|
| Silenciosa | CPU | 55→30, 70→40, 80→60, 86→80, 89→100 | **60→30, 75→38, 82→50, 86→70, 88→100** |
| | GPU | 50→30, 62→40, 72→60, 79→80, 83→100 | **55→30, 70→38, 76→50, 80→70, 83→100** |
| Equilibrada | CPU | 50→30, 65→45, 75→60, 82→80, 87→100 | **55→30, 68→40, 78→55, 84→75, 88→100** |
| | GPU | 45→30, 58→45, 68→60, 75→80, 80→100 | **50→30, 62→40, 70→50, 76→70, 82→100** |
| Agresiva | CPU | 45→40, 60→55, 70→75, 78→90, 83→100 | **45→35, 60→50, 70→65, 78→85, 84→100** |
| | GPU | 40→40, 52→55, 62→75, 70→90, 76→100 | **40→35, 55→50, 65→60, 72→80, 78→100** |

Qué cambia y por qué:

- **Silenciosa**: plana más tiempo (hasta 60/55 °C) y sube menos en la zona de juego (38-50 % entre 70 y 82 °C). La v1 ya iba al 60 % con la GPU a 72 °C, que es más ruido que Equilibrado de fábrica: no era silenciosa.
- **Equilibrada**: con la GPU a 70 °C da 50 % (v1: 60 %), en línea con lo que pone Acer en Equilibrado jugando.
- **Agresiva**: casi igual; empieza un poco más baja en reposo (35 %) porque a 45 °C no aporta nada ir al 40 %.

Tu `curvas.json` **no cambia solo**: Coolant solo escribe los preajustes si el archivo no existe. Para probar la v2, borra `%LOCALAPPDATA%\Coolant\curvas.json` y abre Coolant (o copia los valores de la tabla).

Los valores siguen siendo **estimados** con datos de reviews y tres medidas tuyas. La v3 saldrá de medir.

## 5. Medir en el portátil (v3)

### Paso A: la curva de fábrica (solo lectura; primera sesión hecha el 2026-12-08, resultados en la sección 5b)

`scripts/probe/12-registrar-curva-fabrica.ps1` lee cada 2 s temperaturas, RPM, perfil, modo de los ventiladores, carga de CPU y si está enchufado, y lo guarda en CSV. No escribe nada. Al terminar imprime la RPM mediana por tramos de 5 °C, por perfil.

Requisitos: ventiladores en **Automático** (Coolant en Automático o cerrado), ventana de NitroSense cerrada, enchufado, PowerShell como administrador.

```powershell
cd $HOME\Documents\GitHub\Coolant\scripts\probe
Set-ExecutionPolicy -Scope Process Bypass
# Con el perfil Equilibrado:
.\12-registrar-curva-fabrica.ps1 -Fase reposo   -Minutos 10   # sin tocar nada
.\12-registrar-curva-fabrica.ps1 -Fase navegar  -Minutos 15   # navegador, YouTube
.\12-registrar-curva-fabrica.ps1 -Fase compilar -Minutos 15   # un build largo o Cinebench
.\12-registrar-curva-fabrica.ps1 -Fase jugar    -Minutos 30   # tu juego habitual
# Repite "jugar" con el perfil Rendimiento:
.\12-registrar-curva-fabrica.ps1 -Fase jugar-rendimiento -Minutos 30
```

Lo mínimo que ya sirve: `reposo` y `jugar` con tu perfil habitual. Se puede parar con Ctrl+C y el CSV queda guardado.

### Paso B: RPM y ruido frente a % (hecho el 2026-12-07, resultados en la sección 1)

`scripts/escritura/13-barrido-ventiladores.ps1 -Confirmo -PedirRuido` pone los dos ventiladores al 30, 35, 40, 45, 50, 60, 70, 80, 90 y 100 % (20 s cada uno), apunta las RPM y te pide los dB que marque una app de sonómetro en el móvil. Usa solo las escrituras ya aprobadas (modo manual, velocidad y vuelta a automático), prueba la vuelta a automático primero y siempre termina en automático. Aborta si la CPU pasa de 85 °C o la GPU de 80 °C. Dura unos 5 minutos, con el portátil en reposo.

Responde a tres preguntas: qué RPM da cada %, si el firmware respeta 35 % y 45 % o redondea a decenas (como en el AN515-57), y cuánto ruido hace cada paso.

Opcional, solo lectura: `nvidia-smi -q -d TEMPERATURE` para el límite real de la GPU.

### Qué devolver

La carpeta `Escritorio\coolant-probe` (los `12-curva-*.csv` y `13-barrido-*.csv`/`.txt`).

### Cómo se convierte en la v3

1. Con el barrido (sección 1), traducir las RPM de la curva de fábrica a %: % ≈ (RPM − 421) / 74,7 para la CPU y (RPM − 617) / 65,6 para la GPU.
2. **Equilibrada v3** ≈ la curva de fábrica de Equilibrado, sin los picos (tramo plano abajo) y con el mismo ruido en juego.
3. **Agresiva v3** ≈ la de Rendimiento en juego, pero sin el 45-50 % en reposo.
4. **Silenciosa v3**: el % máximo con un ruido aceptable para JP (por ejemplo, ≤ 40 dB en el sonómetro), comprobando con el registro que las temperaturas en juego no se acercan a los límites.
5. El firmware no redondea (medido), así que `MinChange` = 2 sirve.
6. Si el registro muestra que Acer mueve los dos ventiladores juntos, valorar `máx(propia, otra − margen)`.

## 5b. Resultados: la curva de Acer jugando (2026-12-08)

Script 12, una hora de EA FC 26, perfil Equilibrado, ventiladores en automático (1774 lecturas). El % sale de la tabla del barrido.

| Ventilador | Tramo | Lecturas | RPM mediana | % equivalente |
|---|---|---|---|---|
| CPU | 65-69 °C | 137 | 3970 | 48 |
| CPU | 70-74 °C | 846 | 3985 | 48 |
| CPU | 75-79 °C | 747 | 3985 | 48 |
| CPU | 80-84 °C | 14 | 4273 | 52 |
| CPU | 85-89 °C | 7 | 4409 | 53 |
| CPU | 90-99 °C | 6 | 4436-4597 | 54-56 |
| GPU | 45-49 °C | 20 | 2794 | 33 |
| GPU | 55-79 °C | 1740 | 3611-3630 | 46 |

- **La curva de Acer en Equilibrado no es una curva: es un escalón.** En juego fija ~48 % (CPU) y ~46 % (GPU) y apenas se mueve entre 55 y 79 °C. Solo sube un poco con la CPU por encima de 80 °C.
- Temperaturas en FC: CPU casi siempre 70-79 °C, GPU 55-74 °C. Máximas: **CPU 99 °C** (picos), GPU 77 °C. La CPU pasó de 90 °C en 6 lecturas de 1774 (0,3 %), como se esperaba: es el turbo y Acer lo permite.
- Hay lecturas sueltas de 0-2000 RPM (columna "mín"), seguramente alrededor de la suspensión que hubo durante la prueba. No cambian las medianas.
- Rendimiento: solo 4 lecturas (el perfil volvió a Equilibrado, probablemente al despertar de la suspensión). Con la CPU a 85-98 °C ponía 7187-7784 / 6823-7116 RPM, es decir, **91-99 %**. Muy pocos datos para sacar su curva.

**Comparación con los preajustes v2 a esas temperaturas** (CPU 72-75 °C, GPU 65-70 °C):

| Curva | CPU | GPU | Ruido frente a Acer Equilibrado (ley de los ventiladores) |
|---|---|---|---|
| Acer Equilibrado (medido) | 48 % | 46 % | 0 dB |
| Silenciosa v2 | 37-38 % | 35-38 % | unos -4 a -5 dB |
| Equilibrada v2 | 46-50 % | 44-50 % | ≈ 0 dB |
| Agresiva v2 | 72-78 % | 60-66 % | unos +6 a +9 dB |

**Conclusión: los preajustes v2 se quedan como definitivos (v3 = v2).** Equilibrada da el mismo ruido que Acer en juego, pero siguiendo la temperatura (más silenciosa en reposo y más fuerte si de verdad se calienta), Silenciosa es claramente más silenciosa, y Agresiva ventila mucho más. No tiene sentido mover números con una sola sesión de un juego que carga poco la GPU.

Por confirmar más adelante, si JP quiere: una sesión con un juego que cargue más la GPU y otra con Rendimiento sin suspensiones, para ver si Acer también usa un escalón ahí. Y comprobar en juego que con Silenciosa la GPU no pasa de ~80 °C.

## 6. Recomendaciones para la app

Las dos primeras ya están aplicadas en `FanCurveController` y `TrayContext` (PR 5, probado por JP):

1. **Hecho. Suavizar la subida.** Antes la curva subía de golpe en cuanto subía la temperatura. Con los picos de la CPU, eso hace bombear al ventilador. Propuesta: usar como entrada la media de las últimas 3 lecturas (6 s) para subir, o limitar la subida a +10 puntos por lectura salvo por encima de 80 °C (CPU) / 75 °C (GPU), donde sigue subiendo de golpe por seguridad.
2. **Hecho. No avisar cada vez que FanGuard vuelve a automático por la CPU** con carga fuerte: va a pasar a menudo y es normal (sección 1). Un aviso la primera vez basta.
3. **Mantener los límites de FanGuard** (90/85 °C) como están. ~~Pasar el control al firmware por encima de 90 °C es un buen híbrido: a esa temperatura Acer ya pone los ventiladores al máximo.~~ **Corregido el 2026-12-15:** el registro 12 (sección 5b) dice que no en Equilibrado: con la CPU a 90-99 °C Acer ponía ~54-56 %, y solo en Rendimiento ~91-99 %. Así que en el límite FanGuard pone ahora manual al 100 % y deja automático solo si esa escritura falla o falta una temperatura (1.4).

## Fuentes

- Intel ARK, Core i5-13420H: https://www.intel.com/content/www/us/en/products/sku/232173.html
- Intel, información sobre temperaturas de los procesadores: https://ark.intel.com/content/www/us/en/support/articles/000005597.html
- Notebookcheck, review del Acer Nitro V 15 ANV15-51 con RTX 4050: https://www.notebookcheck.net/Acer-Nitro-V-15-ANV15-51-review-Budget-gaming-laptop-with-RTX-4050.794098.0.html
- LaptopMedia, review del Acer Nitro V 15 ANV15-51 (temperaturas y RPM): https://laptopmedia.com/review/acer-nitro-v-15-anv15-51-review-successful-symbiosis-between-the-aspire-and-the-nitro-series/p7/
- Foros de NVIDIA, temperaturas de GPU de portátil (87 °C): https://forums.developer.nvidia.com/t/gpu-max-operating-temp-seems-low-for-laptop-3060/262268 y https://forums.developer.nvidia.com/t/diff-windows-linux-target-temperature-87-c-80-c-after-reboot/333497
- Engineering ToolBox, ruido de ventiladores: https://www.engineeringtoolbox.com/fan-noise-d_61.html
- OpenSense (README): https://github.com/archivesteak/opensense
- Parche acer-wmi para el ANV15-51: https://lkml.iu.edu/2607.3/12660.html
- Comunidad de Acer, ventilador de la GPU del ANV15-51: https://community.acer.com/en/discussion/730120/acer-nitro-anv15-51-gpu-fan-randomly-speeds-up-and-slows-down-even-when-the-temperature-stays-normal-around-40-60-c y https://community.acer.com/en/discussion/727554/gpu-fan-always-at-max-speed-acer-nitro-v15-bios-v1-26
- CachyOS, control de ventiladores en el ANV15-51 en Linux: https://discuss.cachyos.org/t/fan-control-not-working-on-acer-nitro-v15-anv15-51-coolercontrol-and-standard-tools-fail/33080
- Mediciones propias: docs/viabilidad.md (secciones 6-8) y docs/estado.md.
