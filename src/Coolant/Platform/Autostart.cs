using System.Diagnostics;
using Coolant.Hardware;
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

    /// <summary>Si el .exe está en una carpeta que el usuario puede modificar sin ser admin (fuera de Program Files).</summary>
    public static bool ExeInUserWritableFolder
    {
        get
        {
            string dir = Path.GetFullPath(Path.GetDirectoryName(ExePath) ?? "");
            return !IsInside(dir, Environment.SpecialFolder.ProgramFiles) && !IsInside(dir, Environment.SpecialFolder.ProgramFilesX86);
        }
    }

    /// <summary>
    /// Si <paramref name="dir"/> es esa carpeta o está dentro. Con separador: "C:\Program Files Malo" no está dentro de
    /// "C:\Program Files" (y cualquier usuario puede crear carpetas en la raíz de C:).
    /// </summary>
    internal static bool IsInside(string dir, string root)
    {
        if (root.Length == 0) return false;
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        dir = Path.TrimEndingDirectorySeparator(dir);
        return dir.Equals(root, StringComparison.OrdinalIgnoreCase)
            || dir.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInside(string dir, Environment.SpecialFolder folder) => IsInside(dir, Environment.GetFolderPath(folder));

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
        byte[] xml;
        try { xml = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(BuildXml())]; } // schtasks espera UTF-16
        catch (InvalidOperationException ex) { return ex.Message; }

        // La tarea se ejecuta como administrador, así que su XML no puede quedar a merced de otros programas del
        // usuario mientras schtasks lo lee. Instalado en Program Files, va junto al .exe, donde solo escriben los
        // administradores. Si no (una copia publicada a mano, y entonces ya se avisó de que la tarea no es segura ahí), va
        // a %TEMP%, que es del usuario. En los dos casos: nombre imposible de adivinar, creado de cero, comprobado antes
        // de usarlo y abierto mientras schtasks lo lee, sin dejar que nadie lo escriba, lo borre o lo renombre.
        string dir = ExeInUserWritableFolder ? Path.GetTempPath() : Path.GetDirectoryName(Path.GetFullPath(ExePath))!;
        string xmlPath = Path.Combine(dir, $"coolant-task-{Guid.NewGuid():N}.xml");
        try
        {
            using (var w = new FileStream(xmlPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                w.Write(xml);
            using var held = new FileStream(xmlPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var check = new byte[xml.Length + 1];
            int read = held.ReadAtLeast(check, check.Length, throwOnEndOfStream: false);
            if (read != xml.Length || !check.AsSpan(0, read).SequenceEqual(xml))
            {
                FanWatchdog.Log("inicio con Windows: el XML temporal cambió antes de usarlo; no se crea la tarea");
                return "El archivo temporal de la tarea cambió antes de usarlo. No se ha creado la tarea.";
            }
            var (code, output) = Run($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
            return code == 0 ? null : ErrorText(output);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FanWatchdog.LogError("inicio con Windows: no se pudo preparar la tarea", ex);
            return ex.Message;
        }
        finally
        {
            try { File.Delete(xmlPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public static string? Disable()
    {
        var (code, output) = Run($"/Delete /TN \"{TaskName}\" /F");
        return code == 0 ? null : ErrorText(output);
    }

    private static string ErrorText(string output) =>
        output.Trim() is { Length: > 0 } text ? text : $"schtasks no respondió o no se pudo ejecutar (detalles en {FanWatchdog.LogPath}).";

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

    /// <summary>schtasks responde en décimas de segundo; si no ha terminado en este tiempo, algo va mal en Windows.</summary>
    private const int SchtasksTimeoutMs = 15_000;

    /// <summary>Ejecuta schtasks. Si no se puede lanzar o no termina a tiempo, devuelve código -1 y salida vacía.</summary>
    private static (int Code, string Output) Run(string args)
    {
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(SchtasksTimeoutMs))
            {
                try { p.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                FanWatchdog.Log($"inicio con Windows: schtasks no terminó en {SchtasksTimeoutMs / 1000} s ({args.Split(' ')[0]})");
                return (-1, "");
            }
            p.WaitForExit(); // termina de leer las salidas
            return (p.ExitCode, stdout.Result + stderr.Result);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            FanWatchdog.LogError("inicio con Windows: no se pudo ejecutar schtasks", ex);
            return (-1, "");
        }
    }
}
