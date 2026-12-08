# Propuesta: asesor de perfiles y conector MCP

Revisión crítica antes de escribir código. Fecha: 2026-12-08. Nada de esto está implementado.

## Decisión de JP (2026-12-08)

Tras leer la revisión, JP prefirió quedarse solo con lo que aporta más por menos trabajo:

- **Sí, después de la 1.0:**
  1. **Perfil por app con reglas que pone JP** (sin aprendizaje): "al abrir X → perfil Y; al cerrarla, vuelve al anterior". Diseño en 1.5, apartado "Aplicar automáticamente" (aplica tras ≥ 20 s, vuelve 60 s después, como mucho un cambio cada 2 min, no pisa un cambio manual, quieto con NitroSense abierto o en suspensión, todo en `coolant.log`). Usa el `SetGamingMiscSetting(0x0B)` ya probado, pero el patrón (cambiar sin que JP pulse nada) es nuevo: **necesita su OK explícito y una prueba antes de activarlo**. Detección por nombre de proceso (con los alias de 1.2 para Ollama, Docker, etc.).
  2. **MCP fase 1** (apartados 2.1 y 2.2): `coolant-mcp.exe` por stdio + named pipe, lectura de sensores, perfil y batería; acciones de perfil y batería 80/100 con confirmación y límite dentro de Coolant. Sin nombres de proceso por defecto.
- **Descartado:** aprendizaje y recomendaciones automáticas, grabadora, prueba A/B, PresentMon y ODR. El análisis de abajo se conserva por si algún día se retoma (por ejemplo, la "caja negra").
- **Aprobado por JP, por si hace falta:** leer las RPM cada 10 s con la ventana cerrada. Hoy no lo necesita nada (era para la grabadora); si una función futura lo usa, hay que reflejarlo en AGENTS.md y medirlo en `coolant.log`.

**2026-12-08:** el punto 1 se probó como cambio automático y JP prefirió **solo sugerencias discretas** (reglas por app, carga baja → Equilibrado, batería bajando rápido → Eco): `Hardware/ProfileAdvisor.cs`, ver estado.md. Coolant no cambia el perfil solo.

El resto del documento es la revisión original.

## Resumen

Las dos ideas encajan con Coolant y son viables sin driver de kernel, pero hay cosas mal planteadas:

1. **No hay Turbo en el ANV15-51.** El firmware solo anuncia Eco, Silencioso, Equilibrado y Rendimiento (bitmap `0x53`, viabilidad.md §2 y §6). El ejemplo "EA FC → Turbo da +3 %" no puede existir; sería Rendimiento.
2. **"La app en primer plano" no sirve para la mitad de tus casos.** Ollama, Docker y la compilación cargan la máquina desde procesos en segundo plano (`ollama_llama_server.exe`, `vmmemWSL`, `java`/`gradle`/`dotnet`) mientras en primer plano está el navegador, la terminal o Antigravity. Hay que atribuir por "carga de trabajo" (el proceso que más consume, con alias), no por ventana.
3. **Fuera de los juegos, el asesor no sabe si un perfil "compensa".** Sin FPS no hay medida de resultado: no sabe cuánto tarda la compilación ni cuántos tokens/s da Ollama. Solo puede decir "está limitado" o "le sobra margen". Bajar perfil con datos pasivos es razonable; afirmar que subir "compensa" fuera de un juego necesita una prueba A/B con una métrica de resultado.
4. **Tu hipótesis de Ollama probablemente es falsa.** Generar texto con un LLM está limitado sobre todo por el ancho de banda de la VRAM y por si el modelo cabe en los 6 GB, no por el límite de potencia. Si el modelo no cabe, la parte que va a la CPU manda. Puede que Rendimiento no cambie nada. Hay que medirlo (tokens/s), no suponerlo.
5. **El grupo "Performance Log Users": tienes razón a medias.** El README de PresentMon dice que hay que estar en ese grupo, pero **es para usuarios sin administrador**. Coolant ya corre elevado (`requireAdministrator` + tarea elevada), así que no hace falta tocar grupos.
6. **La grabadora choca con una regla de AGENTS.md.** Con la ventana cerrada solo se leen temperaturas; las RPM cada 1-2 s añaden consultas al EC justo después del incidente de esta mañana. Propuesta abajo (RPM cada 10 s).
7. **"Todo en local" y MCP se contradicen.** En cuanto un agente en la nube (Claude, Antigravity, Copilot) pregunte "qué app consume más", los nombres de proceso salen del portátil. No es grave, pero tiene que ser una opción consciente.
8. **"Activar un modo" por MCP no existe todavía**, y los modos que planeas (cerrar Docker, Ollama, servidores) matan procesos. Eso no se lo daría a un agente en la primera versión.
9. **La confirmación tiene que vivir en Coolant, no en el cliente MCP.** El cliente puede tener las aprobaciones automáticas puestas, y el named pipe lo puede abrir cualquier proceso tuyo, no solo `coolant-mcp.exe`.
10. **El registro de agentes de Windows (ODR) es preview y no hace falta** para Claude, Antigravity ni Copilot. Lo dejaría para cuando salga de preview.

