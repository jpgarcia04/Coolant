using System.Diagnostics;
using Coolant.Hardware;

namespace Coolant;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var startup = Stopwatch.StartNew();

        using var mutex = new Mutex(true, @"Local\Coolant.SingleInstance", out bool first);
        if (!first) return; // ya hay una instancia abierta

        ApplicationConfiguration.Initialize();

        var wmi = AcerWmi.TryOpen();
        if (wmi is null)
        {
            MessageBox.Show(
                "No encuentro la interfaz WMI de Acer (AcerGamingFunction).\n" +
                "¿Estás en un Acer compatible y con permisos de administrador?",
                "Coolant", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var battery = BatteryWmi.TryOpen(); // null si este equipo no tiene BatteryControl
        using (wmi)
        {
            Application.Run(new TrayContext(wmi, battery, startup));
        }
    }
}
