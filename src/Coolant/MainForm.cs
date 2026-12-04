using System.Diagnostics;
using Coolant.Hardware;

namespace Coolant;

/// <summary>Ventana mínima: sensores, perfil y métricas propias (RAM, tiempo de arranque).</summary>
internal sealed class MainForm : Form
{
    private readonly Label _cpu = MakeValue();
    private readonly Label _gpu = MakeValue();
    private readonly Label _fanCpu = MakeValue();
    private readonly Label _fanGpu = MakeValue();
    private readonly Label _profile = MakeValue();
    private readonly Label _self = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 12, 0, 0) };
    private TimeSpan _startup;

    public bool AllowClose { get; set; }

    public MainForm()
    {
        Text = "Coolant";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        Font = new Font("Segoe UI", 10f);

        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        AddRow(grid, "CPU", _cpu);
        AddRow(grid, "GPU", _gpu);
        AddRow(grid, "Ventilador CPU", _fanCpu);
        AddRow(grid, "Ventilador GPU", _fanGpu);
        AddRow(grid, "Perfil", _profile);
        grid.Controls.Add(_self);
        grid.SetColumnSpan(_self, 2);
        Controls.Add(grid);
    }

    public void SetStartupTime(TimeSpan t) => _startup = t;

    public void UpdateSensors(SensorSnapshot s)
    {
        _cpu.Text = $"{TrayContext.Fmt(s.CpuTemp)} °C";
        _gpu.Text = $"{TrayContext.Fmt(s.GpuTemp)} °C";
        _fanCpu.Text = $"{TrayContext.Fmt(s.CpuFanRpm)} RPM";
        _fanGpu.Text = $"{TrayContext.Fmt(s.GpuFanRpm)} RPM";
        _profile.Text = TrayContext.ProfileName(s.Profile);

        using var me = Process.GetCurrentProcess();
        _self.Text = $"Coolant: {me.PrivateMemorySize64 / (1024 * 1024)} MB privados · " +
                     $"{me.WorkingSet64 / (1024 * 1024)} MB working set · arranque {_startup.TotalMilliseconds:F0} ms";
    }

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

    private static void AddRow(TableLayoutPanel grid, string name, Label value)
    {
        grid.Controls.Add(new Label { Text = name, AutoSize = true, Margin = new Padding(0, 4, 24, 4) });
        grid.Controls.Add(value);
    }
}