Orden que propongo, después de la 1.0 que ya estaba planeada (editor de curvas, recordar modo, licencia, instalador, README):

| Versión | Qué | Por qué en ese orden |
|---|---|---|
| 1.1 | Grabadora (componente aparte) + vista "Actividad" con hechos, sin recomendaciones | Los datos tardan semanas en acumularse; cuanto antes grabe, mejor |
| 1.2 | MCP fase 1: lectura + cambiar perfil y batería con confirmación en Coolant | Pequeño, reutiliza el motor, y "¿por qué se calienta?" ya funciona con la grabadora |
| 1.3 | Asesor pasivo: recomendaciones con confianza, aplicar a mano | Para entonces hay datos |
| 1.4 | Perfil automático por app | Es un patrón de escritura nuevo: necesita tu OK y pruebas |
| 1.5 | FPS con PresentMon + prueba A/B | Lo más caro y lo único que da cifras tipo "+3 % FPS" |
| Sin fecha | ODR (fase 2 MCP), modos por MCP | Dependen de preview de Windows y de que existan los modos |

## 1. Asesor de perfiles

### 1.1 Qué se puede leer sin driver de kernel (verificado)

| Métrica | Fuente | Estado |
|---|---|---|
| Temperatura CPU y GPU, RPM de los dos ventiladores | WMI de Acer (`GetGamingSysInfo`), lo que ya lee Coolant | Probado en el portátil |
| Perfil activo | WMI de Acer | Probado |
| Uso de CPU total | `GetSystemTimes` (`CpuLoad.cs`) | Ya en la app |
| Uso de GPU total y **por proceso** | Contadores "GPU Engine" (ya en `SystemStats.cs`; las instancias llevan el pid) | Ya en la app (falta usar el pid) |
| Uso de CPU por proceso | `NtQuerySystemInformation` con un búfer reutilizado (no `Process.GetProcesses()`, que crea cientos de objetos cada vez) | Viable, por medir el coste |
| Frecuencia efectiva de la CPU y si está limitada | Contadores "Processor Information": `% Processor Performance`, `Processor Frequency`, `% Performance Limit`, `Performance Limit Flags` | Existen en Windows; la semántica exacta de los flags no está documentada: **probar** |
| Consumo, relojes, uso y **motivos de limitación** de la GPU | NVML (`nvml.dll`, viene con el driver de NVIDIA): `nvmlDeviceGetPowerUsage`, `GetClockInfo`, `GetUtilizationRates`, `nvmlDeviceGetCurrentClocksEventReasons` | API documentada; **soporte en GeForce portátil sin confirmar**: probar con un script de solo lectura |
| Consumo de la batería al estar desenchufado, salud | `IOCTL_BATTERY_QUERY_STATUS` (Rate en mW) e `IOCTL_BATTERY_QUERY_INFORMATION` (capacidad de diseño vs. carga completa) | Viable, sin admin |
| Fuente de energía y modo de energía de Windows | `GetSystemPowerStatus`, `PowerGetEffectiveOverlayScheme` | Viable |
| FPS y 1 % lows | PresentMon (ETW, sin inyectar nada en el juego) | Viable, ver 1.4 |
| **Consumo de la CPU (paquete) y motivos de limitación de la CPU (PL1/PL2/PROCHOT)** | Registros MSR | **No sin driver de kernel** (WinRing0/PawnIO). Prohibido por AGENTS.md §4 en espíritu: no se hace |

