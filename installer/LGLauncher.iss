#ifndef LauncherBinary
  #error Supply LauncherBinary when compiling the installer.
#endif

#ifndef ReleaseVersion
  #error Supply ReleaseVersion when compiling the installer.
#endif

#ifndef InstallerAppId
  #define InstallerAppId "LGLauncher.Windows.Stable"
#endif

#ifndef InstallerGroup
  #define InstallerGroup "Loosey Launcher"
#endif

#ifndef InstallerAppMutex
  #define InstallerAppMutex "Local\LGLauncher.Desktop"
#endif

#define LauncherName "Loosey Launcher.exe"
#define LegacyLauncherName "LG-Launcher.exe"

[Setup]
AppId={#InstallerAppId}
AppName=Loosey Launcher
AppVersion={#ReleaseVersion}
AppPublisher=Loosey Launcher
UninstallDisplayName=Loosey Launcher
AppPublisherURL=https://github.com/H4RL33/lg_launcher
AppUpdatesURL=https://github.com/H4RL33/lg_launcher/releases/latest
DefaultDirName={localappdata}\Programs\{#InstallerGroup}
DefaultGroupName={#InstallerGroup}
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
AppMutex={#InstallerAppMutex}
CloseApplications=yes
RestartApplications=no
SetupIconFile=..\assets\launcher.ico
UninstallDisplayIcon={app}\{#LauncherName}
OutputBaseFilename=Loosey-Launcher-Setup-{#ReleaseVersion}
VersionInfoVersion={#ReleaseVersion}
WizardStyle=modern
Compression=lzma2
SolidCompression=yes

[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
#if ReleaseVersion == "0.1.6"
; Replace the launcher executable when migrating from the old 1.x numbering.
Source: "{#LauncherBinary}"; DestDir: "{app}"; DestName: "{#LauncherName}"; Flags: ignoreversion
Source: "{#LauncherBinary}"; DestDir: "{app}"; DestName: "{#LegacyLauncherName}"; Flags: ignoreversion; Check: HasLegacyLauncher
#else
; Previews, stable, and hotfix builds of the same base share a file version and have distinct product versions.
Source: "{#LauncherBinary}"; DestDir: "{app}"; DestName: "{#LauncherName}"; Flags: replacesameversion
; Previously shipped update workers verify and restart the executable they updated from.
Source: "{#LauncherBinary}"; DestDir: "{app}"; DestName: "{#LegacyLauncherName}"; Flags: replacesameversion; Check: HasLegacyLauncher
#endif

[INI]
Filename: "{app}\LG-Launcher.install.ini"; Section: "Installation"; Key: "Scope"; String: "User"

[Icons]
Name: "{group}\Loosey Launcher"; Filename: "{app}\{#LauncherName}"; WorkingDir: "{app}"
Name: "{autodesktop}\Loosey Launcher"; Filename: "{app}\{#LauncherName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#LauncherName}"; Description: "Launch Loosey Launcher"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\LG-Launcher.install.ini"

[Code]
const
  StartupKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  StartupName = 'LG Launcher';

function HasLegacyLauncher(): Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\{#LegacyLauncherName}')) and
    (CompareText(GetIniString('Installation', 'Scope', '', ExpandConstant('{app}\LG-Launcher.install.ini')), 'User') = 0);
end;

function HasDotNet10(const Root: String): Boolean;
var
  Framework: String;
  Version: TFindRec;
begin
  Result := False;
  if Root = '' then
    Exit;
  Framework := AddBackslash(Root) + 'shared\Microsoft.NETCore.App\';
  if FindFirst(Framework + '10.*', Version) then
  begin
    try
      repeat
        if (Pos('-', Version.Name) = 0) and
           FileExists(Framework + Version.Name + '\Microsoft.NETCore.App.deps.json') and
           FileExists(Framework + Version.Name + '\coreclr.dll') then
        begin
          Result := True;
          Exit;
        end;
      until not FindNext(Version);
    finally
      FindClose(Version);
    end;
  end;
end;

function InitializeSetup(): Boolean;
var
  Root: String;
  ErrorCode: Integer;
begin
  Result :=
    (RegQueryStringValue(HKLM64, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64', 'InstallLocation', Root) and HasDotNet10(Root)) or
    HasDotNet10(ExpandConstant('{pf64}\dotnet')) or HasDotNet10(ExpandConstant('{pf64}\dotnet\x64'));
  if not Result then
  begin
    Log('The x64 .NET 10 Runtime is required.');
    if not WizardSilent then
      if MsgBox('Loosey Launcher requires the x64 .NET 10 Runtime. Open the Microsoft download page?', mbInformation, MB_YESNO) = IDYES then
        ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/10.0', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
  end;
end;

procedure RemoveLegacyShortcut(const Filename: String);
var
  Shell, Shortcut: Variant;
begin
  if not FileExists(Filename) then
    Exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Shortcut := Shell.CreateShortcut(Filename);
    if CompareText(Shortcut.TargetPath, ExpandConstant('{app}\{#LegacyLauncherName}')) = 0 then
      DeleteFile(Filename);
  except
    Log('Could not check the previous shortcut: ' + GetExceptionMessage);
  end;
end;

function StartupTarget(const LauncherName: String): String;
begin
  Result := '"' + AddBackslash(ExpandConstant('{app}')) + LauncherName + '"';
end;

procedure CurStepChanged(Step: TSetupStep);
var
  StartupCommand: String;
begin
  if Step = ssPostInstall then
  begin
    RemoveLegacyShortcut(ExpandConstant('{group}\LG Launcher.lnk'));
    RemoveLegacyShortcut(ExpandConstant('{autodesktop}\LG Launcher.lnk'));
    if (Length(StartupTarget('{#LauncherName}')) <= 260) and
       RegQueryStringValue(HKCU, StartupKey, StartupName, StartupCommand) and
       (CompareText(StartupCommand, StartupTarget('{#LegacyLauncherName}')) = 0) then
      RegWriteStringValue(HKCU, StartupKey, StartupName, StartupTarget('{#LauncherName}'));
  end;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  StartupCommand: String;
begin
  if (Step = usPostUninstall) and
     RegQueryStringValue(HKCU, StartupKey, StartupName, StartupCommand) and
     ((CompareText(StartupCommand, StartupTarget('{#LauncherName}')) = 0) or
      (CompareText(StartupCommand, StartupTarget('{#LegacyLauncherName}')) = 0)) then
    RegDeleteValue(HKCU, StartupKey, StartupName);
end;
