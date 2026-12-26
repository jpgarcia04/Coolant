using System.Diagnostics;
using Coolant.Hardware;
using Coolant.History;
using Coolant.Platform;
using Coolant.UI;

namespace Coolant;

/// <summary>
/// Icono en la bandeja + ventana. Lee cada 2 s con la ventana abierta y cada 10 s si solo está
/// el icono (menos CPU en reposo); en modo manual de ventiladores lee siempre cada 2 s para que
/// el límite de temperatura de FanGuard reaccione rápido.
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private const int FastMs = 2000;
    private const int SlowMs = 10000;

    private readonly AcerWmi _wmi;
    private readonly FanGuard _fans;
    private readonly FanCurveController _curves;
    // EC colgado (2026-12-08): se detecta cruzando lo que ya se lee con el uso de CPU de Windows (sin consultas nuevas).
    private readonly EcHangDetector _ecHang = new();
    /// <summary>Color de la gota de la bandeja según la temperatura; solo se enseña con la ventana cerrada.</summary>
    private readonly UI.TrayHeat _heat = new();
    private UI.TrayHeat.Level _trayShown = UI.TrayHeat.Level.Normal;
    private readonly CpuLoad _cpuLoad = new();
    private DateTime _ecNextNotify;
    private static readonly TimeSpan EcRenotify = TimeSpan.FromMinutes(15);
    private readonly List<CurveSet> _curveSets;
    private readonly string? _curveLoadError;
    private readonly Settings _settings = Settings.Load();
    private readonly NitroKeyHook _nitroKey;
    private bool _nitroKeyOn; // gancho de la tecla NitroSense puesto y activado (antes, la casilla del menú)
    private readonly System.Windows.Forms.Timer _learnTimeout = new() { Interval = 10_000 };
    private bool _curveAutoNotified;
    // Suspensión: al suspender se para todo (lecturas WMI y gancho de teclado) y al despertar se espera
    // ResumeDelayMs antes de volver, para no competir con Windows y los servicios de Acer justo en ese momento.
    private const int ResumeDelayMs = 8000;
    private readonly System.Windows.Forms.Timer _resumeDelay = new() { Interval = ResumeDelayMs };
    private bool _suspended;
    private string? _droppedBySleep; // lo que se quitó al dormir ("la curva" o "el modo Manual"), para decirlo al volver
    private PerformanceProfile? _lastProfile;
    // Latido para el vigilante: si deja de llegar 15 s con los ventiladores en manual, los vuelve a auto.
    private readonly EventWaitHandle _heartbeat = new(false, EventResetMode.AutoReset, FanWatchdog.HeartbeatName);
    private readonly System.Windows.Forms.Timer _statsTimer = new() { Interval = 5 * 60_000 };
    // Windows quita sin avisar un gancho de teclado que tarda en responder (por ejemplo, si el sistema va
    // atascado). Se vuelve a poner cada minuto por si acaso: es barato.
    private readonly System.Windows.Forms.Timer _hookRefresh = new() { Interval = 60_000 };
    private bool _yieldingToNitroSense;
    private bool _returnedFromNitroSense;
    // Lectura en otro hilo (ver Refresh)
    private Task? _readWork;
    private AcerWmi? _reader;           // conexión WMI del hilo de lectura; solo la usa ese hilo
    private int _readSeq, _appliedSeq;  // una lectura más vieja que la última aplicada se descarta
    private bool _readAgain, _readStuck;
    private long _readStartedAt;
    private DateTime _lastPainted;      // última lectura enseñada en la ventana
    private int _readErrors;            // lecturas fallidas seguidas
    private const int ReadErrorsToAuto = 3; // con los ventiladores en manual o con curva, tras 3 errores seguidos: automático
    private bool _blindAutoDone;            // ya se volvió a automático (y se avisó) en esta racha de errores
    private volatile bool _exiting;
    private readonly PowerWatcher _power; // con curva, avisar solo la primera vez que se vuelve a auto
    private readonly BatteryWmi? _battery;
    private readonly ToolStripMenuItem _batteryItem = new() { Text = "Carga al 100 % (quitar límite)" };
    // Caja negra (1.1): anota cada 10 s lo que ya se lee, sin consultas nuevas al firmware. Ver History/BlackBox.cs.
    private readonly BlackBox _blackBox = new(BlackBox.DefaultPath);

    // Sugerencias de perfil (reglas por app del usuario, carga baja, batería): Coolant nunca cambia el perfil solo.
    private readonly ProfileAdvisor _advisor = new(Environment.ProcessorCount);
    private readonly byte _supportedProfiles;
    private DateTime _rulesStamp;
    private double? _lastCpuLoad;
    private ProfileSuggestion? _suggestion;
    private readonly GlobalHotkey? _batteryHotkey;
    private readonly OsdForm _osd = new();
    private readonly RegisteredWaitHandle _showWait;
    // El instalador pide salir (Coolant.exe --exit) antes de actualizar o desinstalar.
    private readonly EventWaitHandle _exitSignal = new(false, EventResetMode.AutoReset, Program.ExitEventName);
    private readonly RegisteredWaitHandle _exitWait;
    private readonly NotifyIcon _tray;
    private readonly MainForm _form;
    private readonly System.Windows.Forms.Timer _timer;

    public TrayContext(AcerWmi wmi, BatteryWmi? battery, Stopwatch startup, bool showWindow, EventWaitHandle showSignal)
    {
        _wmi = wmi;
        _battery = battery;
        _fans = new FanGuard(wmi);
        _curves = new FanCurveController(_fans);
        IReadOnlyList<CurveSet> loaded;
        (loaded, _curveLoadError) = CurveStore.Load();
        var (sets, updatedPresets) = CurveStore.UpdateOldPresets(loaded);
        _curveSets = sets.ToList();
        if (updatedPresets.Count > 0)
        {
            string? saveError = CurveStore.Save(_curveSets);
            FanWatchdog.Log($"coolant: preajustes antiguos de curvas.json puestos al día ({string.Join(", ", updatedPresets)})" +
                            (saveError is null ? "" : $"; no se pudo guardar: {saveError}"));
        }
        _timer = new System.Windows.Forms.Timer { Interval = FastMs };
        _timer.Tick += (_, _) => Refresh();

        bool? limit = ReadBatteryLimit();
        _supportedProfiles = wmi.GetSupportedProfiles() ?? 0;
        _form = new MainForm(_supportedProfiles, limit is not null, _curveSets) { Icon = AppIcon.Large };
        _form.SuggestionApplied += ApplySuggestion;
        _form.SuggestionDismissed += DismissSuggestion;
        _form.CurveRequested += OnCurveRequested;
        _form.BatteryLimitRequested += OnBatteryLimitRequested;
        _form.VisibleChanged += (_, _) => { UpdateInterval(); UpdateTrayIcon(); };
        _form.ProfileRequested += OnProfileRequested;
        _form.FanRequested += (manual, percent) => OnFanRequested(manual, percent);
        _form.CurveEdited += OnCurveEdited;
        _form.HistorySource = _blackBox.ReadInto;
        _form.HistoryExportRequested += ExportHistory;
        // Ajustes: las preferencias que antes eran casillas del menú del icono. Cada una sigue haciendo lo mismo.
        var prefs = _form.Settings;
        prefs.StartupAnimation = _settings.StartupAnimation;
        prefs.ProfileSuggestions = _settings.ProfileSuggestions;
        prefs.BlackBox = _settings.BlackBox;
        prefs.AutostartToggled += () => { ToggleAutostart(); RefreshAutostartItem(); };
        prefs.AnimationToggled += ToggleStartupAnimation;
        prefs.NitroKeyToggled += ToggleNitroKey;
        prefs.SuggestionsToggled += ToggleSuggestions;
        prefs.EditRulesRequested += EditRules;
        prefs.BlackBoxToggled += ToggleBlackBox;
        prefs.TrayHeatIcon = _settings.TrayHeatIcon;
        prefs.TrayHeatToggled += () =>
        {
            _settings.TrayHeatIcon = prefs.TrayHeatIcon = !_settings.TrayHeatIcon;
            _settings.Save();
            UpdateTrayIcon();
            prefs.Invalidate();
        };
        prefs.DataFolderRequested += OpenDataFolder;
        _form.SettingsOpened += RefreshAutostartItem;
        _blackBox.Failed += msg => FanWatchdog.Log($"historial: no se pudo escribir {_blackBox.FilePath} ({msg}); se reintenta cada 10 min");
        // Apagar o cerrar sesión: que no se pierda el último minuto (las dos vías, como FanGuard: según cómo se cierre
        // Windows llega una u otra).
        Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        // Lo último que eligió el usuario se ve en la ventana. No se vuelve a poner solo: al arrancar los ventiladores quedan en
        // automático (2026-12-08: retirado tras el segundo cuelgue del EC, que pasó justo al arrancar).
        _form.SetManualPercent(_settings.FanPercent);
        if (_settings.FanCurve is string savedCurve) _form.SetCurveName(savedCurve);

        // Tecla NitroSense (se crea tras el formulario: necesita el contexto de sincronización de la interfaz).
        _nitroKey = new NitroKeyHook();
        _nitroKey.Pressed += ToggleForm;
        _nitroKey.Learned += OnNitroKeyLearned;
        _learnTimeout.Tick += (_, _) => OnNitroKeyLearnTimeout();
        if (_settings.NitroKeyEnabled && _settings.NitroKeyScan is uint scan)
        {
            _nitroKey.Key = (scan, _settings.NitroKeyExtended);
            SetNitroKeyUi(_nitroKey.Install());
        }

        // Si se vuelve a abrir Coolant.exe con la app ya en marcha, la otra instancia avisa por
        // showSignal y aquí se muestra la ventana. El handle se crea ya para poder usar BeginInvoke
        // aunque la ventana no se haya mostrado nunca (arranque con --tray).
        _ = _form.Handle;
        _showWait = ThreadPool.RegisterWaitForSingleObject(showSignal,
            (_, _) => _form.BeginInvoke(ShowForm), null, Timeout.Infinite, executeOnlyOnce: false);

        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitSignal,
            (_, _) => _form.BeginInvoke(() => { FanWatchdog.Log("coolant: el instalador pide salir"); ExitThread(); }),
            null, Timeout.Infinite, executeOnlyOnce: true);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Abrir", null, (_, _) => ShowForm());
        menu.Items.Add("Ventiladores en automático", null, (_, _) => OnFanRequested(false, 0));
        if (limit is not null)
        {
            _batteryItem.Click += (_, _) => ToggleBatteryLimit();
            menu.Items.Add(_batteryItem);

            // Atajo global para alternar 80/100 sin abrir nada. Ctrl+Alt+Mayús+B: con Ctrl+Alt solo
            // chocaría con AltGr en teclado español, y Win+Alt+B ya es el atajo de HDR de Windows 11.
            _batteryHotkey = new GlobalHotkey(
                GlobalHotkey.Modifiers.Control | GlobalHotkey.Modifiers.Alt | GlobalHotkey.Modifiers.Shift, Keys.B);
            _batteryHotkey.Pressed += ToggleBatteryLimit;
            if (_batteryHotkey.Registered) _batteryItem.ShortcutKeyDisplayString = _batteryHotkey.Description;
            prefs.BatteryHotkey = _batteryHotkey.Description;
            prefs.BatteryHotkeyRegistered = _batteryHotkey.Registered;
        }
        menu.Items.Add(new ToolStripSeparator());
        // Las preferencias (inicio con Windows, tecla NitroSense, animación, sugerencias, caja negra) viven en la pestaña
        // Ajustes de la ventana desde la 1.3.0; el menú se queda con las acciones rápidas.
        menu.Items.Add("Ajustes…", null, (_, _) => ShowSettings());
        menu.Items.Add(new ToolStripMenuItem($"Coolant {Program.Version}") { Enabled = false }); // para los informes de fallos
        menu.Items.Add("Salir", null, (_, _) => ExitThread());

        _tray = new NotifyIcon
        {
            Icon = AppIcon.Small,
            Text = "Coolant",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleForm(); };
        ReloadRules(notify: _settings.ProfileSuggestions);

        FanWatchdog.Log($"coolant {Program.Version}: modelo {ModelSupport.ModelName ?? "desconocido"}" +
                        (ModelSupport.FanControlTested ? "" : " (control manual sin probar en este modelo)"));
        // Si al arrancar los ventiladores están en manual (tras un cierre forzado en el que el vigilante no llegó a actuar,
        // o porque los dejó así otro programa), nadie los vigila: FanGuard solo vigila lo que pone esta sesión. Antes se
        // enseñaba "Manual" y la pantalla decía "Vigilando" sin que nada vigilara. Ahora vuelven a automático, que es lo
        // que haría el vigilante; y si el firmware no deja, al menos quedan vigilados.
        var modes = wmi.GetFanModes();
        if (FanModeReply.IsUnknown(modes)) modes = wmi.GetFanModes(); // puede ser un fallo puntual
        if (FanModeReply.IsUnknown(modes))
        {
            // Sin saberlo, se vigila por si acaso, sin escribir nada: en cuanto el firmware diga "automático", se suelta.
            _fans.AdoptManual();
            FanWatchdog.Log("coolant: al arrancar el firmware no dice en qué modo están los ventiladores; se vigilan por si acaso");
        }
        else if (FanModeReply.IsManual(modes))
        {
            if (_fans.RestoreAuto())
                FanWatchdog.Log("coolant: al arrancar los ventiladores estaban en manual sin vigilar; vueltos a automático");
            else
            {
                _fans.AdoptManual();
                FanWatchdog.Log("coolant: al arrancar los ventiladores estaban en manual y no se pudo volver a automático; quedan vigilados");
                Notify("Los ventiladores estaban en manual y no he podido devolverlos a automático. Quedan vigilados " +
                       "(suben al 100 % si se calienta): prueba el botón Automático.", ToolTipIcon.Warning);
            }
        }
        _form.SetFanManualUi(_fans.ManualActive);

        ShowBatteryLimit(limit);
        if (showWindow) ShowForm(); else { Refresh(sync: true); UpdateInterval(); }
        // Al arrancar con Windows (--tray) el tiempo incluye la espera a que WMI esté listo: no es el arranque real.
        if (showWindow)
        {
            _form.SetStartupTime(startup.Elapsed);
            PlaySplash(startup);
        }
        _timer.Start();

        _resumeDelay.Tick += (_, _) => OnResumeDelayElapsed();

        _statsTimer.Tick += (_, _) =>
        {
            FanWatchdog.Log(CallStats.TakeSummary());
            if (_settings.BlackBox) FanWatchdog.Log(_blackBox.TakeSummary());
            if (_form.TakeFrameStats() is string frames) FanWatchdog.Log(frames);
            if (_form.TakeProcessStats() is string procs) FanWatchdog.Log(procs);
        };
        _statsTimer.Start();
        _hookRefresh.Tick += (_, _) =>
        {
            if (!_nitroKey.Installed || _nitroKey.Learning) return;
            _nitroKey.Uninstall();
            if (!_nitroKey.Install()) FanWatchdog.Log("coolant: no se pudo volver a poner el gancho de teclado");
        };
        _hookRefresh.Start();
        _power = new PowerWatcher();
        _power.Changed += OnPowerChanged;

        if (_curveLoadError is not null) Notify(_curveLoadError, ToolTipIcon.Warning);
        else if (updatedPresets.Count > 0)
            Notify("Curvas de serie puestas al día. Las que hayas editado tú no cambian.", ToolTipIcon.Info);

        if (_batteryHotkey is { Registered: false })
            Notify($"No se pudo registrar el atajo {_batteryHotkey.Description}: {_batteryHotkey.ErrorMessage} " +
                "Probablemente otro programa lo usa.", ToolTipIcon.Warning);

        WarnIfAutostartPointsElsewhere();
    }

    /// <summary>Aviso en pantalla siempre; los avisos importantes van también a las notificaciones de Windows.</summary>
    private void Notify(string text, ToolTipIcon icon)
    {
        _osd.ShowMessage(text, icon == ToolTipIcon.Warning);
        if (icon != ToolTipIcon.Info) _tray.ShowBalloonTip(5000, "Coolant", text, icon);
    }

    private void ToggleBatteryLimit()
    {
        bool? current = ReadBatteryLimit();
        if (current is null)
        {
            Notify("No se pudo leer el límite de carga.", ToolTipIcon.Warning);
            return;
        }
        OnBatteryLimitRequested(!current.Value);
    }

    /// <summary>
    /// Suspensión o pantalla apagada: se paran las lecturas, se quita el gancho y, si los ventiladores estaban
    /// en manual o con curva, se devuelven al firmware (vuelta a automático, la reversión ya probada), porque
    /// Windows puede congelar Coolant y nadie vigilaría la temperatura. Sesión bloqueada: solo se quita el gancho
    /// (si Windows congelara Coolant con el gancho puesto, el teclado se atascaría en la pantalla de bloqueo).
    /// Al volver se espera ResumeDelayMs y siguen en automático: ni el manual ni la curva se vuelven a poner solos
    /// (decisión de JP del 2026-12-08, tras los cuelgues del EC); se avisa para que el usuario los ponga si quiere.
    /// </summary>
    private void OnPowerChanged()
    {
        bool sleep = _power.Suspended || _power.DisplayOff;
        bool quiet = sleep || _power.Locked;
        FanWatchdog.Log($"coolant: energía: suspendido={_power.Suspended} pantalla_apagada={_power.DisplayOff} bloqueado={_power.Locked}");

        if (quiet)
        {
            _resumeDelay.Stop();
            _learnTimeout.Stop();
            _nitroKey.Uninstall();
        }
        if (sleep && !_suspended)
        {
            _suspended = true;
            _timer.Stop();
            _advisor.Pause();
            _blackBox.Flush(closeBucket: true); // unos bytes; por si no se despierta bien
            _blackBox.MarkStart();
            if (_fans.ManualActive || _curves.Active is not null)
            {
                _droppedBySleep = _curves.Active is not null ? "la curva" : "el modo Manual";
                _curves.Stop();
                bool ok = !_fans.ManualActive || _fans.RestoreAuto();
                _form.SetFanManualUi(_fans.ManualActive);
                FanWatchdog.Log(ok ? "coolant: ventiladores en automático antes de dormir"
                                   : "coolant: NO se pudo volver a automático antes de dormir; se reintenta al despertar");
            }
            _form.ClearSensors(null); // al despertar no se enseñan las temperaturas de antes de dormir
        }
        if (!quiet)
        {
            _resumeDelay.Stop();
            _resumeDelay.Start(); // el resto, pasados unos segundos
        }
    }

    private void OnResumeDelayElapsed()
    {
        _resumeDelay.Stop();
        if (_power.Suspended || _power.DisplayOff || _power.Locked) return;
        if (_settings.NitroKeyEnabled && _settings.NitroKeyScan is uint scan && !_nitroKey.Installed)
        {
            _nitroKey.Key = (scan, _settings.NitroKeyExtended);
            SetNitroKeyUi(_nitroKey.Install());
        }
        if (_suspended)
        {
            _suspended = false;
            _ecHang.ResetTimers(); // los intervalos de antes de dormir no cuentan como seguidos
            _cpuLoad.Sample();
            if (_fans.ManualActive) // no se pudo antes de dormir
            {
                bool ok = _fans.RestoreAuto();
                FanWatchdog.Log($"coolant: vuelta a automático al despertar: {(ok ? "hecha" : "FALLIDA; siguen vigilados")}");
                _form.SetFanManualUi(_fans.ManualActive);
            }
            if (_droppedBySleep is string dropped)
                Notify(_fans.ManualActive
                    ? "No he podido devolver los ventiladores a automático tras la pausa. Siguen vigilados: prueba el botón Automático."
                    : $"Ventiladores en automático tras la pausa. Si quieres {dropped} otra vez, está en Ventiladores.",
                    _fans.ManualActive ? ToolTipIcon.Warning : ToolTipIcon.Info);
            _droppedBySleep = null;
            UpdateInterval();
            _timer.Start();
            Refresh();
        }
        FanWatchdog.Log("coolant: de vuelta tras la pausa por energía");
    }

    /// <summary>
    /// Un solo recorrido de procesos por lectura (ya se hacía para NitroSense): mira si la ventana de NitroSense está
    /// abierta y, si no lo está y el perfil por app está activado, le pasa los procesos a las reglas. Los nombres salen
    /// de la instantánea de Windows sin abrir los procesos; solo se abren (tiempo de CPU) los de reglas con uso mínimo.
    /// Las reglas solo se miran cada <see cref="AdvisorScanEvery"/> (con la ventana abierta hay una lectura cada 2 s, y
    /// una sugerencia no necesita más): el resto de veces no se montan las tablas de procesos.
    /// </summary>
    private static readonly TimeSpan AdvisorScanEvery = TimeSpan.FromSeconds(10);
    private DateTime _lastAdvisorScan;

    private bool ScanProcesses()
    {
        var all = Process.GetProcesses();
        try
        {
            var now = DateTime.Now;
            bool advise = _settings.ProfileSuggestions && !_suspended && now - _lastAdvisorScan >= AdvisorScanEvery;
            bool open = false;
            var byName = advise ? new Dictionary<string, List<int>>() : null;
            var byPid = advise ? new Dictionary<int, Process>() : null;
            foreach (var p in all)
            {
                try
                {
                    string name = p.ProcessName;
                    if (!open && name.Contains("NitroSense", StringComparison.OrdinalIgnoreCase) && p.MainWindowHandle != IntPtr.Zero)
                        open = true;
                    if (byName is null || byPid is null) continue;
                    string key = name.ToLowerInvariant();
                    if (!byName.TryGetValue(key, out var pids)) byName[key] = pids = [];
                    pids.Add(p.Id);
                    byPid[p.Id] = p;
                }
                catch (InvalidOperationException) { } // el proceso terminó mientras mirábamos
            }
            if (open || byName is null || byPid is null) return open;
            _lastAdvisorScan = now;

            ReloadRules(notify: true);
            _advisor.SampleProcesses(now, byName, pid =>
            {
                try { return byPid.TryGetValue(pid, out var proc) ? proc.TotalProcessorTime : null; }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                { return null; } // protegido (antitrampas) o ya cerrado
            });
            return false;
        }
        finally
        {
            foreach (var p in all) p.Dispose();
        }
    }

    /// <summary>
    /// Sugerencia de perfil tras cada lectura. Solo se muestra en la ventana (módulo Perfil), sin avisos: tiene que ser
    /// discreta. El perfil actual solo se conoce con la ventana abierta (con ella cerrada no se lee), así que cerrada
    /// solo se van acumulando las medidas.
    /// </summary>
    private void UpdateSuggestion(SensorSnapshot s)
    {
        if (!_settings.ProfileSuggestions) return;
        var power = SystemInformation.PowerStatus;
        int? battery = power.PowerLineStatus == PowerLineStatus.Offline && power.BatteryLifePercent is >= 0 and <= 1
            ? (int)Math.Round(power.BatteryLifePercent * 100) : null;
        var now = DateTime.Now;
        _advisor.SampleLoad(now, _lastCpuLoad, s.GpuTemp, battery);
        if (!_form.Visible) return;
        var next = _advisor.Suggest(now, s.Profile);
        if (next != _suggestion)
        {
            // El texto lleva la media, que baila entre dos números: solo se apunta si cambia la sugerencia.
            if (next is not null && (next.Kind, next.Profile) != (_suggestion?.Kind, _suggestion?.Profile))
                FanWatchdog.Log($"coolant: sugerencia de perfil: {next.Profile} ({next.Reason})");
            _suggestion = next;
        }
        _form.SetSuggestion(next is null ? null : (ProfileName(next.Profile), next.Reason));
    }

    private void ApplySuggestion()
    {
        if (_suggestion is not { } s) return;
        FanWatchdog.Log($"coolant: sugerencia aplicada desde la ventana: {s.Profile} ({s.Reason})");
        OnProfileRequested(s.Profile); // la misma escritura que los botones; cuenta como cambio manual
    }

    private void DismissSuggestion()
    {
        if (_suggestion is not { } s) return;
        _advisor.Dismiss(s, DateTime.Now);
        _suggestion = null;
        _form.SetSuggestion(null);
    }

    /// <summary>Lee las reglas al arrancar y cada vez que cambia el archivo (se mira la fecha, sin abrirlo).</summary>
    private void ReloadRules(bool notify)
    {
        DateTime stamp;
        try { stamp = File.Exists(AppRuleStore.FilePath) ? File.GetLastWriteTimeUtc(AppRuleStore.FilePath) : default; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        if (stamp == _rulesStamp) return;
        bool first = _rulesStamp == default && _advisor.Rules.Count == 0;
        _rulesStamp = stamp;
        var (rules, error) = AppRuleStore.Load(_supportedProfiles);
        _advisor.Rules = rules;
        FanWatchdog.Log($"coolant: sugerencias de perfil: {rules.Count} reglas por app leídas" + (error is null ? "" : $" ({error})"));
        if (error is not null && notify) Notify(error, ToolTipIcon.Warning);
        else if (!first && notify) Notify($"Reglas de perfil por app actualizadas ({rules.Count}).", ToolTipIcon.Info);
    }

    private void ToggleSuggestions()
    {
        _settings.ProfileSuggestions = _form.Settings.ProfileSuggestions = !_settings.ProfileSuggestions;
        _form.Settings.Invalidate();
        _settings.Save();
        _advisor.Pause();
        _suggestion = null;
        _form.SetSuggestion(null);
        if (_settings.ProfileSuggestions) ReloadRules(notify: true);
    }

    private void EditRules()
    {
        if (AppRuleStore.EnsureExists() is string err)
        {
            Notify($"No se pudo crear perfiles-por-app.json: {err}", ToolTipIcon.Warning);
            return;
        }
        // Ruta completa: con solo el nombre, Windows buscaría primero junto a Coolant.exe (y Coolant corre como admin).
        try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"), $"\"{AppRuleStore.FilePath}\"") { UseShellExecute = false })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Notify($"No se pudo abrir el Bloc de notas. El archivo está en {AppRuleStore.FilePath}", ToolTipIcon.Warning);
        }
    }

    private void ToggleNitroKey()
    {
        if (_nitroKeyOn || _nitroKey.Learning)
        {
            _learnTimeout.Stop();
            _nitroKey.Uninstall();
            SetNitroKeyUi(false);
            _settings.NitroKeyEnabled = false;
            _settings.Save();
            Notify("La tecla NitroSense vuelve a abrir NitroSense.", ToolTipIcon.Info);
            return;
        }

        if (!_nitroKey.Install())
        {
            Notify("No se pudo instalar el gancho de teclado.", ToolTipIcon.Warning);
            return;
        }
        _nitroKey.StartLearning();
        _learnTimeout.Start();
        _form.Settings.NitroKey = SettingsPage.NitroKeyState.Learning;
        _form.Settings.Invalidate();
        Notify("Pulsa ahora la tecla NitroSense (tienes 10 segundos).", ToolTipIcon.Info);
    }

    private void OnNitroKeyLearned(uint scan, bool extended)
    {
        _learnTimeout.Stop();
        _settings.NitroKeyEnabled = true;
        _settings.NitroKeyScan = scan;
        _settings.NitroKeyExtended = extended;
        _settings.Save();
        SetNitroKeyUi(true);
        Notify($"Tecla aprendida (código 0x{scan:X}{(extended ? ", extendida" : "")}). Ahora abre Coolant.", ToolTipIcon.Info);
    }

    private void OnNitroKeyLearnTimeout()
    {
        _learnTimeout.Stop();
        if (!_nitroKey.Learning) return;
        _nitroKey.Uninstall();
        SetNitroKeyUi(false);
        Notify("No llegó ninguna tecla especial. Puede que en tu portátil la tecla funcione de otra forma: " +
               "si quieres que Coolant la reconozca, abre un informe de compatibilidad en GitHub.", ToolTipIcon.Warning);
    }

    private void ToggleAutostart()
    {
        var state = Autostart.GetState();
        if (state == Autostart.State.On)
        {
            string? err = Autostart.Disable();
            Notify(err is null ? "Coolant ya no se inicia con Windows." : $"No se pudo quitar la tarea: {err}",
                err is null ? ToolTipIcon.Info : ToolTipIcon.Warning);
            return;
        }

        // Una tarea elevada que lanza un .exe que el usuario puede sobrescribir sin ser admin permite
        // a cualquier programa obtener permisos de administrador sin aviso. Avisamos antes.
        if (Autostart.ExeInUserWritableFolder)
        {
            var answer = MessageBox.Show(
                $"Coolant se está ejecutando desde:\n{Autostart.ExePath}\n\n" +
                "Esa carpeta no está protegida: cualquier programa podría reemplazar el .exe y arrancar " +
                "como administrador sin aviso de UAC al iniciar sesión. Lo recomendable es instalar Coolant con " +
                "su instalador (queda en C:\\Program Files\\Coolant) y activar esto desde ahí.\n\n" +
                "¿Activar el inicio con Windows de todos modos?",
                "Coolant", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
        }

        string? error = Autostart.Enable();
        Notify(error is null ? "Coolant se iniciará con Windows, en la bandeja y sin aviso de UAC." : $"No se pudo crear la tarea: {error}",
            error is null ? ToolTipIcon.Info : ToolTipIcon.Warning);
    }

    /// <summary>
    /// Si la tarea existe pero apunta a otro .exe (por ejemplo, porque se movió la carpeta), no la
    /// tocamos en silencio: solo avisamos, porque podría ser otra copia de Coolant que el usuario quiere usar.
    /// </summary>
    private async void WarnIfAutostartPointsElsewhere()
    {
        try
        {
            // schtasks tarda unas décimas: fuera del hilo de la interfaz para no retrasar el arranque.
            var state = await Task.Run(Autostart.GetState);
            SetAutostartUi(state);
            if (state == Autostart.State.OtherPath)
                Notify("La tarea de inicio con Windows apunta a otra copia de Coolant. " +
                    "Desactiva y vuelve a activar \"Iniciar con Windows\" para usar esta.", ToolTipIcon.Info);
        }
        catch (Exception ex) { FanWatchdog.LogError("coolant: no se pudo consultar la tarea de inicio", ex); }
    }

    private async void RefreshAutostartItem()
    {
        try
        {
            var state = await Task.Run(Autostart.GetState);
            if (!_exiting) SetAutostartUi(state);
        }
        catch (Exception ex) { FanWatchdog.LogError("coolant: no se pudo consultar la tarea de inicio", ex); }
    }

    private void SetAutostartUi(Autostart.State state)
    {
        _form.Settings.AutostartState = state;
        _form.Settings.Invalidate();
    }

    private void SetNitroKeyUi(bool on)
    {
        _nitroKeyOn = on;
        _form.Settings.NitroKey = on ? SettingsPage.NitroKeyState.On : SettingsPage.NitroKeyState.Off;
        _form.Settings.Invalidate();
    }

    private void ToggleStartupAnimation()
    {
        _settings.StartupAnimation = _form.Settings.StartupAnimation = !_settings.StartupAnimation;
        _settings.Save();
        _form.Settings.Invalidate();
    }

    private void ToggleBlackBox()
    {
        _settings.BlackBox = _form.Settings.BlackBox = !_settings.BlackBox;
        _settings.Save();
        if (!_settings.BlackBox) _blackBox.Flush(closeBucket: true); // lo anotado se queda; solo deja de anotar
        else _blackBox.MarkStart();
        _form.Settings.Invalidate();
    }

    /// <summary>%LOCALAPPDATA%\Coolant (ajustes, curvas, historial y coolant.log, que piden los informes de fallo).</summary>
    private void OpenDataFolder()
    {
        string dir = Path.GetDirectoryName(FanWatchdog.LogPath)!;
        try { Directory.CreateDirectory(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (!ShellOpen.Folder(dir)) Notify($"No se pudo abrir la carpeta. Está en {dir}", ToolTipIcon.Warning);
    }

    private static bool IsPowerOfTen(int n)
    {
        while (n >= 10 && n % 10 == 0) n /= 10;
        return n == 1;
    }

    private void OnProfileRequested(PerformanceProfile profile)
    {
        bool ok;
        try { ok = _wmi.SetProfile(profile); }
        catch (Exception ex) { FanWatchdog.LogError($"coolant: no se pudo poner el perfil {profile}", ex); ok = false; }
        if (!ok) Notify($"El firmware rechazó el perfil {ProfileName(profile)}.", ToolTipIcon.Warning);
        else
        {
            _advisor.ManualChange(DateTime.Now);
            _suggestion = null;
            _form.SetSuggestion(null);
        }
        Refresh();
    }

    private void OnFanRequested(bool manual, int percent)
    {
        if (manual && !ConfirmFanControlOnUntestedModel())
        {
            _form.SetFanModeUi(_curves.Active is not null ? FanUiMode.Curve : _fans.ManualActive ? FanUiMode.Manual : FanUiMode.Auto);
            return;
        }
        _curves.Stop();
        _yieldingToNitroSense = false;
        bool ok;
        try { ok = manual ? (_fans.ManualActive ? _fans.SetSpeed(percent) : _fans.SetManual(percent)) : _fans.RestoreAuto(); }
        catch (Exception ex) { FanWatchdog.LogError("coolant: no se pudo aplicar el modo de ventiladores", ex); ok = false; }
        if (!ok)
        {
            if (manual && _fans.ManualActive) _fans.RestoreAuto();
            Notify(manual ? $"No se pudo aplicar el modo de ventiladores. {FansAfterFailure()}"
                          : "El firmware no aceptó volver a automático. Prueba otra vez." +
                            (_fans.ManualActive ? " Mientras tanto siguen vigilados." : ""), ToolTipIcon.Warning);
        }
        else if (manual) RememberFanChoice(percent, null);
        _form.SetFanManualUi(_fans.ManualActive);
        UpdateInterval();
        Refresh();
    }

    /// <summary>Cómo quedan los ventiladores tras un fallo, según lo que contestó el firmware (no lo que se le pidió).</summary>
    private string FansAfterFailure() => _fans.ManualActive
        ? "Tampoco he podido volver a automático: siguen vigilados. Prueba el botón Automático."
        : "Los ventiladores quedan en automático.";

    private void OnCurveRequested(string name)
    {
        if (!ConfirmFanControlOnUntestedModel())
        {
            _form.SetFanModeUi(_curves.Active is not null ? FanUiMode.Curve : _fans.ManualActive ? FanUiMode.Manual : FanUiMode.Auto);
            return;
        }
        _curveAutoNotified = false;
        var set = _curveSets.FirstOrDefault(c => c.Name == name);
        bool ok = false;
        if (set is not null)
        {
            try { ok = _curves.Start(set, _wmi.ReadAll()); }
            catch (Exception ex) { FanWatchdog.LogError($"coolant: no se pudo aplicar la curva {name}", ex); }
        }
        if (!ok)
        {
            _curves.Stop();
            // Si ya se volvió a automático dentro de Start no se repite la escritura.
            if (_fans.ManualActive) _fans.RestoreAuto();
            Notify($"No se pudo aplicar la curva {name}. {FansAfterFailure()}", ToolTipIcon.Warning);
        }
        else RememberFanChoice(null, name);
        _form.SetFanModeUi(ok ? FanUiMode.Curve : _fans.ManualActive ? FanUiMode.Manual : FanUiMode.Auto);
        UpdateInterval();
        Refresh();
    }

    /// <summary>
    /// Sin lecturas no se puede vigilar la temperatura: con los ventiladores en manual o con curva, tras
    /// <see cref="ReadErrorsToAuto"/> errores seguidos, automático. La curva queda en pausa y vuelve sola cuando haya
    /// lecturas y haga fresco, como tras un aviso de temperatura.
    /// </summary>
    private void ReturnToAutoWithoutReadings(bool firstTime)
    {
        bool curve = _curves.Active is not null;
        if (curve) _curves.Pause();
        bool ok = _fans.RestoreAuto();
        if (!curve) _form.SetFanManualUi(_fans.ManualActive);
        else _form.SetCurveInfo("en pausa (sin lecturas)", paused: !_fans.ManualActive);
        UpdateInterval();
        if (!firstTime) return;
        _blindAutoDone = true;
        FanWatchdog.Log($"coolant: {ReadErrorsToAuto} lecturas fallidas seguidas con los ventiladores en manual: vuelta a automático " +
                        (ok ? "hecha" : "FALLIDA (se reintenta; queda también el vigilante)"));
        Notify((ok ? "Coolant no puede leer las temperaturas: ventiladores en automático por seguridad."
                   : "Coolant no puede leer las temperaturas ni devolver los ventiladores a automático. Lo sigue intentando.") +
               (curve ? " La curva vuelve sola cuando se pueda leer y haga fresco." : ""), ToolTipIcon.Warning);
    }

    /// <summary>
    /// En un modelo no probado, Manual y las curvas están bloqueados hasta que el usuario los activa sabiendo lo que hace
    /// (se pregunta la primera vez y se recuerda en settings.json). Devuelve false si no los activa.
    /// </summary>
    private bool ConfirmFanControlOnUntestedModel()
    {
        if (ModelSupport.FanControlTested || _settings.UntestedModelFanControl) return true;
        var answer = MessageBox.Show(
            "El control manual de ventiladores solo se ha probado a fondo en el Acer Nitro V15 ANV15-51, y este portátil es " +
            $"{ModelSupport.ModelName ?? "otro modelo"}.\n\n" +
            "Los sensores, los perfiles y el límite de carga se adaptan a lo que anuncia el firmware, pero el modo Manual y " +
            "las curvas usan los identificadores de ventilador del ANV15-51. En otros modelos pueden ser otros, y no se sabe " +
            "qué haría el firmware.\n\n" +
            $"Si lo activas, siguen valiendo las protecciones: ventiladores al 100 % a {FanGuard.MaxCpuTempManual} °C de CPU o " +
            $"{FanGuard.MaxGpuTempManual} °C de GPU, y vuelta a automático al salir y si Coolant se cuelga. Si algo va raro, pulsa Automático o cierra Coolant.\n\n" +
            "¿Activar el modo Manual y las curvas en este portátil?",
            "Coolant: modelo no probado", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return false;
        _settings.UntestedModelFanControl = true;
        _settings.Save();
        FanWatchdog.Log($"coolant: el usuario activa el control manual en un modelo no probado ({ModelSupport.ModelName ?? "desconocido"})");
        return true;
    }

    /// <summary>Guarda en settings.json la última velocidad o curva elegida (solo si cambió, para no escribir el disco cada vez).</summary>
    private void RememberFanChoice(int? percent, string? curve)
    {
        bool changed = false;
        if (percent is int p && p != _settings.FanPercent) { _settings.FanPercent = p; changed = true; }
        if (curve is not null && curve != _settings.FanCurve) { _settings.FanCurve = curve; changed = true; }
        if (changed) _settings.Save();
    }

    /// <summary>
    /// Curva personalizada del editor: se guarda en curvas.json (salvo que el archivo tenga errores: entonces no se
    /// sobrescribe lo que el usuario escribió a mano) y, si los ventiladores van con esa curva, se aplica ya.
    /// </summary>
    private void OnCurveEdited(CurveSet set)
    {
        int i = _curveSets.FindIndex(c => c.Name == set.Name);
        if (i >= 0) _curveSets[i] = set; else _curveSets.Add(set);
        if (_curveLoadError is not null)
            Notify("curvas.json tiene errores, así que no lo sobrescribo: la curva personalizada solo dura hasta cerrar Coolant.", ToolTipIcon.Warning);
        else if (CurveStore.Save(_curveSets) is string err)
            Notify($"No se pudo guardar curvas.json: {err}", ToolTipIcon.Warning);
        FanWatchdog.Log($"coolant: curva {set.Name} editada: CPU {Describe(set.Cpu)}; GPU {Describe(set.Gpu)}");
        // Con una curva en marcha (o en pausa), la nueva toma el relevo sin escribir nada ahora: en la siguiente lectura
        // la curva va hacia los valores nuevos con los mismos pasos de siempre (sube 10 puntos, baja 3), y si estaba
        // en pausa por temperatura sigue en pausa.
        if (_curves.Active is not null)
        {
            _curves.Replace(set);
            RememberFanChoice(null, set.Name);
        }

        static string Describe(FanCurve c) => string.Join(" ", c.Points.Select(p => $"{p.Temp}°/{p.Percent}%"));
    }

    private bool? ReadBatteryLimit()
    {
        try { return _battery?.GetLimit80(); }
        catch (Exception ex) { FanWatchdog.LogError("coolant: no se pudo leer el límite de carga", ex); return null; }
    }

    private void ShowBatteryLimit(bool? limit80)
    {
        _form.SetBatteryLimitUi(limit80);
        _batteryItem.Text = limit80 == false ? "Limitar carga al 80 %" : "Carga al 100 % (quitar límite)";
    }

    private void OnBatteryLimitRequested(bool limit80)
    {
        bool ok;
        try { ok = _battery?.SetLimit80(limit80) ?? false; }
        catch (Exception ex) { FanWatchdog.LogError("coolant: no se pudo cambiar el límite de carga", ex); ok = false; }
        if (!ok) Notify("No se pudo cambiar el límite de carga.", ToolTipIcon.Warning);
        else Notify(limit80 ? "Carga limitada al 80 %." : "Cargando hasta el 100 %.", ToolTipIcon.Info);
        ShowBatteryLimit(ReadBatteryLimit());
    }

    private void UpdateInterval() =>
        _timer.Interval = _form.Visible || _fans.ManualActive || _curves.Active is not null || _yieldingToNitroSense ? FastMs : SlowMs;

    /// <summary>
    /// Una lectura. Las del temporizador van en otro hilo (<see cref="StartRead"/>): con la ventana abierta son 6 consultas
    /// al firmware, unos 70 ms, y en el hilo de la interfaz congelaban la animación cada 2 s (las turbinas daban un
    /// tirón justo al llegar cada temperatura). Con <paramref name="sync"/> se lee aquí mismo: al arrancar y al abrir la
    /// ventana, para que el primer fotograma ya tenga datos (aún no hay nada animándose).
    /// </summary>
    private void Refresh(bool sync = false)
    {
        if (_exiting) return;
        if (!sync && _readWork is { IsCompleted: false })
        {
            _readAgain = true; // al terminar la que está en marcha se lanza otra
            CheckStuckRead();
            return;
        }
        // Convivencia: mientras la ventana de NitroSense esté abierta, Coolant se aparta del todo. Le deja los
        // ventiladores al firmware y deja de leer WMI. En las pruebas del 2026-12-07, NitroSense se quedaba en
        // blanco con los ventiladores en manual, y se congelaba si Coolant leía a la vez (los dos usan los
        // mismos métodos del firmware).
        bool nsOpen = ScanProcesses();
        if (nsOpen)
        {
            _heartbeat.Set(); // en pausa por NitroSense no hay lecturas; Coolant sigue respondiendo
            if (!_yieldingToNitroSense)
            {
                _yieldingToNitroSense = true;
                _advisor.Pause();
                if (_curves.Active is not null) _curves.Pause();
                if (_fans.ManualActive) _fans.RestoreAuto();
                if (_curves.Active is null) _form.SetFanManualUi(_fans.ManualActive);
                UpdateInterval();
                _tray.Text = "Coolant: en pausa mientras NitroSense está abierto";
                _heat.Reset(); // sin lecturas: gota normal, no un color viejo
                UpdateTrayIcon();
                if (_curves.Active is not null) _form.SetCurveInfo("en pausa (NitroSense abierto)", paused: true);
                _form.ClearSensors("NitroSense está abierto: Coolant no lee nada hasta que lo cierres.");
                Notify(_fans.ManualActive
                    ? "NitroSense está abierto y no he podido devolver los ventiladores a automático. Lo sigo intentando."
                    : "NitroSense está abierto: Coolant se aparta (ventiladores en automático) hasta que lo cierres.",
                    _fans.ManualActive ? ToolTipIcon.Warning : ToolTipIcon.Info);
            }
            else if (_fans.ManualActive && _fans.RestoreAuto()) // no se pudo a la primera, y aquí nadie mira la temperatura
            {
                FanWatchdog.Log("coolant: ventiladores en automático (NitroSense abierto), tras reintentarlo");
                if (_curves.Active is null) _form.SetFanManualUi(false);
            }
            RecordBlackBox(null, BlackBox.FlagNitroSense);
            return;
        }
        if (_yieldingToNitroSense)
        {
            _yieldingToNitroSense = false;
            _returnedFromNitroSense = true; // lo atiende la primera lectura que se aplique
        }

        // Con la ventana cerrada basta con las temperaturas (y el modo de ventiladores si Coolant los
        // controla): menos consultas al firmware.
        var request = new ReadRequest(++_readSeq, AcerWmi.WriteCount, _form.Visible, _fans.ManualActive || _curves.Active is not null);
        if (sync) ApplyReading(request, ReadFirmware(_wmi, request));
        else StartRead(request);
    }

    private readonly record struct ReadRequest(int Seq, int Writes, bool Full, bool FanModes);

    /// <summary>
    /// Lee en un hilo del sistema y vuelve al de la interfaz para aplicar la lectura. El hilo de lectura usa su propia
    /// conexión WMI (<see cref="_reader"/>); las dos comparten el cerrojo de <see cref="AcerWmi"/>, así que nunca hay dos
    /// consultas al firmware a la vez. Nunca lanza: los errores llegan como resultado.
    /// </summary>
    private void StartRead(ReadRequest request)
    {
        _readStartedAt = Stopwatch.GetTimestamp();
        _readWork = Task.Run(() =>
        {
            var result = ReadFirmware(null, request);
            try { if (!_exiting) _form.BeginInvoke(() => OnReadDone(request, result)); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { } // saliendo
        });
    }

    private void OnReadDone(ReadRequest request, (SensorSnapshot? Snapshot, Exception? Error) result)
    {
        ApplyReading(request, result);
        if (_readAgain && !_exiting)
        {
            _readAgain = false;
            Refresh();
        }
    }

    /// <param name="wmi">null = la conexión del hilo de lectura (se abre la primera vez).</param>
    private (SensorSnapshot? Snapshot, Exception? Error) ReadFirmware(AcerWmi? wmi, ReadRequest request)
    {
        try
        {
            wmi ??= _reader ??= AcerWmi.TryOpen() ?? throw new InvalidOperationException("No se pudo abrir WMI en el hilo de lectura.");
            return (request.Full ? wmi.ReadAll() : wmi.ReadLight(request.FanModes), null);
        }
        catch (Exception ex) { return (null, ex); }
    }

    /// <summary>
    /// Si una lectura lleva más de 10 s sin volver, el firmware no responde: se apunta (registro y caja negra). Mientras
    /// tanto no llega el latido al vigilante, que a los 15 s vuelve los ventiladores a automático si iban en manual,
    /// igual que cuando la lectura se hacía en el hilo de la interfaz y lo congelaba todo.
    /// </summary>
    private void CheckStuckRead()
    {
        double secs = Stopwatch.GetElapsedTime(_readStartedAt).TotalSeconds;
        if (secs < 10) return;
        if (!_readStuck)
        {
            _readStuck = true;
            FanWatchdog.Log($"coolant: una lectura del firmware lleva {secs:F0} s sin volver");
            _tray.Text = "Coolant: el firmware no responde";
            _heat.Update(null, null, alert: true);
            UpdateTrayIcon();
            _form.ClearSensors("El firmware no responde: no hay temperaturas ni RPM de ahora. Coolant lo sigue intentando.");
        }
        RecordBlackBox(null, BlackBox.FlagReadError);
    }

    private void ApplyReading(ReadRequest request, (SensorSnapshot? Snapshot, Exception? Error) result)
    {
        if (_exiting || _suspended || _yieldingToNitroSense || request.Seq < _appliedSeq) return;
        // Si se escribió algo (perfil, ventiladores) mientras se leía, la lectura puede traer el estado de antes: se
        // descarta y se lee otra vez.
        if (AcerWmi.WriteCount != request.Writes)
        {
            _readAgain = true;
            return;
        }
        _appliedSeq = request.Seq;
        // Al abrir la ventana se lee aparte: si esa lectura falla porque la otra sigue atascada, aún no ha vuelto nada.
        if (_readStuck && result.Error is not FirmwareBusyException)
        {
            _readStuck = false;
            FanWatchdog.Log($"coolant: el firmware vuelve a responder (la lectura tardó {Stopwatch.GetElapsedTime(_readStartedAt).TotalSeconds:F0} s)");
        }
        if (result.Snapshot is not { } s)
        {
            _tray.Text = "Coolant: error de lectura";
            _heat.Update(null, null, alert: true);
            UpdateTrayIcon();
            // Se apunta el primero con su traza y luego solo el 10.º, el 100.º..., para que un firmware que no responde
            // durante horas no llene el registro.
            int n = ++_readErrors;
            // Un fallo suelto no borra lo de hace 2 s; dos seguidos, o datos de antes de cerrar la ventana, sí.
            if (n >= 2 || DateTime.UtcNow - _lastPainted > TimeSpan.FromSeconds(5))
                _form.ClearSensors("Coolant no consigue leer el firmware: no hay temperaturas ni RPM de ahora. Lo sigue intentando.");
            if (n == 1) FanWatchdog.LogError("coolant: error de lectura", result.Error ?? new InvalidOperationException("sin datos"));
            else if (IsPowerOfTen(n)) FanWatchdog.Log($"coolant: {n} errores de lectura seguidos ({result.Error?.GetType().Name}: {result.Error?.Message})");
            // Sin lectura no hay latido: si esto sigue, el vigilante vuelve los ventiladores a automático a los 15 s por su
            // cuenta. Coolant no espera tanto, porque sin temperaturas no puede vigilar nada. (Si el firmware no acepta la
            // vuelta a automático, se reintenta en cada error, avisando solo la primera vez.)
            if (n >= ReadErrorsToAuto && _fans.ManualActive) ReturnToAutoWithoutReadings(firstTime: !_blindAutoDone);
            RecordBlackBox(null, BlackBox.FlagReadError); // si el firmware deja de responder, que quede anotado
            return;
        }
        _heartbeat.Set(); // solo con una lectura de verdad: Coolant está vivo *y* ve las temperaturas
        if (_readErrors > 0)
        {
            FanWatchdog.Log($"coolant: lecturas normales otra vez, tras {_readErrors} error(es) seguidos");
            _readErrors = 0;
            _blindAutoDone = false;
        }
        bool justReturned = _returnedFromNitroSense;
        _returnedFromNitroSense = false;

        bool curve = _curves.Active is not null;
        bool notified = false;
        if (justReturned) { _ecHang.ResetTimers(); _cpuLoad.Sample(); }
        else CheckEcHang(s);
        if (justReturned)
        {
            UpdateInterval();
            Notify(curve ? "NitroSense cerrado: vuelve la curva." : "NitroSense cerrado: Coolant vuelve a leer.", ToolTipIcon.Info);
            notified = true;
        }

        if (_fans.SyncWithFirmware(s))
        {
            if (!curve) _form.SetFanManualUi(false);
            UpdateInterval();
            if (!curve || !_curveAutoNotified)
                Notify(curve ? "Los ventiladores han vuelto a automático; la curva queda en pausa."
                             : "Los ventiladores han vuelto a automático.", ToolTipIcon.Info);
            _curveAutoNotified |= curve;
            notified = true;
        }

        var guard = _fans.CheckTemperatures(s, ecSuspected: _ecHang.Suspected);
        if (guard is ManualTempCheck.Result.TooHot or ManualTempCheck.Result.Unknown)
        {
            // En el límite los ventiladores van al 100 % y siguen en manual; automático solo si el firmware no dejó
            // ponerlo o si falta una temperatura.
            bool boosted = guard == ManualTempCheck.Result.TooHot && _fans.AtLimit; // false si el 100 % no se pudo poner
            if (!_fans.ManualActive)
            {
                if (!curve) _form.SetFanManualUi(false);
                UpdateInterval();
            }
            string why = guard == ManualTempCheck.Result.TooHot
                ? $"Temperatura alta (CPU {Fmt(s.CpuTemp)} °C, GPU {Fmt(s.GpuTemp)} °C)"
                : "El firmware no da la temperatura";
            if (guard == ManualTempCheck.Result.Unknown)
                FanWatchdog.Log($"coolant: sin temperatura en manual (CPU {Fmt(s.CpuTemp)}, GPU {Fmt(s.GpuTemp)}): vuelta a automático");
            else
                FanWatchdog.Log($"coolant: límite de temperatura (CPU {Fmt(s.CpuTemp)}, GPU {Fmt(s.GpuTemp)}): " +
                                (boosted ? "ventiladores al 100 %"
                                 : _fans.ManualActive ? "no se pudo poner el 100 % ni volver a automático; se reintenta"
                                 : "no se pudo poner el 100 %, vuelta a automático"));
            // Con carga fuerte esto pasa a menudo (la CPU llega a 90-99 °C en ráfagas al abrir un juego), así que con
            // curva solo se avisa la primera vez. Ver docs/curvas.md.
            if (!curve || !_curveAutoNotified)
                Notify(boosted
                        ? $"{why}: ventiladores al 100 % hasta que la CPU baje de {ManualTempCheck.ReleaseCpuTemp} °C y la GPU de {ManualTempCheck.ReleaseGpuTemp} °C." +
                          (curve ? " No volveré a avisar de esto mientras siga la curva." : "")
                        : _fans.ManualActive ? $"{why} y el firmware no deja cambiar los ventiladores. Lo sigo intentando: baja la carga o apaga."
                        : $"{why}: ventiladores en automático." +
                          (curve ? " La curva sigue cuando baje; no volveré a avisar de esto mientras siga la curva." : ""),
                    ToolTipIcon.Warning);
            _curveAutoNotified |= curve;
            notified = true;
        }
        else if (guard == ManualTempCheck.Result.Cooled)
        {
            FanWatchdog.Log($"coolant: bajó del límite (CPU {Fmt(s.CpuTemp)}, GPU {Fmt(s.GpuTemp)}): " +
                            (_fans.ManualActive ? "vuelve la velocidad de antes" : "no se pudo, vuelta a automático"));
            if (!_fans.ManualActive)
            {
                if (!curve) _form.SetFanManualUi(false);
                UpdateInterval();
                Notify("No se pudo volver a la velocidad de antes: ventiladores en automático.", ToolTipIcon.Warning);
                notified = true;
            }
        }

        switch (_curves.Tick(s))
        {
            case FanCurveController.Change.Paused when !notified:
                Notify("Falta una temperatura: ventiladores en automático y la curva en pausa.", ToolTipIcon.Warning);
                break;
            case FanCurveController.Change.Resumed:
                break; // en silencio: el texto junto a la curva ya lo muestra
            case FanCurveController.Change.Failed:
                _form.SetFanManualUi(_fans.ManualActive);
                UpdateInterval();
                Notify($"No se pudo aplicar la curva. {FansAfterFailure()}", ToolTipIcon.Warning);
                break;
        }
        if (_curves.Active is not null)
            _form.SetCurveInfo(_curves.Paused ? "en pausa (automático)"
                : _fans.AtLimit ? "al 100 % (límite de temperatura)"
                : $"CPU {_curves.CpuPercent} % · GPU {_curves.GpuPercent} %", _curves.Paused);

        // NotifyIcon.Text admite como máximo 63 caracteres
        string tip = _ecHang.Suspected ? "Coolant: el EC parece colgado. Apaga del todo." : $"CPU {Fmt(s.CpuTemp)}°C · GPU {Fmt(s.GpuTemp)}°C · {ProfileName(_lastProfile = s.Profile ?? _lastProfile)}";
        _tray.Text = tip.Length > 63 ? tip[..63] : tip;
        _heat.Update(s.CpuTemp, s.GpuTemp, alert: _ecHang.Suspected);
        UpdateTrayIcon(s);

        RecordBlackBox(s, request.Full ? BlackBox.FlagFull : (byte)0);
        UpdateSuggestion(s);
        // Una lectura ligera (sin RPM ni perfil) no se pinta: si la ventana se acaba de abrir, ya leyó la suya.
        if (request.Full && _form.Visible)
        {
            _form.UpdateSensors(s);
            _lastPainted = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// Caja negra: una línea con lo que esta lectura ya trae (temperaturas; RPM y perfil solo si fue completa, con la
    /// ventana abierta), el uso de CPU que ya se calculó para el detector de EC, la RAM (una llamada a Windows) y lo que
    /// hacía Coolant. Ninguna consulta al firmware. Sin lectura (NitroSense abierto o error de WMI) se anota solo el estado.
    /// </summary>
    private void RecordBlackBox(SensorSnapshot? s, byte flags)
    {
        if (!_settings.BlackBox) return;
        byte mode = _curves.Active is not null ? (_curves.Paused ? BlackBox.FanCurvePaused : BlackBox.FanCurve)
                  : _fans.ManualActive ? BlackBox.FanManual : BlackBox.FanAuto;
        int? percent = _fans.AtLimit && mode is BlackBox.FanCurve or BlackBox.FanManual ? 100 : mode switch
        {
            BlackBox.FanCurve => Math.Max(_curves.CpuPercent, _curves.GpuPercent),
            BlackBox.FanManual => _settings.FanPercent,
            _ => null,
        };
        bool full = s is not null && (flags & BlackBox.FlagFull) != 0;
        if (_ecHang.Suspected) flags |= BlackBox.FlagEcSuspect;
        bool due = _blackBox.Sample(DateTime.UtcNow, s?.CpuTemp, s?.GpuTemp, s is null ? null : _lastCpuLoad,
            SystemStats.RamPercentNow(), full ? s?.CpuFanRpm : null, full ? s?.GpuFanRpm : null,
            full && s?.Profile is PerformanceProfile p ? (byte)p : null, mode, percent, flags);
        if (due) _blackBox.FlushInBackground();
    }

    private void OnSessionEnding(object? sender, Microsoft.Win32.SessionEndingEventArgs e) => _blackBox.Flush(closeBucket: true);
    private void OnProcessExit(object? sender, EventArgs e) => _blackBox.Dispose();

    /// <summary>Historial a CSV en Documentos (para mirarlo en Excel o pasárselo a quien ayude a diagnosticar).</summary>
    private void ExportHistory()
    {
        var rows = _blackBox.ReadAll();
        if (rows.Count == 0) { Notify("La caja negra aún no tiene nada anotado.", ToolTipIcon.Info); return; }
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            $"coolant-historial-{DateTime.Now:yyyy-MM-dd-HHmm}.csv");
        try
        {
            File.WriteAllText(path, HistoryCsv.Build(rows, p => ProfileName((PerformanceProfile)p)), new System.Text.UTF8Encoding(true));
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{path}\"") { UseShellExecute = false })?.Dispose();
            Notify($"Historial exportado: {Path.GetFileName(path)} (en Documentos).", ToolTipIcon.Info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Notify($"No se pudo exportar el historial: {ex.Message}", ToolTipIcon.Warning);
        }
    }

    /// <summary>
    /// EC colgado: aviso en pantalla (y repetido cada 15 min mientras dure) y, con curva, la velocidad no baja.
    /// En manual Coolant ya no la baja solo; FanGuard no saltará porque lee el mismo sensor. No hay escritura nueva:
    /// no se fuerza nada al firmware, solo se deja de bajar y se avisa.
    /// </summary>
    private void CheckEcHang(SensorSnapshot s)
    {
        var now = DateTime.Now;
        _lastCpuLoad = _cpuLoad.Sample();
        switch (_ecHang.Update(s, _lastCpuLoad, _fans.ManualActive, now))
        {
            case EcHangDetector.Change.Suspected:
                _curves.HoldSpeed = true;
                _blackBox.FlushInBackground(); // que quede en disco lo de antes del aviso
                FanWatchdog.Log($"coolant: EC sospechoso de estar colgado: {_ecHang.Reason}");
                _form.SetEcWarning(EcWarningText());
                Notify(EcWarningText(), ToolTipIcon.Warning);
                _ecNextNotify = now + EcRenotify;
                break;
            case EcHangDetector.Change.Cleared:
                _curves.HoldSpeed = false;
                FanWatchdog.Log("coolant: el EC vuelve a dar valores normales");
                _form.SetEcWarning(null);
                Notify("El controlador del portátil vuelve a dar temperaturas normales.", ToolTipIcon.Info);
                break;
            case EcHangDetector.Change.None when _ecHang.Suspected && now >= _ecNextNotify:
                Notify(EcWarningText(), ToolTipIcon.Warning);
                _ecNextNotify = now + EcRenotify;
                break;
        }
    }

    private string EcWarningText() =>
        $"El controlador del portátil (EC) parece colgado: {_ecHang.Reason}. Las temperaturas y los ventiladores no son " +
        "fiables y la protección de Coolant no puede actuar. Guarda tu trabajo y apaga el portátil del todo " +
        "(Apagar, no Reiniciar)." +
        (_curves.Active is not null ? " Mientras tanto, la curva no bajará la velocidad." : "");

    /// <summary>
    /// Animación de arranque encima de la ventana, que ya está abierta y lista debajo: el tiempo de arranque que se
    /// muestra no la incluye. Al terminar apunta en coolant.log cuánto costó, para comprobar que no retrasa nada.
    /// </summary>
    private void PlaySplash(Stopwatch startup)
    {
        if (!_settings.StartupAnimation || !SplashForm.AnimationsEnabled()) return;
        double window = startup.Elapsed.TotalMilliseconds;
        long before = PrivateMb();
        var splash = new SplashForm(_form);
        splash.Finished += () =>
        {
            double secs = splash.Elapsed.TotalSeconds;
            FanWatchdog.Log($"arranque: ventana a {window:F0} ms; animación: primer fotograma a +{splash.FirstFrame?.TotalMilliseconds ?? -1:F0} ms, " +
                            $"{splash.Frames} fotogramas en {secs:F1} s ({splash.Frames / Math.Max(secs, .001):F0}/s), " +
                            $"RAM privada {before} MB antes, {PrivateMb()} MB al terminar");
        };
        splash.Show();
    }

    private static long PrivateMb()
    {
        using var me = Process.GetCurrentProcess();
        return me.PrivateMemorySize64 / (1024 * 1024);
    }

    /// <summary>
    /// Pone la gota de la bandeja que toca: la de color con la ventana cerrada (si la opción está activa) y la normal con
    /// la ventana abierta. Solo llama a Windows si cambia, o sea, al cruzar una franja (unas pocas veces por hora).
    /// </summary>
    private void UpdateTrayIcon(SensorSnapshot? s = null)
    {
        var want = _settings.TrayHeatIcon && !_form.Visible ? _heat.Current : UI.TrayHeat.Level.Normal;
        if (want == _trayShown || _exiting) return;
        _tray.Icon = AppIcon.ForHeat(want);
        FanWatchdog.Log($"bandeja: gota {HeatName(want)}" + (s is { } r ? $" (CPU {Fmt(r.CpuTemp)} °C, GPU {Fmt(r.GpuTemp)} °C)" : ""));
        _trayShown = want;
    }

    private static string HeatName(UI.TrayHeat.Level level) => level switch
    {
        UI.TrayHeat.Level.Warm => "templada",
        UI.TrayHeat.Level.Hot => "caliente",
        UI.TrayHeat.Level.Critical => "muy caliente",
        UI.TrayHeat.Level.Alert => "de alerta",
        _ => "normal",
    };

    private void ShowForm()
    {
        _form.Show();
        _form.Activate();
        Refresh(sync: true); // antes del primer fotograma, para que no se vean datos viejos deslizándose
    }

    private void ShowSettings()
    {
        _form.ShowSettings(); // antes de mostrarla, para que no se vea un momento la pestaña anterior
        ShowForm();
    }

    private void ToggleForm()
    {
        if (_form.Visible) _form.Hide(); else ShowForm();
    }

    protected override void ExitThreadCore()
    {
        _exiting = true;
        // Si hay una lectura en marcha, se espera un poco (comparte cerrojo con la vuelta a automático de FanGuard).
        bool readDone = true;
        try { readDone = _readWork?.Wait(1500) ?? true; } catch (AggregateException) { }
        if (readDone) _reader?.Dispose();
        _power.Dispose();
        _resumeDelay.Stop();
        _timer.Stop();
        _batteryHotkey?.Dispose();
        _statsTimer.Stop();
        _hookRefresh.Stop();
        FanWatchdog.Log(CallStats.TakeSummary());
        Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        _blackBox.Dispose(); // escribe lo pendiente
        _heartbeat.Dispose();
        _learnTimeout.Stop();
        _nitroKey.Dispose();
        _showWait.Unregister(null);
        _exitWait.Unregister(null);
        _exitSignal.Dispose();
        _osd.Dispose();
        _fans.Dispose(); // vuelve a automático si estaba en manual
        _battery?.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _form.AllowClose = true;
        _form.Close();
        base.ExitThreadCore();
    }

    internal static string Fmt(int? v) => v?.ToString() ?? "–";

    internal static string ProfileName(PerformanceProfile? p) => p switch
    {
        PerformanceProfile.Quiet => "Silencioso",
        PerformanceProfile.Balanced => "Equilibrado",
        PerformanceProfile.Performance => "Rendimiento",
        PerformanceProfile.Turbo => "Turbo",
        PerformanceProfile.Eco => "Eco",
        _ => "?",
    };
}