Notas críticas:

- **Los motivos de limitación de NVIDIA cambiaron de nombre**: `nvmlClocksThrottleReason*` está obsoleto; ahora es `nvmlClocksEventReason*` (SwPowerCap, SwThermalSlowdown, HwSlowdown, HwThermalSlowdown, HwPowerBrakeSlowdown, GpuIdle...). Usar los nuevos.
- **NVML puede despertar la GPU NVIDIA** cuando Optimus la tiene apagada (pasa con `nvidia-smi`, documentado en los foros de NVIDIA), y eso gasta batería. Regla: solo se llama a NVML cuando la GPU ya está despierta. Coolant ya tiene esa señal gratis: la temperatura de GPU de Acer da 0 °C cuando está apagada ("Reposo"). Además, `nvmlInit` solo se hace al detectar la GPU despierta y `nvmlShutdown` al volver a reposo. Hay que comprobar en el portátil que así no la despierta.
- Sin consumo de la CPU, "Rendimiento gasta X W más" solo se puede decir para la GPU y para el total enchufado no (enchufado no hay medida de la batería). Desenchufado, el Rate de la batería sí da el total del portátil.

### 1.2 Atribución: a quién se le apunta cada muestra

Propuesta, por orden:

1. Alias editables que agrupan procesos en "cargas": `ollama.exe`, `ollama_llama_server.exe` → Ollama; `vmmem`, `vmmemWSL`, `com.docker.backend.exe` → Docker/WSL; `java`, `gradle`, `javac`, `dotnet`, `MSBuild`, `node` → Compilar. Vienen unos de serie y se pueden cambiar.
2. Cada muestra se apunta a la carga que más consume (CPU % + GPU %), **si pasa de un umbral** (p. ej. 15 % de la máquina). Si no, a la app en primer plano. Si tampoco hay nada, a "Reposo".
3. Se guarda también la app en primer plano, para poder decir "mientras usabas Antigravity, lo que cargaba era Compilar".

Limitación honesta: "navegador" y "clases" son el mismo proceso. Con solo nombres de proceso (sin títulos de ventana, que es lo correcto por privacidad) no se distinguen. Da igual: los dos acabarán en Silencioso.

### 1.3 La grabadora

**Componente separado, pero en el mismo proceso.** Un segundo proceso .NET costaría otros 15-25 MB y otra conexión al hardware. Propuesta:

- `src/Coolant.Recorder/` (biblioteca, sin dependencias de Windows): recibe muestras ya leídas (`Sample` con hora, carga, perfil, fuente de energía, métricas), calcula agregados y escribe archivos. Se puede probar con tests en el entorno de Claude y reutilizar en la "caja negra".
- Las fuentes (WMI, NVML, contadores, procesos) siguen en Coolant. **La grabadora nunca abre WMI**: consume las lecturas que el motor ya hace. Un solo dueño del hardware, igual que con el MCP.
- Formato documentado en `docs/formato-grabadora.md` (cuando se implemente), con versión de esquema:
  - `sesiones.jsonl`: una línea por sesión (misma carga + perfil + fuente de energía + modo de Windows, ≥2 min): duración, medias y percentiles (p50/p95) de temperaturas, RPM, uso, potencia GPU, fracción del tiempo limitada por cada motivo, FPS p50 y 1 % low si los hubo.
  - `agregados.json`: por carga × perfil × fuente de energía, acumulado (Welford: n, media, varianza) y número de sesiones.
  - Últimas horas en bruto: búfer circular en memoria (2 h a 1 muestra/2 s ≈ 3.600 muestras × ~80 B ≈ 300 KB). Se vuelca a disco solo al pedirlo o si salta el detector de EC colgado (útil para la caja negra).
  - JSON Lines y no SQLite: cero dependencias nativas, se lee con cualquier cosa, y añadir una línea es atómico en la práctica.

