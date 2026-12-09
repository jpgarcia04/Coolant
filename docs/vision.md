# Visión de Coolant

## Por qué

NitroSense tarda en abrir, abre colgado y lento, y consume muchísima RAM. Coolant quiere ser una alternativa propia, ligera y rápida, para usar a diario en un Acer Nitro V15 ANV15-51 (i5 13.ª gen, RTX 4050, 16 GB).

Los portátiles ASUS tienen G-Helper (código abierto, C#, unos 35 MB de RAM). Para Acer no hay nada equivalente en Windows:

- AcerSense: solo Linux, con los drivers Linuwu Sense.
- NitroSensual: Python, cambia el registro de NitroSense y depende de su servicio. Poco adoptado.

Hay un hueco real, y otros dueños de Nitro podrían usarlo.

## Objetivos medibles

El listón es NitroSense, que se mide primero (`scripts/probe/02-medir-nitrosense.ps1`). Referencia de JP: abierto llega a ocupar unos 800 MB y casi siempre se nota lento.

- Abrir en **menos de 1 segundo** (arranque en caliente; el arranque en frío se mide aparte).
- Consumir **menos de 50 MB de RAM** (memoria privada), **sin servicios innecesarios en segundo plano**.
- La comparación con NitroSense cuenta la app **y** sus servicios (PSSvc, Acer Quick Access, etc.). Si no, no es justa.

## Funciones, por prioridad

1. Leer temperaturas de CPU y GPU, y RPM de los ventiladores.
2. Cambiar perfiles de rendimiento. En el ANV15-51 hay Eco, Silencioso, Equilibrado y Rendimiento; **no hay Turbo**.
3. Límite de carga de batería: alternar entre 80 % (uso normal) y 100 % (al salir de casa) con un clic o un atajo. El firmware solo ofrece "80 % sí/no".
4. **Control de ventiladores. Es de lo más importante para JP.** Objetivo en investigación, no descartado: el kernel Linux activa el control manual (modo auto/máximo/manual y velocidad 0-100 %) para este modelo exacto por la misma interfaz WMI que usa NitroSense. Es la escritura con más riesgo, así que va con la reversión a modo automático probada antes que nada.
5. Icono en la bandeja del sistema y atajos globales. **La tecla Nitro también es un objetivo**: el firmware manda un evento WMI; hay que averiguar cómo recibirlo sin pelear con el servicio de Acer que hoy abre NitroSense. Se buscará la forma aunque sea compleja.
6. «Modos»: por ejemplo, un modo FIFA que cierre servidores de desarrollo, Docker y Ollama, pause Wallpaper Engine y libere RAM.

## Convivencia con NitroSense

NitroSense sigue instalado hasta que Coolant funcione. Sus servicios pueden reaplicar su perfil y pisar el nuestro. Se prueba siempre con la ventana de NitroSense cerrada y sus servicios activos, y se documenta lo que pase. No se desinstala nada. Encontrar una forma limpia de convivir (o de que Coolant sustituya a NitroSense algún día sin romper nada) es un objetivo en sí.

## Stack inicial

C# / .NET: se parece a Java, es nativo de Windows y G-Helper sirve de referencia. Revisable tras la viabilidad.

Licencia: **MIT** (decidido el 2026-12-08). Usar GUIDs e IDs de método documentados no obliga a GPL; copiar código GPL (por ejemplo de G-Helper) sí, así que no se copia.

## Riesgos

- Que Acer no exponga lo necesario en Windows (la investigación dice que sí; falta confirmarlo).
- Solo se puede probar en el portátil de JP.
- Los métodos WMI probablemente piden administrador; hay que resolverlo sin romper el objetivo de arranque rápido.
- Reglas de seguridad: ver [AGENTS.md](../AGENTS.md).

## Plan

Sin plazos: las fechas eran solo referencia. Importa hacerlo bien, aunque cueste. Cada prueba depende de que JP la corra en su portátil.

1. **Viabilidad**: medir NitroSense (tiempo de apertura y RAM), listar las clases y métodos WMI de Acer en el portátil (solo lectura) y cruzarlos con acer-wmi, Linuwu Sense y NitroSensual. Meta: leer sensores y cambiar un perfil una vez, con el OK de JP. Si la interfaz no responde en Windows, se replantea antes de escribir la app.
2. **Núcleo**: sensores, perfiles, batería y ventiladores.
3. **App**: bandeja, atajos y modos.
4. **Cierre**: README, una release y publicación en Reddit y en los foros de Acer.
