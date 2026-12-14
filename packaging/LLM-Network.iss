#ifndef ReleaseVersion
  #define ReleaseVersion "1.1.0"
#endif
#ifndef ReleaseVersionNumber
  #define ReleaseVersionNumber "1.1.0"
#endif
#ifndef AppBinary
  #error AppBinary must be the path to the published LLM-Network.exe
#endif

[Setup]
AppId={{AE0ACE15-CF62-4D0A-9816-774DBA72BB51}
AppName=LLM-Network
AppVersion={#ReleaseVersion}
VersionInfoVersion={#ReleaseVersionNumber}
VersionInfoTextVersion={#ReleaseVersion}
AppPublisher=LLM-Network
AppPublisherURL=https://github.com/babakshofficial/LLM-Network
AppSupportURL=https://github.com/babakshofficial/LLM-Network/issues
DefaultDirName={autopf}\LLM-Network
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
SetupIconFile=..\src\LlmNetwork\Assets\LLM-Network.ico
UninstallDisplayIcon={app}\LLM-Network.exe
OutputBaseFilename=LLM-Network-{#ReleaseVersion}-setup-win-x64
Compression=lzma2/fast
SolidCompression=no

[Tasks]
Name: "startatlogon"; Description: "Start LLM-Network when I sign in"; GroupDescription: "Startup"

[Files]
Source: "installer-tasks.ps1"; Flags: dontcopy
Source: "{#AppBinary}"; DestDir: "{app}"; DestName: "LLM-Network.exe"; Flags: ignoreversion
Source: "installer-tasks.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{commonprograms}\LLM-Network"; Filename: "{app}\LLM-Network.exe"

[Run]
Filename: "{app}\LLM-Network.exe"; Description: "Open LLM-Network"; Flags: postinstall nowait skipifsilent runascurrentuser

[Code]
function RunHelper(ScriptPath, Action, Extra: String): String;
var
  PowerShell, Args: String;
  ResultCode: Integer;
begin
  PowerShell := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
  Args := '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
    ScriptPath + '" -Action ' + Action + ' -InstallDirectory "' + ExpandConstant('{app}') + '"' + Extra;
  if not ExecAndLogOutput(PowerShell, Args, '', SW_HIDE, ewWaitUntilTerminated, ResultCode, nil) then
    Result := 'Could not start the LLM-Network setup helper. Windows error ' + IntToStr(ResultCode) + '.'
  else if ResultCode <> 0 then
    Result := 'LLM-Network could not ' + Action + ' (error ' + IntToStr(ResultCode) +
      '). Close any running copy of LLM-Network and try again.'
  else
    Result := '';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  ExtractTemporaryFile('installer-tasks.ps1');
  Result := RunHelper(ExpandConstant('{tmp}\installer-tasks.ps1'), 'prepare', '');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Error, Extra: String;
begin
  if CurStep = ssPostInstall then
  begin
    Extra := '';
    if WizardIsTaskSelected('startatlogon') then
      Extra := ' -StartAtLogon';
    Error := RunHelper(ExpandConstant('{app}\installer-tasks.ps1'), 'register', Extra);
    if Error <> '' then
      RaiseException(Error);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Error: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    Error := RunHelper(ExpandConstant('{app}\installer-tasks.ps1'), 'cleanup', '');
    if Error <> '' then
      RaiseException(Error);
  end;
end;