**Coste para el EC, la parte delicada.** Hoy, con la ventana cerrada, Coolant lee 2-3 valores cada 2 s (AGENTS.md, Rendimiento §1). Añadir las RPM a ese ritmo es +2 consultas/2 s (~12 ms cada una). Propuesta: temperaturas como hoy, **RPM cada 10 s** mientras se graba, y nada nuevo del firmware para el resto (todo lo demás sale de Windows y NVML). Hay que cambiar la regla de AGENTS.md con tu OK y comprobarlo en el resumen de `coolant.log`.

Presupuesto estimado (a medir, no medido): grabadora 1-3 MB; NVML cargado, por medir (es una DLL nativa del driver); recorrer procesos cada 2 s, por medir en CPU. Si NVML se come más de ~5 MB, se carga solo con la ventana abierta o con carga alta de GPU.

### 1.4 PresentMon

Verificado en su repositorio:

- **Permisos:** "needs to be run by a user who is a member of the Performance Log Users user group"; sin eso, "access denied". Sin admin, además, no ve bien los procesos de otras cuentas. **Coolant ya es admin, así que no hace falta el grupo.** Si algún día Coolant deja de pedir admin, entonces sí.
- **Licencia:** MIT (Intel). Compatible con cualquier licencia que elijas para Coolant (MIT o GPL-3.0); basta con incluir su aviso de copyright si se redistribuye el `.exe`. No condiciona la decisión de licencia.
- **Cómo usarlo:** la aplicación de consola es independiente (no necesita el servicio de PresentMon). Se lanza como proceso hijo solo cuando la carga principal tiene GPU 3D alta y está en primer plano: `--process_id <pid> --output_stdout --no_csv --session_name Coolant --stop_existing_session --terminate_on_proc_exit`. Coolant lee la columna del tiempo entre fotogramas mostrados y calcula FPS medio y 1 % low al vuelo, sin guardar fotograma a fotograma.
- **Anticheat:** usa ETW desde fuera, no inyecta nada en el juego. No debería molestar al de EA, pero conviene probarlo.
- **Coste:** es otro proceso mientras juegas. No cuenta en los 50 MB de Coolant, pero hay que medirlo y decirlo. Alternativa sin proceso aparte: leer ETW en C# (TraceEvent), que pesa más en memoria dentro de Coolant. PresentMon fuera es mejor.
- **Cuidado al comparar FPS:** si el juego tiene límite de FPS o V-Sync, todos los perfiles darán lo mismo. Entonces la comparación útil es temperatura, RPM y potencia a igualdad de FPS (y probablemente gane un perfil más bajo).

### 1.5 Lógica de recomendación

Señales por muestra:

- **GPU limitada:** uso ≥ 90 % y motivo SwPowerCap, SwThermalSlowdown o Hw*.
- **GPU con margen:** uso < 60 %, o potencia < 70 % del límite aplicado, sin motivos de limitación.
- **CPU limitada:** uso ≥ 85 % y `% Performance Limit` < 100 (o frecuencia efectiva cayendo con la temperatura ≥ 90 °C). Peor señal que la de la GPU: probarla antes de fiarse.

Reglas:

1. **Bajar un escalón** si en ≥ 3 sesiones y ≥ 30 min con ese perfil, la carga pasa < 2 % del tiempo limitada y el p95 de uso está por debajo del 70 %. Es la dirección segura y la que más vale con datos pasivos.
2. **Subir un escalón** si pasa > 20 % del tiempo limitada. Fuera de juegos se presenta como "parece limitada; probar" y propone una A/B, no como un hecho.
3. **Cifras ("+3 % FPS, +9 °C")** solo con ≥ 3 sesiones por perfil, misma fuente de energía, descartando los 2 primeros minutos (carga de shaders), con intervalo de confianza de la diferencia de medias por sesión. Si el intervalo incluye el 0: "no se nota diferencia" y gana el perfil más bajo. Subir solo compensa si da ≥ 5 % de FPS o de 1 % low y no se está ya en el límite de FPS.
4. **Confianza:** "pocos datos" (< 3 sesiones o < 30 min), "media", "alta" (≥ 10 sesiones en ≥ 2 perfiles). Nunca se muestra una recomendación de subir con confianza "pocos datos".
5. **Factores que confunden y que hay que guardar:** enchufado/batería, modo de energía de Windows, temperatura en reposo al empezar (sustituto de la temperatura ambiente), límite de FPS. Y un sesgo de selección inevitable: tú eliges el perfil según lo que haces, así que los datos pasivos comparan situaciones distintas. Por eso las cifras salen de la A/B.

