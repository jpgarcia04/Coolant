using System;
using System.Drawing;
using System.Windows.Forms;

namespace BancoUi;

/// <summary>Línea base: una ventana WinForms con controles normales, como la MainForm actual de Coolant.</summary>
internal static class WinFormsBaseline
{
    public static void Run()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var metrics = new Metrics("winforms");
        var sim = new SimData();
        var ctx = new ApplicationContext();
        var form = new Form { Text = "Banco de pruebas: WinForms", ClientSize = new Size(560, 520), StartPosition = FormStartPosition.CenterScreen, Font = new Font("Segoe UI", 9.5f) };

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(16), AutoSize = true };
        var values = new Label[9];
        string[] names = { "CPU", "GPU", "Uso CPU", "Uso GPU", "Ventilador CPU", "Ventilador GPU", "RAM", "Perfil", "Ventiladores" };
        for (int i = 0; i < names.Length; i++)
        {
            grid.Controls.Add(new Label { Text = names[i], AutoSize = true, Margin = new Padding(0, 4, 24, 4) });
            values[i] = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 10f), Text = "–" };
            grid.Controls.Add(values[i]);
        }
        var profiles = new FlowLayoutPanel { AutoSize = true };
        foreach (var p in new[] { "Eco", "Silencioso", "Equilibrado", "Rendimiento" })
            profiles.Controls.Add(new RadioButton { Text = p, AutoSize = true, Appearance = Appearance.Button });
        grid.Controls.Add(profiles); grid.SetColumnSpan(profiles, 2);
        var fans = new FlowLayoutPanel { AutoSize = true };
        foreach (var f in new[] { "Automático", "Manual", "Curva" })
            fans.Controls.Add(new RadioButton { Text = f, AutoSize = true, Appearance = Appearance.Button });
        fans.Controls.Add(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140, Items = { "Silenciosa", "Equilibrada", "Agresiva" } });
        grid.Controls.Add(fans); grid.SetColumnSpan(fans, 2);
        var speed = new TrackBar { Minimum = 30, Maximum = 100, Value = 60, Width = 300, TickFrequency = 10 };
        grid.Controls.Add(speed); grid.SetColumnSpan(speed, 2);
        var batt = new FlowLayoutPanel { AutoSize = true };
        batt.Controls.Add(new RadioButton { Text = "80 % (cuida la batería)", AutoSize = true, Appearance = Appearance.Button, Checked = true });
        batt.Controls.Add(new RadioButton { Text = "100 %", AutoSize = true, Appearance = Appearance.Button });
        grid.Controls.Add(batt); grid.SetColumnSpan(batt, 2);
        form.Controls.Add(grid);
        metrics.Built();
        form.Load += (_, _) => metrics.LaidOut();

        void Paint()
        {
            values[0].Text = $"{sim.Cpu:F0} °C"; values[1].Text = $"{sim.Gpu:F0} °C";
            values[2].Text = $"{sim.CpuUse:F0} %"; values[3].Text = $"{sim.GpuUse:F0} %";
            values[4].Text = $"{sim.CpuRpm:F0} rpm"; values[5].Text = $"{sim.GpuRpm:F0} rpm";
            values[6].Text = $"{sim.Ram:F0} %"; values[7].Text = "Rendimiento"; values[8].Text = "Curva Equilibrada";
        }
        Paint();

        var data = new Timer { Interval = 500 };
        data.Tick += (_, _) => { sim.Step(); Paint(); };
        data.Start();

        form.Shown += (_, _) =>
        {
            form.Update(); // que el primer pintado termine antes de medir
            metrics.FirstFrame();
            int second = 0;
            var clock = new Timer { Interval = 1000 };
            clock.Tick += (_, _) =>
            {
                switch (metrics.Tick(++second))
                {
                    case Step.CloseWindow:
                        data.Stop(); data.Dispose();
                        form.Close(); form.Dispose(); form = null;
                        break;
                    case Step.Finish:
                        clock.Stop();
                        string summary = metrics.Save();
                        if (!Program.Auto) MessageBox.Show(summary, "Banco de pruebas");
                        ctx.ExitThread();
                        break;
                }
            };
            clock.Start();
        };
        form.Show();
        Application.Run(ctx);
    }
}
