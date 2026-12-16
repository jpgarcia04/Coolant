using System.Diagnostics;
using System.Drawing.Imaging;
using System.Reflection;
using System.Text;
using Coolant;
using Coolant.Platform;

// Banco de la pestaña Procesos. Uso: BancoProcesos.exe <carpeta de salida>
// Escribe resultados.md y capturas (procesos-1080.png, procesos-860.png). No toca el hardware.
static class Banco
{
    static readonly StringBuilder Out = new();
    static string _dir = ".";

    [STAThread]
    static void Main(string[] args)
    {
        _dir = args.Length > 0 ? args[0] : ".";
        Directory.CreateDirectory(_dir);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            RawLoop();
            Window();
        }
        catch (Exception ex) { Out.AppendLine("\n**Error:** " + ex); }
        File.WriteAllText(Path.Combine(_dir, "resultados.md"), Out.ToString());
    }

    static long PrivateKb() { using var me = Process.GetCurrentProcess(); return me.PrivateMemorySize64 / 1024; }
    static TimeSpan Cpu() { using var me = Process.GetCurrentProcess(); return me.TotalProcessorTime; }

    /// <summary>Lectura + ventanas + agrupar, en bucle: cuánto tarda cada lectura de la pestaña.</summary>
    static void RawLoop()
    {
        using var t = new ProcessTable();
        var g = new AppGrouper(Environment.ProcessorCount, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        var clock = Stopwatch.StartNew();
        var times = new List<double>();
        AppSnapshot? snap = null;
        for (int i = 0; i < 101; i++)
        {
            var sw = Stopwatch.StartNew();
            t.Sample();
            t.RefreshWindows();
            snap = g.Update(t.Samples, clock.Elapsed.Ticks, t.HasWindow, t.PathOf, t.Describe, null, AppSort.Memory, 15);
            times.Add(sw.Elapsed.TotalMilliseconds);
            Thread.Sleep(20);
        }
        var warm = times.Skip(1).OrderBy(x => x).ToList();
        Out.AppendLine("## Lectura de procesos (sin interfaz)");
        Out.AppendLine($"- Procesos en el equipo: {t.Samples.Count}; buffer {t.BufferBytes / 1024} KB; {Environment.ProcessorCount} procesadores lógicos");
        Out.AppendLine($"- Primera lectura (fría): {times[0]:F2} ms");
        Out.AppendLine($"- 100 lecturas: mediana {warm[warm.Count / 2]:F2} ms, p95 {warm[(int)(warm.Count * .95)]:F2} ms, máx {warm[^1]:F2} ms");
        Out.AppendLine($"- Apps que saldrían ({snap!.Apps.Count}): " + string.Join(", ", snap.Apps.Select(a => $"{a.Name} ({a.Count}) {a.PrivateBytes / 1048576} MB")));
        Out.AppendLine($"- Escondidos: {snap.HiddenCount} procesos, {snap.HiddenBytes / 1048576} MB");
        Out.AppendLine();
    }

    /// <summary>La ventana real, sin TrayContext (sin firmware): Ventiladores frente a Procesos, 40 s cada una.</summary>
    static void Window()
    {
        var form = new MainForm(0b1111, true, []);
        form.HistorySource = (ref Coolant.History.BlackBoxRecord[]? b) => 0;
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(0, 0);
        form.ClientSize = new Size(1080, 900);
        var show = typeof(MainForm).GetMethod("ShowPage", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var pageType = typeof(MainForm).GetNestedType("Page", BindingFlags.NonPublic)!;
        void Page(string name) => show.Invoke(form, [Enum.Parse(pageType, name)]);

        form.Shown += async (_, _) =>
        {
            try
            {
                Page("Fans");
                await Task.Delay(5000);
                (TimeSpan cpu, long kb) Measure() => (Cpu(), PrivateKb());
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                var a0 = Measure(); var w0 = Stopwatch.StartNew();
                await Task.Delay(40000);
                var a1 = Measure(); double fansCpu = 100 * (a1.cpu - a0.cpu).TotalSeconds / w0.Elapsed.TotalSeconds;

                Page("Processes");
                await Task.Delay(5000);
                var b0 = Measure(); var w1 = Stopwatch.StartNew();
                await Task.Delay(40000);
                var b1 = Measure(); double procCpu = 100 * (b1.cpu - b0.cpu).TotalSeconds / w1.Elapsed.TotalSeconds;
                Snap(form, "procesos-1080.png");
                // Tarjeta «Apps» del Inicio: en el runner la pantalla es baja y no cabría, así que se dibuja aparte.
                var procs = typeof(MainForm).GetField("_processes", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(form)!;
                using (var bmp = new Bitmap(1040, (int)Coolant.UI.ProcessesPage.CardHeight(8)))
                using (var g = Graphics.FromImage(bmp))
                using (var dummy = new Coolant.UI.DrawnPanel((_, _, _) => { }))
                {
                    Coolant.UI.Gfx.HighQuality(g);
                    ((Coolant.UI.ProcessesPage)procs).DrawCard(g, new RectangleF(0, 0, bmp.Width, bmp.Height), dummy, 8);
                    bmp.Save(Path.Combine(_dir, "tarjeta-inicio.png"), ImageFormat.Png);
                }

                form.ClientSize = new Size(860, 640); // el mínimo de la ventana
                await Task.Delay(3000);
                Snap(form, "procesos-860.png");

                // Inicio con la ayuda «?» abierta (como al pasar el ratón)
                form.ClientSize = new Size(1080, 700);
                Page("Home");
                await Task.Delay(2500);
                var hero = typeof(MainForm).GetField("_hero", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(form)!;
                hero.GetType().GetField("_help", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(hero, true);
                ((Control)hero).Invalidate();
                await Task.Delay(500);
                Snap(form, "inicio-ayuda.png");

                Page("Fans");
                await Task.Delay(3000);
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                long after = PrivateKb();

                int n = Environment.ProcessorCount;
                Out.AppendLine("## Ventana real (sin firmware), 40 s en cada pestaña");
                Out.AppendLine("CPU en % del equipo entero (como el Administrador de tareas: tiempo / procesadores lógicos).");
                Out.AppendLine($"- Ventiladores: {fansCpu / n:F3} % de CPU; RAM privada {a1.kb / 1024.0:F1} MB");
                Out.AppendLine($"- Procesos: {procCpu / n:F3} % de CPU; RAM privada {b1.kb / 1024.0:F1} MB");
                Out.AppendLine($"- Coste de la pestaña: **{(procCpu - fansCpu) / n:F3} % de CPU** y **{(b1.kb - a1.kb) / 1024.0:F1} MB**");
                Out.AppendLine($"- Al volver a Ventiladores (tras recoger basura): {after / 1024.0:F1} MB");
            }
            catch (Exception ex) { Out.AppendLine("\n**Error en la ventana:** " + ex); }
            form.AllowClose = true; // si no, Coolant solo se oculta (vive en la bandeja)
            form.Close();
        };
        Application.Run(form);
    }

    static void Snap(Form f, string name)
    {
        using var bmp = new Bitmap(f.Width, f.Height);
        f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
        bmp.Save(Path.Combine(_dir, name), ImageFormat.Png);
    }
}