**A/B:** alterna el perfil por sesión completa (ABAB), te pregunta al abrir la app ("¿esta partida con Rendimiento?"), nunca a mitad, y se detiene si cambias de perfil a mano.

**Aplicar automáticamente (1.4):** el método es el mismo `SetGamingMiscSetting(0x0B)` ya probado, pero el patrón es nuevo (escrituras sin que pulses nada), así que según AGENTS.md necesita tu OK explícito y una prueba. Diseño: aplicar al detectar la carga ≥ 20 s, volver al perfil anterior 60 s después de que termine, como mucho un cambio cada 2 min, no pisar un cambio manual hecho durante la sesión, quieto con NitroSense abierto o suspendido, y cada cambio en `coolant.log` y en un aviso.

## 2. Coolant como conector MCP

### 2.1 Lo que está bien

La arquitectura que propones es la correcta: un `coolant-mcp.exe` por stdio que habla con Coolant por named pipe. Un servidor HTTP dentro de Coolant rompería los 50 MB y abriría un puerto local que habría que proteger. Y si Coolant no está abierto, `coolant-mcp` responde "Coolant no está en marcha" y **nunca abre WMI por su cuenta**.

SDK verificado: `ModelContextProtocol` (oficial, Microsoft + Anthropic), 1.0 en marzo de 2026 y hoy en la 2.x (`ModelContextProtocol.Core` 2.4.0, noviembre de 2026), licencia **Apache-2.0** (compatible con MIT y con GPL-3.0), compatible con .NET 8. Soporta la especificación 2025-11-25, incluida la elicitación. Las notas de versión mencionan pruebas con Native AOT; si compila en AOT, `coolant-mcp.exe` arrancaría rápido y con poca RAM. **Medir**: puede haber hasta 3 instancias a la vez (Claude Desktop, Claude Code, Antigravity), una por cliente.

### 2.2 Lo que hay que cambiar

1. **El pipe es una frontera de privilegios.** Coolant corre como admin y `coolant-mcp` como usuario normal. Cualquier programa de tu usuario puede abrir el pipe y hacerse pasar por él. Por tanto, en Coolant (no en `coolant-mcp`):
   - Lista cerrada de órdenes (`get_status`, `get_profiles`, `set_profile`, `set_battery_limit`...), validadas. Nada genérico tipo "llama a este método WMI".
   - ACL del pipe solo para tu usuario, `PIPE_REJECT_REMOTE_CLIENTS`, y apuntar en el registro la ruta del `.exe` cliente (`GetNamedPipeClientProcessId`).
   - **Límite de cambios por minuto y confirmación dentro de Coolant** (aviso con Aceptar/Rechazar), porque el límite o la confirmación en `coolant-mcp` se los salta quien abra el pipe directamente. La confirmación del cliente MCP (o la elicitación) es un extra, no la protección.
2. **Acciones de la fase 1:** perfil y límite de batería 80/100 (las dos escrituras ya probadas). Ventiladores manuales, nunca por MCP. "Activar un modo", cuando existan los modos y solo los que no cierran procesos.
3. **Privacidad:** las herramientas que devuelven nombres de proceso, desactivadas por defecto, con un interruptor en Coolant ("permitir a los agentes ver qué apps uso").
4. **Inyección de instrucciones:** un agente que lee una web puede acabar llamando a `set_profile`. El impacto es bajo (perfil o batería), y la confirmación en Coolant lo cubre.
5. "¿Por qué se calienta?" necesita los datos de la grabadora (qué carga, desde cuándo). Por eso el MCP va después de la 1.1.

### 2.3 Fase 2: registro de agentes de Windows (ODR)

Verificado en la documentación de Microsoft (marcada como preview, "may be substantially modified"):

