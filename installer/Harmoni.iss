; Harmoni installer (Inno Setup 6). Built by build.bat.
#define AppName "Harmoni"
#define AppVersion "1.0.2"

[Setup]
AppId={{41E06272-9E7F-48E0-ADD7-83E97C4ADD75}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Harmoni
DefaultDirName={autopf}\Harmoni
DefaultGroupName=Harmoni
OutputDir=..\dist
OutputBaseFilename=Harmoni-Setup
Compression=lzma2
SolidCompression=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\src\Harmoni.App\Assets\Harmoni.ico
UninstallDisplayIcon={app}\Harmoni.exe
; Dark setup and uninstall windows need Inno Setup 6.6 or newer; older versions keep the normal look.
#if Ver >= EncodeVer(6, 6, 0)
WizardStyle=modern dark
#else
WizardStyle=modern
#endif
AppMutex=Harmoni.SingleInstance.Mutex
DisableProgramGroupPage=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
#if FileExists(CompilerPath + "Languages\Turkish.isl")
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
#endif

[CustomMessages]
english.TaskApo=Enable system-wide EQ and effects (installs Harmoni's audio processor and restarts the Windows Audio service)
english.TaskDesktop=Create a desktop shortcut
english.StatusApo=Installing the audio processor...
turkish.TaskApo=Sistem genelinde ekolayzır ve efektleri etkinleştir (Harmoni ses işlemcisini kurar ve Windows Audio hizmetini yeniden başlatır)
turkish.TaskDesktop=Masaüstü kısayolu oluştur
turkish.StatusApo=Ses işlemcisi kuruluyor...

[Tasks]
Name: "apo"; Description: "{cm:TaskApo}"; GroupDescription: "Harmoni"
Name: "desktopicon"; Description: "{cm:TaskDesktop}"; GroupDescription: "Harmoni"; Flags: unchecked

[Files]
Source: "..\dist\app\Harmoni.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\bin\HarmoniApo.dll"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete
Source: "..\bin\HarmoniApoSetup.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\Harmoni"; Filename: "{app}\Harmoni.exe"
Name: "{autodesktop}\Harmoni"; Filename: "{app}\Harmoni.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\HarmoniApoSetup.exe"; Parameters: "install --dll ""{app}\HarmoniApo.dll"""; StatusMsg: "{cm:StatusApo}"; Flags: runhidden waituntilterminated; Tasks: apo
Filename: "{app}\Harmoni.exe"; Description: "Harmoni"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\HarmoniApoSetup.exe"; Parameters: "uninstall"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveHarmoniApo"

[Code]
// When upgrading, the audio engine may still hold the old processor DLL: stop it while files are replaced.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var rc: Integer;
begin
  Result := '';
  if FileExists(ExpandConstant('{app}\HarmoniApo.dll')) then
    Exec(ExpandConstant('{sys}\cmd.exe'), '/c net stop audiosrv /y', '', SW_HIDE, ewWaitUntilTerminated, rc);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var rc: Integer;
begin
  if CurStep = ssPostInstall then
    Exec(ExpandConstant('{sys}\cmd.exe'), '/c net start audiosrv', '', SW_HIDE, ewWaitUntilTerminated, rc);
end;
