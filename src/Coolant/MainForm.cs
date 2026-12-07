using System.Diagnostics;
using Coolant.Hardware;

namespace Coolant;

/// <summary>
/// Ventana: sensores, perfil, ventiladores y métricas propias (RAM, tiempo de arranque).
/// Solo interfaz: las acciones salen por eventos y las aplica TrayContext.
/// </summary>
internal sealed class MainForm : Form
{
    private static readonly (PerformanceProfile Profile, string Name)[] Profiles =
    [
        (PerformanceProfile.Eco, "Eco"),
        (PerformanceProfile.Quiet, "Silencioso"),
        (PerformanceProfile.Balanced, "Equilibrado"),
        (PerformanceProfile.Performance, "Rendimiento"),
        (PerformanceProfile.Turbo, "Turbo"),
    ];

    private readonly Label _cpu = MakeValue();
    private readonly Label _gpu = MakeValue();
    private readonly Label _fanCpu = MakeValue();
    private readonly Label _fanGpu = MakeValue();
    private readonly Label _fanMode = MakeValue();
    private readonly Label _self = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 12, 0, 0) };
    private readonly Dictionary<PerformanceProfile, RadioButton> _profileButtons = new();
    private readonly RadioButton _fanAuto = new() { Text = "Automático", AutoSize = true, Appearance = Appearance.Button, Checked = true };
    private readonly RadioButton _fanManual = new() { Text = "Manual", AutoSize = true, Appearance = Appearance.Button };
    private readonly RadioButton _fanCurve = new() { Text = "Curva", AutoSize = true, Appearance = Appearance.Button };
    private readonly ComboBox _curveSelect = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    private readonly Label _curveInfo = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(8, 6, 0, 0) };
    private readonly TrackBar _fanSpeed = new()
    {
        Minimum = AcerWmi.MinManualFanPercent, Maximum = 100, Value = 60,
        TickFrequency = 10, SmallChange = 5, LargeChange = 10, Width = 240, Enabled = false,
    };
    private readonly Label _fanSpeedLabel = new() { AutoSize = true, Text = "60 %", Margin = new Padding(8, 8, 0, 0) };
    private readonly System.Windows.Forms.Timer _speedDebounce = new() { Interval = 300 };
    private bool _updating;
    private TimeSpan _startup;

    public event Action<PerformanceProfile>? ProfileRequested;
    public event Action<bool, int>? FanRequested; // (manual, porcentaje)
    public event Action<string>? CurveRequested; // nombre de la curva
    public event Action<bool>? BatteryLimitRequested; // true = límite 80 %

    private readonly RadioButton _bat80 = new() { Text = "80 % (cuida la batería)", AutoSize = true, Appearance = Appearance.Button };
    private readonly RadioButton _bat100 = new() { Text = "100 %", AutoSize = true, Appearance = Appearance.Button };

    public bool AllowClose { get; set; }

    public MainForm(byte supportedProfiles, bool batterySupported, IEnumerable<string> curveNames)
    {
        Text = "Coolant";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        Font = new Font("Segoe UI", 10f);

        var root = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };

        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true };
        AddRow(grid, "CPU", _cpu);
        AddRow(grid, "GPU", _gpu);
        AddRow(grid, "Ventilador CPU", _fanCpu);
        AddRow(grid, "Ventilador GPU", _fanGpu);
        AddRow(grid, "Modo ventiladores", _fanMode);
        root.Controls.Add(grid);

        // Perfiles: solo los que el firmware anuncia (en el ANV15-51, sin Turbo)
        root.Controls.Add(MakeHeader("Perfil"));
        var profiles = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        foreach (var (profile, name) in Profiles)
        {
            if ((supportedProfiles & (1 << (int)profile)) == 0) continue;
            var b = new RadioButton { Text = name, AutoSize = true, Appearance = Appearance.Button, Tag = profile };
            b.CheckedChanged += (_, _) => { if (b.Checked && !_updating) ProfileRequested?.Invoke(profile); };
            _profileButtons[profile] = b;
            profiles.Controls.Add(b);
        }
        root.Controls.Add(profiles);

        // Ventiladores
        root.Controls.Add(MakeHeader("Ventiladores"));
        var fanModes = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        fanModes.Controls.Add(_fanAuto);
        fanModes.Controls.Add(_fanManual);
        fanModes.Controls.Add(_fanCurve);
        root.Controls.Add(fanModes);
        var fanSpeedRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        fanSpeedRow.Controls.Add(_fanSpeed);
        fanSpeedRow.Controls.Add(_fanSpeedLabel);
        root.Controls.Add(fanSpeedRow);
        var curveRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        curveRow.Controls.Add(_curveSelect);
        curveRow.Controls.Add(_curveInfo);
        root.Controls.Add(curveRow);
        foreach (var name in curveNames) _curveSelect.Items.Add(name);
        int defaultCurve = _curveSelect.Items.IndexOf("Equilibrada");
        if (_curveSelect.Items.Count > 0) _curveSelect.SelectedIndex = defaultCurve >= 0 ? defaultCurve : 0;
        _fanCurve.Enabled = _curveSelect.Items.Count > 0;

        _fanAuto.CheckedChanged += (_, _) => { if (_fanAuto.Checked && !_updating) FanRequested?.Invoke(false, _fanSpeed.Value); };
        _fanManual.CheckedChanged += (_, _) => { if (_fanManual.Checked && !_updating) FanRequested?.Invoke(true, _fanSpeed.Value); };
        _fanCurve.CheckedChanged += (_, _) => { if (_fanCurve.Checked && !_updating) RequestCurve(); };
        _curveSelect.SelectedIndexChanged += (_, _) => { if (_fanCurve.Checked && !_updating) RequestCurve(); };
        _fanSpeed.ValueChanged += (_, _) =>
        {
            _fanSpeedLabel.Text = $"{_fanSpeed.Value} %";
            _speedDebounce.Stop();
            _speedDebounce.Start();
        };
        _speedDebounce.Tick += (_, _) =>
        {
            _speedDebounce.Stop();
            if (_fanManual.Checked) FanRequested?.Invoke(true, _fanSpeed.Value);
        };

        // Batería
        if (batterySupported)
        {
            root.Controls.Add(MakeHeader("Carga máxima"));
            var bat = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            bat.Controls.Add(_bat80);
            bat.Controls.Add(_bat100);
            root.Controls.Add(bat);
            _bat80.CheckedChanged += (_, _) => { if (_bat80.Checked && !_updating) BatteryLimitRequested?.Invoke(true); };
            _bat100.CheckedChanged += (_, _) => { if (_bat100.Checked && !_updating) BatteryLimitRequested?.Invoke(false); };
        }

        root.Controls.Add(_self);
        Controls.Add(root);
    }

    public void SetStartupTime(TimeSpan t) => _startup = t;

    private void RequestCurve()
    {
        if (_curveSelect.SelectedItem is string name) CurveRequested?.Invoke(name);
    }

    /// <summary>Refleja el estado manual/auto sin disparar eventos (por ejemplo, tras una vuelta a auto por temperatura).</summary>
    public void SetFanManualUi(bool manual) => SetFanModeUi(manual ? FanUiMode.Manual : FanUiMode.Auto);

    public void SetFanModeUi(FanUiMode mode)
    {
        _updating = true;
        (mode switch { FanUiMode.Manual => _fanManual, FanUiMode.Curve => _fanCurve, _ => _fanAuto }).Checked = true;
        _fanSpeed.Enabled = mode == FanUiMode.Manual;
        if (mode != FanUiMode.Curve) _curveInfo.Text = "";
        _updating = false;
    }

    public void SetCurveInfo(string text) => _curveInfo.Text = text;

    public void SetBatteryLimitUi(bool? limit80)
    {
        if (limit80 is null) return;
        _updating = true;
        (limit80.Value ? _bat80 : _bat100).Checked = true;
        _updating = false;
    }

    public void UpdateSensors(SensorSnapshot s)
    {
        _cpu.Text = $"{TrayContext.Fmt(s.CpuTemp)} °C";
        _gpu.Text = $"{TrayContext.Fmt(s.GpuTemp)} °C";
        _fanCpu.Text = $"{TrayContext.Fmt(s.CpuFanRpm)} RPM";
        _fanGpu.Text = $"{TrayContext.Fmt(s.GpuFanRpm)} RPM";
        _fanMode.Text = $"CPU {FanModeName(s.FanModes.Cpu)} · GPU {FanModeName(s.FanModes.Gpu)}";

        _updating = true;
        if (s.Profile is { } p && _profileButtons.TryGetValue(p, out var b)) b.Checked = true;
        _updating = false;

        using var me = Process.GetCurrentProcess();
        _self.Text = $"Coolant: {me.PrivateMemorySize64 / (1024 * 1024)} MB privados · " +
                     $"{me.WorkingSet64 / (1024 * 1024)} MB working set · arranque {_startup.TotalMilliseconds:F0} ms";
    }

    private static string FanModeName(FanMode m) => m switch
    {
        FanMode.Auto => "auto",
        FanMode.Manual => "manual",
        FanMode.Max => "máximo",
        _ => "?",
    };

    // Cerrar con la X oculta la ventana; la app sigue en la bandeja.
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    private static Label MakeValue() => new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 10f), Text = "–" };

    private static Label MakeHeader(string text) => new()
    {
        Text = text, AutoSize = true, Font = new Font("Segoe UI Semibold", 10f), Margin = new Padding(0, 14, 0, 4),
    };

    private static void AddRow(TableLayoutPanel grid, string name, Label value)
    {
        grid.Controls.Add(new Label { Text = name, AutoSize = true, Margin = new Padding(0, 4, 24, 4) });
        grid.Controls.Add(value);
    }
}

internal enum FanUiMode { Auto, Manual, Curve }
