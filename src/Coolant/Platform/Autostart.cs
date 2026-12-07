using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace Coolant.Platform;

/// <summary>
/// Arranque con Windows sin aviso de UAC: una tarea programada "Coolant" que se ejecuta al iniciar
/// sesión el usuario actual, con privilegios elevados (como hace G-Helper). Se crea y borra con
/// schtasks.exe; Coolant ya corre como administrador, así que no pide nada más.
/// Revertir a mano: schtasks /Delete /TN Coolant /F
/// </summary>
internal static class Autostart
{
    public const string TaskName = "Coolant";
    public const string TrayArgument = "--tray";

    public enum State { Off, On, OtherPath, Unknown }

    public static string ExePath => Environment.ProcessPath ?? Application.ExecutablePath;

    /// <summary>Si el .exe está en una carpeta que el usuario puede modificar sin ser admin.</summary>
    public static bool ExeInUserWritableFolder
    {
        get
        {
            string dir = Path.GetDirectoryName(ExePath) ?? "";
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return !dir.StartsWith(pf, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static State GetState()
    {
        var (code, output) = Run($"/Query /TN \"{TaskName}\" /XML");
        if (code != 0) return output.Length == 0 ? State.Unknown : State.Off;
        return output.Contains(SecurityElement.Escape(ExePath)!, StringComparison.OrdinalIgnoreCase)
            ? State.On
            : State.OtherPath;
    }

    /// <summary>Crea (o reemplaza) la tarea apuntando al .exe actual. Devuelve null si va bien, o el error.</summary>
    public static string? Enable()
    {
        string xmlPath = Path.Combine(Path.GetTempPath(), $"coolant-task-{Environment.ProcessId}.xml");
        try
        {
            File.WriteAllText(xmlPath, BuildXml(), Encoding.Unicode); // schtasks espera UTF-16
            var (code, output) = Run($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
            return code == 0 ? null : output.Trim();
        }
        finally
        {
            try { File.Delete(xmlPath); } catch (IOException) { }
        }
    }

    public static string? Disable()
    {
        var (code, output) = Run($"/Delete /TN \"{TaskName}\" /F");
        return code == 0 ? null : output.Trim();
    }

    private static string BuildXml()
    {
        string sid = WindowsIdentity.GetCurrent().User?.Value
                     ?? throw new InvalidOperationException("No se pudo leer el SID del usuario.");
        string exe = SecurityElement.Escape(ExePath)!;
        string dir = SecurityElement.Escape(Path.GetDirectoryName(ExePath) ?? "")!;

        // Ajustes que cambian respecto a una tarea por defecto:
        // - no se detiene ni deja de arrancar con batería (por defecto sí, y en un portátil importa);
        // - sin límite de tiempo (por defecto la mata a las 72 h);
        // - prioridad 5 (normal; por defecto es 7, por debajo de lo normal).
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Inicia Coolant en la bandeja al iniciar sesión, sin aviso de UAC.</Description>
                <URI>\{TaskName}</URI>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{sid}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{sid}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>"{exe}"</Command>
                  <Arguments>{TrayArgument}</Arguments>
                  <WorkingDirectory>{dir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    private static (int Code, string Output) Run(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var stderr = p.StandardError.ReadToEndAsync();
            string stdout = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, stdout + stderr.Result);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Debug.WriteLine(ex);
            return (-1, "");
        }
    }
}
