; Instalador de Coolant (Inno Setup 6). Lo compila .github/workflows/instalador.yml en Windows; a mano:
;   dotnet publish src\Coolant -c Release -r win-x64 --self-contained true -o publish
;   "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\coolant.iss
; Sale en installer\Output\Coolant-Setup.exe.
;
; Qué hace: copia Coolant (con su runtime de .NET, no hace falta instalar nada más) en Program Files, crea el acceso
; directo del menú Inicio, opcionalmente activa el inicio con Windows (la misma tarea programada que la opción del menú
; de Coolant) y registra el desinstalador en Configuración > Aplicaciones. Antes de actualizar o desinstalar cierra
; Coolant de forma limpia (Coolant.exe --exit: los ventiladores vuelven a automático, como al pulsar Salir).
; Los ajustes del usuario (%LOCALAPPDATA%\Coolant) no se tocan.

#define PublishDir AddBackslash(SourcePath) + "..\publish"
#define AppExe PublishDir + "\Coolant.exe"
; El exe trae 4 números (1.4.0.0); el cuarto siempre es 0 y sobra: RemoveFileExt quita el último «.0» y deja 1.4.0.
#define AppVersion RemoveFileExt(GetVersionNumbersString(AppExe))

[Setup]
AppId={{7D5F90FA-8F61-4315-B285-258C175665DD}
AppName=Coolant
AppVersion={#AppVersion}
AppVerName=Coolant {#AppVersion}
AppPublisher=jpgarcia04
AppPublisherURL=https://github.com/jpgarcia04/Coolant
AppSupportURL=https://github.com/jpgarcia04/Coolant/issues
DefaultDirName={autopf}\Coolant
DisableProgramGroupPage=yes
; Siempre en Program Files: Coolant corre como administrador y la tarea de inicio lo arranca sin UAC, así que su
; carpeta no puede ser una que cualquier programa pueda escribir (una carpeta nueva en C:\ o en otro disco lo es).
DisableDirPage=yes
; Instalar encima de una copia hecha con dotnet publish es lo normal: sin el aviso de "la carpeta ya existe".
DirExistsWarning=no
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=Output
OutputBaseFilename=Coolant-Setup
SetupIconFile=..\src\Coolant\Assets\coolant.ico
UninstallDisplayIcon={app}\Coolant.exe
UninstallDisplayName=Coolant
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
; Coolant se cierra a mano (ver PrepareToInstall), no con el Gestor de reinicio: así devuelve los ventiladores a automático.
CloseApplications=no
#if FileExists(AddBackslash(SourcePath) + "..\LICENSE")
; Licencia MIT (decidida el 2026-12-08); se muestra si el archivo está en el repo.
LicenseFile=..\LICENSE
#endif

[Languages]
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
es.Autostart=Iniciar Coolant con Windows (en la bandeja, sin aviso de administrador)
en.Autostart=Start Coolant with Windows (in the tray, without an admin prompt)
es.Desktop=Crear un acceso directo en el escritorio
en.Desktop=Create a desktop shortcut
es.Launch=Abrir Coolant
en.Launch=Open Coolant
es.StillRunning=Coolant sigue abierto. Ciérralo desde el icono de la gota junto al reloj (Salir) y vuelve a intentarlo.
en.StillRunning=Coolant is still running. Close it from the drop icon next to the clock (Exit) and try again.

[Tasks]
Name: "autostart"; Description: "{cm:Autostart}"
Name: "desktopicon"; Description: "{cm:Desktop}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[InstallDelete]
; Restos de versiones anteriores publicadas a mano con dotnet publish (no autocontenidas)
Type: files; Name: "{app}\Coolant.runtimeconfig.json"

[UninstallDelete]
; XML temporal de la tarea de inicio (Coolant lo borra al momento; esto solo cubre un corte justo en ese instante)
Type: files; Name: "{app}\coolant-task-*.xml"

[Icons]
Name: "{autoprograms}\Coolant"; Filename: "{app}\Coolant.exe"
Name: "{autodesktop}\Coolant"; Filename: "{app}\Coolant.exe"; Tasks: desktopicon

[Run]
; Coolant pide administrador (manifiesto). Las entradas postinstall corren por defecto como el usuario sin elevar
; (error 740), así que la de abrirlo va con runascurrentuser, como el instalador.
Filename: "{app}\Coolant.exe"; Parameters: "--autostart on"; Tasks: autostart; Flags: runhidden waituntilterminated
Filename: "{app}\Coolant.exe"; Parameters: "--autostart off"; Tasks: not autostart; Flags: runhidden waituntilterminated
Filename: "{app}\Coolant.exe"; Description: "{cm:Launch}"; Flags: postinstall nowait skipifsilent runascurrentuser

[UninstallRun]
Filename: "{app}\Coolant.exe"; Parameters: "--exit"; RunOnceId: "CoolantExit"; Flags: runhidden waituntilterminated
Filename: "{app}\Coolant.exe"; Parameters: "--autostart off"; RunOnceId: "CoolantAutostartOff"; Flags: runhidden waituntilterminated

[Code]
const
  CoolantMutex = 'Local\Coolant.SingleInstance';

{ Cierra Coolant de forma limpia antes de copiar archivos. Las versiones antiguas no entienden --exit: si sigue
  abierto pasados 20 s, se pide cerrarlo a mano en vez de matarlo (matarlo podría dejar los ventiladores en manual). }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code, I: Integer;
begin
  Result := '';
  if not CheckForMutexes(CoolantMutex) then Exit;
  if FileExists(ExpandConstant('{app}\Coolant.exe')) then
    Exec(ExpandConstant('{app}\Coolant.exe'), '--exit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  for I := 1 to 40 do
  begin
    if not CheckForMutexes(CoolantMutex) then
    begin
      Sleep(2500); { margen para que el vigilante (si lo había) termine y suelte el .exe }
      Exit;
    end;
    Sleep(500);
  end;
  Result := CustomMessage('StillRunning');
end;