- Requisitos: identidad de paquete (MSIX, o "packaging with external location"), servidor como `.exe` y un `manifest.json` con `static_responses`. Sin identidad, el servidor no se ve en ODR salvo que actives "Reduce protections for agent connectors", que Microsoft desaconseja.
- **Aislamiento:** "MCP servers that are contained run in a separate Windows session using a separate agent user account" y no tienen acceso a "apps and windows the user is using". Para activarlo hay que encender las funciones agénticas experimentales (las enciende un admin, para todos los usuarios).
- **¿Puede hablar con Coolant desde ahí?** La documentación no dice nada de named pipes. Técnicamente el espacio de nombres de los pipes es global (no por sesión, a diferencia de los objetos `Local\` que usa Coolant), así que podría funcionar si la ACL del pipe deja entrar a la cuenta del agente. Pero eso obliga a Coolant (admin) a dar acceso a una cuenta que no eres tú, y no sabemos qué SID tiene ni si cambia. **Sin verificar**: haría falta probarlo en un Windows con la función activada.
- **Distribución:** MSIX exige firmar con un certificado de confianza (autofirmado = cada usuario tiene que instalar el certificado; si no, un certificado de firma de código, que cuesta dinero). Empaquetar todo Coolant en MSIX complica la tarea elevada de inicio. Si algún día se hace, solo `coolant-mcp.exe` con "ubicación externa" y Coolant sin empaquetar. Esto afecta a la decisión del instalador.

Veredicto: no aporta nada para Claude, Antigravity o Copilot, que se configuran con stdio normal. Lo dejaría hasta que ODR salga de preview y se pueda probar la conexión entre sesiones.

## 3. Qué cambia en el plan

- La 1.0 no cambia. Una cosa que ayuda a ambas funciones y conviene hacer al empezar la 1.1: separar el "motor" (dueño del hardware, que publica lecturas) de la interfaz, para que grabadora, MCP y ventana consuman lo mismo sin consultas extra.
- Decisiones que necesito de ti antes de la 1.1: (a) RPM cada 10 s con la ventana cerrada mientras se graba (cambia AGENTS.md); (b) si te vale el orden de versiones de arriba o prefieres el asesor antes que el MCP.
- Pruebas de solo lectura que prepararía primero (sin tocar la app): NVML en el portátil (qué funciones responden, si los motivos de limitación salen en tu RTX 4050 y si `nvmlInit` despierta la GPU en reposo) y los contadores `% Performance Limit` / `Performance Limit Flags` jugando y en reposo.

## Fuentes

- PresentMon, README (permisos, licencia MIT, componentes): https://github.com/GameTechDev/PresentMon · opciones de consola: https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md
- NVML, motivos de limitación (nombres nuevos, obsoletos): https://docs.nvidia.com/deploy/nvml-api/api/group__nvmlClocksEventReasons.html · consultas de dispositivo: https://docs.nvidia.com/deploy/nvml-api/api/group__nvmlDeviceQueries.html
- `nvidia-smi` despierta la GPU en Optimus/PRIME: https://forums.developer.nvidia.com/t/nvidia-smi-keeps-gpu-awake-with-on-demand-prime-profile/200641
- Consumo de CPU en Windows exige driver (MSR/WinRing0): https://dev.to/daminoup88/reading-cpu-power-registers-on-windows-almost-broke-me-heres-what-i-learned-building-a-power-4iel
- SDK C# de MCP 1.0: https://devblogs.microsoft.com/dotnet/release-v10-of-the-official-mcp-csharp-sdk/ · versiones: https://github.com/modelcontextprotocol/csharp-sdk/releases · paquete (licencia, frameworks): https://www.nuget.org/packages/ModelContextProtocol.Core
- MCP en Windows (ODR): https://learn.microsoft.com/en-us/windows/ai/mcp/servers/mcp-server-overview · aislamiento: https://learn.microsoft.com/en-us/windows/ai/mcp/servers/mcp-containment · funcionamiento interno (ingeniería inversa): https://www.originhq.com/research/msft-odr-mcp · cuentas de agente y requisitos de compilación: https://dev.to/windowsmode/your-agent-should-not-run-as-you-what-windows-now-offers-for-containing-ai-agents-1g0j
