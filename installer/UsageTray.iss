#ifndef AppVersion
  #define AppVersion "1.0.0-beta.1"
#endif
#ifndef AppNumericVersion
  #define AppNumericVersion "1.0.0"
#endif

[Setup]
AppId={{72466F56-DB53-4947-A923-ED6639B70539}
AppName=AI Usage Tray
AppVersion={#AppVersion}
VersionInfoVersion={#AppNumericVersion}
AppPublisher=pey-45
AppPublisherURL=https://github.com/pey-45/ai-usage-tray
DefaultDirName={localappdata}\Programs\AI Usage Tray
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
DisableProgramGroupPage=yes
UsePreviousTasks=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=AI-Usage-Tray-{#AppVersion}-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\UsageTray.exe
CloseApplications=yes
RestartApplications=no
SetupMutex=AIUsageTraySetup
AppMutex=UsageTray
; Follow the Windows UI language without asking: English is the fallback, Spanish is used for Spanish
; Windows. The app keeps its own selector in Settings for explicit choices.
ShowLanguageDialog=no
LanguageDetectionMethod=uilanguage
UsePreviousLanguage=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[CustomMessages]
english.Options=Options:
english.Autostart=Start with Windows
english.OpenApp=Open AI Usage Tray
spanish.Options=Opciones:
spanish.Autostart=Arrancar con Windows
spanish.OpenApp=Abrir AI Usage Tray

[Tasks]
Name: "autostart"; Description: "{cm:Autostart}"; GroupDescription: "{cm:Options}"

[Files]
Source: "..\artifacts\publish\UsageTray.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\AI Usage Tray"; Filename: "{app}\UsageTray.exe"; WorkingDir: "{app}"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "UsageTray"; ValueData: """{app}\UsageTray.exe"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\UsageTray.exe"; Description: "{cm:OpenApp}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Remove the Windows notification registration (AUMID, activator and cached icon).
Filename: "{app}\UsageTray.exe"; Parameters: "--unregister-notifications"; Flags: runhidden waituntilterminated; RunOnceId: "UnregisterNotifications"

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    // Also remove an old startup entry when the task is deselected on an upgrade.
    if not WizardIsTaskSelected('autostart') then
      RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'UsageTray');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  // The application can enable startup after installation, even if the task was off.
  if CurUninstallStep = usUninstall then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'UsageTray');
end;
