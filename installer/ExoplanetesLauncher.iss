; Inno Setup 6 script for the optional standalone Exoplanetes Launcher.
; Per-user install (no admin prompt) to %LOCALAPPDATA%\Programs\Exoplanetes Launcher.
;
; Build (after dotnet publish of Exoplanetes.Launcher for the matching runtime):
;   iscc /DArch=x64   /DSourceDir=..\publish-launcher\win-x64   installer\ExoplanetesLauncher.iss
;   iscc /DArch=arm64 /DSourceDir=..\publish-launcher\win-arm64 installer\ExoplanetesLauncher.iss
; Optional: /DAppVersion=1.2.3 (defaults to the file version of ExoplanetesLauncher.exe)
;           /DOutputDir=...    (defaults to ..\BundleArtifacts)

#ifndef Arch
  #define Arch "x64"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish-launcher\win-" + Arch
#endif
#ifndef OutputDir
  #define OutputDir "..\BundleArtifacts"
#endif

#define AppName "Exoplanetes Launcher"
#define AppExe "ExoplanetesLauncher.exe"
#define RunValueName "ExoplanetesLauncher"

#ifndef AppVersion
  #define AppVersion GetVersionNumbersString(AddBackslash(SourcePath) + SourceDir + "\" + AppExe)
#endif

#if Arch == "arm64"
  #define ArchAllowed "arm64"
#else
  #define ArchAllowed "x64compatible"
#endif

[Setup]
AppId={{6B1E2C47-4F0D-4E8B-9C1A-3E5D7A90E2B4}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Exoplanetes Contributors
AppPublisherURL=https://github.com/SixEyedVixen/Exoplanetes
AppSupportURL=https://github.com/SixEyedVixen/Exoplanetes/issues
VersionInfoVersion={#AppVersion}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DisableDirPage=auto
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed={#ArchAllowed}
ArchitecturesInstallIn64BitMode={#ArchAllowed}
MinVersion=10.0.19041
SetupIconFile=..\Exoplanetes\Assets\exoplanetes.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputDir={#OutputDir}
OutputBaseFilename=ExoplanetesLauncher-Setup-{#Arch}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
LicenseFile=..\LICENSE
; Updates ("Update now" runs this setup with /VERYSILENT /SUPPRESSMSGBOXES /NORESTART): close any copy that still
; holds the files (PrepareToInstall also stops the installed launcher), and start the new one from [Run] below
; rather than through Restart Manager.
CloseApplications=force
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startup"; Description: "Start {#AppName} with Windows"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Same value the tray menu's "Start with Windows" toggle writes.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#RunValueName}"; ValueData: """{app}\{#AppExe}"" --hidden"; Tasks: startup; Flags: uninsdeletevalue

[Run]
; Without skipifsilent this also runs after a silent update, so the launcher comes back by itself.
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall

[UninstallDelete]
Type: dirifempty; Name: "{app}"

[Code]
// Stops only the copy running from the install folder, so a dev build elsewhere is left alone.
procedure StopInstalledLauncher();
var
  ResultCode: Integer;
  AppDir: String;
begin
  AppDir := ExpandConstant('{app}');
  StringChangeEx(AppDir, '''', '''''', True);
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "Get-Process -Name ExoplanetesLauncher -ErrorAction SilentlyContinue | ' +
    'Where-Object { $_.Path -like ''' + AppDir + '\*'' } | Stop-Process -Force; Start-Sleep -Milliseconds 500"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if DirExists(ExpandConstant('{app}')) then
    StopInstalledLauncher();
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Value: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    StopInstalledLauncher();
    // The tray menu can turn on "Start with Windows" after install; remove that too,
    // but only when it points at this install.
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#RunValueName}', Value) then
      if Pos(Lowercase(ExpandConstant('{app}\{#AppExe}')), Lowercase(Value)) > 0 then
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#RunValueName}');
  end;
end;
