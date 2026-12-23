; Copyright 2026 Julien Bombled
; Licensed under the Apache License, Version 2.0.
; Earlier compilers read this file as ANSI and break the accents without an error.
#if Ver < EncodeVer(6, 3, 0)
  #error Inno Setup 6.3 or later is required
#endif
#ifndef PayloadDir
  #error PayloadDir must point to the self-contained release directory
#endif
#ifndef SetupOutputDir
  #define SetupOutputDir "."
#endif
#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
; Quiet time after the last keyboard or mouse input, when the person asks Winsight to wait.
#define YieldToUserMs "3000"

; tools\test-setup-update.ps1 compiles with /DUpdateTest: the test must never touch the real
; installation, its Start menu entries, nor the stop switch of the person.
[Setup]
#ifdef UpdateTest
AppId={{3C7A1E5B-9D24-4B6F-A0C8-5E91D7F2B463}
AppName=Winsight UpdateTest
DefaultDirName={localappdata}\Programs\Winsight UpdateTest
DefaultGroupName=Winsight UpdateTest
OutputBaseFilename=Winsight-UpdateTest-Setup-{#AppVersion}-win-x64
Compression=none
#else
AppId={{8EFBA872-AF72-4F33-973B-619BA501DDC6}
AppName=Winsight
DefaultDirName={localappdata}\Programs\Winsight
DefaultGroupName=Winsight
OutputBaseFilename=Winsight-Setup-{#AppVersion}-win-x64
Compression=lzma2/fast
SolidCompression=yes
#endif
AppVersion={#AppVersion}
AppPublisher=Julien Bombled
AppPublisherURL=https://github.com/VBlackJack/winsight
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#SetupOutputDir}
WizardStyle=modern
UninstallDisplayIcon={app}\winsight-mcp.exe
LicenseFile=..\LICENSE
; Inno Setup skips this page by default, and it is where the person reads that setup closes running servers.
DisableWelcomePage=no
; PrepareToInstall stops our own servers. The Restart Manager refused to close them in a measured
; update, and setup then replaced files under the running processes.
CloseApplications=no
; Still read when someone passes /CLOSEAPPLICATIONS, which turns the Restart Manager back on.
RestartApplications=no
; A cancel in the middle of the copy would leave a folder without its program.
AllowCancelDuringInstall=no
SetupLogging=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"

[Messages]
; Our servers cannot start during the copy, so another program holds the file; the default text does not say what to do then.
english.ErrorReplacingExistingFile=A file could not be replaced because another program is using it. Close the applications that use Winsight, then choose Try again.
french.ErrorReplacingExistingFile=Un fichier n'a pas pu être remplacé, car un autre programme l'utilise. Fermez les applications qui utilisent Winsight, puis choisissez Recommencer.

[CustomMessages]
english.Clients=Connect Winsight to these applications:
french.Clients=Connecter Winsight à ces applications :
english.Intro=Install Winsight, select your applications, then restart them. No terminal commands are required. Your applications must already be installed; existing settings are backed up. When updating, setup closes any running Winsight servers, so the applications that started them must be restarted afterwards. An existing Winsight entry pointing elsewhere must first be removed in that application.
french.Intro=Installez Winsight, choisissez vos applications, puis redémarrez-les. Aucune commande à saisir. Les applications doivent déjà être installées ; les réglages existants seront sauvegardés. Lors d'une mise à jour, l'installation ferme les serveurs Winsight en cours d'exécution : les applications qui les ont lancés devront ensuite être redémarrées. Une entrée Winsight pointant ailleurs doit d'abord être retirée dans l'application.
english.SharedDesktop=While you use this computer:
french.SharedDesktop=Pendant que vous utilisez cet ordinateur :
english.YieldTask=Let me keep the mouse and keyboard: Winsight waits while I am using them
french.YieldTask=Me laisser la souris et le clavier : Winsight attend pendant que je les utilise
english.Finished=Winsight is installed. Restart the selected applications to use its tools. The applications may ask you to approve the connection. To add another application later, run this installer again.
french.Finished=Winsight est installé. Redémarrez les applications sélectionnées pour utiliser ses outils. Elles peuvent demander votre accord pour la connexion. Pour ajouter une application plus tard, relancez cet installateur.
english.ConfigurationFailed=Winsight files are installed, but client configuration failed. Close the clients and check for an existing Winsight entry. See %%LOCALAPPDATA%%\Winsight\logs. Rerun setup to retry.
french.ConfigurationFailed=Les fichiers Winsight sont installés, mais la configuration des clients a échoué. Fermez les clients et vérifiez les entrées Winsight existantes. Consultez %%LOCALAPPDATA%%\Winsight\logs. Relancez le setup pour réessayer.
english.UninstallFailed=Client configuration could not be updated. Close the clients and retry uninstalling. Winsight files have been preserved.
french.UninstallFailed=Les réglages des clients n'ont pas pu être mis à jour. Fermez-les puis relancez la désinstallation. Les fichiers Winsight ont été conservés.
english.ServerStillRunning=Winsight is still running and setup could not close it. No file was changed. Close the applications that use Winsight, including any started as administrator, then run setup again. If this message comes back, restart Windows first.
french.ServerStillRunning=Winsight est encore en cours d'exécution et l'installation n'a pas pu le fermer. Aucun fichier n'a été modifié. Fermez les applications qui utilisent Winsight, y compris celles lancées en tant qu'administrateur, puis relancez l'installation. Si ce message revient, redémarrez d'abord Windows.

english.StopShortcut=Stop Winsight
french.StopShortcut=Arrêter Winsight
english.ResumeShortcut=Resume Winsight
french.ResumeShortcut=Reprendre Winsight

[Tasks]
Name: "codex"; Description: "Codex (desktop / CLI)"; GroupDescription: "{cm:Clients}"; Flags: unchecked
Name: "claude_desktop"; Description: "Claude Desktop"; GroupDescription: "{cm:Clients}"; Flags: unchecked
Name: "claude_code"; Description: "Claude Code"; GroupDescription: "{cm:Clients}"; Flags: unchecked
Name: "gemini"; Description: "Gemini CLI"; GroupDescription: "{cm:Clients}"; Flags: unchecked
Name: "yield_to_user"; Description: "{cm:YieldTask}"; GroupDescription: "{cm:SharedDesktop}"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "client-registration.json,\winsight-mcp.exe"
; Keep this entry last: nobody can start a server until every other file is in place.
Source: "{#PayloadDir}\winsight-mcp.exe"; DestDir: "{app}"; Flags: ignoreversion

#ifndef UpdateTest
[Icons]
Name: "{group}\Winsight documentation"; Filename: "{app}\docs\installation.html"
Name: "{group}\{cm:StopShortcut}"; Filename: "{app}\winsight-mcp.exe"; Parameters: "--stop"
Name: "{group}\{cm:ResumeShortcut}"; Filename: "{app}\winsight-mcp.exe"; Parameters: "--resume"
Name: "{group}\Uninstall Winsight"; Filename: "{uninstallexe}"
#endif

[UninstallDelete]
Type: files; Name: "{app}\client-registration.json"
#ifndef UpdateTest
Type: files; Name: "{localappdata}\Winsight\stop"
#endif

[Code]
const
  ServerFileName = 'winsight-mcp.exe';
  AsideSuffix = '.old';
  { Each retry loop lasts about ten seconds. }
  ReleaseRounds = 40;
  ReleaseDelayMs = 250;
  ProcessExitWaitMs = 5000;
  MaxProcessCount = 4096;
  ProcessIdBytes = 4;
  MaxPathChars = 32768;
  ExtendedPathPrefix = '\\?\';
  PROCESS_TERMINATE = $0001;
  PROCESS_QUERY_LIMITED_INFORMATION = $1000;
  SYNCHRONIZE = $00100000;
  FILE_SHARE_ALL = $00000007;
  OPEN_EXISTING = 3;
  FILE_FLAG_BACKUP_SEMANTICS = $02000000;
  INVALID_HANDLE_VALUE = $FFFFFFFF;
  WAIT_OBJECT_0 = 0;

type
  { MaxProcessCount entries. }
  TProcessIds = array[0..4095] of DWORD;

var
  ConfigurationFailed: Boolean;

function K32EnumProcesses(var ProcessIds: TProcessIds; ByteCount: DWORD; var BytesReturned: DWORD): BOOL;
  external 'K32EnumProcesses@kernel32.dll stdcall setuponly';
function OpenProcess(DesiredAccess: DWORD; InheritHandle: BOOL; ProcessId: DWORD): UINT_PTR;
  external 'OpenProcess@kernel32.dll stdcall setuponly';
function QueryFullProcessImageName(Process: UINT_PTR; Flags: DWORD; ImageName: String; var Size: DWORD): BOOL;
  external 'QueryFullProcessImageNameW@kernel32.dll stdcall setuponly';
function TerminateProcess(Process: UINT_PTR; ExitCode: DWORD): BOOL;
  external 'TerminateProcess@kernel32.dll stdcall setuponly';
function WaitForSingleObject(Handle: UINT_PTR; Milliseconds: DWORD): DWORD;
  external 'WaitForSingleObject@kernel32.dll stdcall setuponly';
function CreateFile(FileName: String; DesiredAccess, ShareMode: DWORD; SecurityAttributes: UINT_PTR;
  CreationDisposition, FlagsAndAttributes: DWORD; TemplateFile: UINT_PTR): UINT_PTR;
  external 'CreateFileW@kernel32.dll stdcall setuponly';
function GetFinalPathNameByHandle(Handle: UINT_PTR; FilePath: String; Size, Flags: DWORD): DWORD;
  external 'GetFinalPathNameByHandleW@kernel32.dll stdcall setuponly';
function CloseHandle(Handle: UINT_PTR): BOOL;
  external 'CloseHandle@kernel32.dll stdcall setuponly';

{ The path behind junctions, short names and substituted drives; the given one when unknown. }
function RealDirectory(const Path: String): String;
var
  Handle: UINT_PTR;
  Found: String;
  Count: DWORD;
begin
  Result := Path;
  Handle := CreateFile(Path, 0, FILE_SHARE_ALL, 0, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, 0);
  if Handle = INVALID_HANDLE_VALUE then Exit;
  SetLength(Found, MaxPathChars);
  Count := GetFinalPathNameByHandle(Handle, Found, MaxPathChars, 0);
  CloseHandle(Handle);
  if (Count = 0) or (Count >= MaxPathChars) then Exit;
  SetLength(Found, Count);
  if Pos(ExtendedPathPrefix, Found) = 1 then Delete(Found, 1, Length(ExtendedPathPrefix));
  Result := Found;
end;

function ProcessImagePath(Process: UINT_PTR): String;
var
  Size: DWORD;
begin
  SetLength(Result, MaxPathChars);
  Size := MaxPathChars;
  if QueryFullProcessImageName(Process, 0, Result, Size) then SetLength(Result, Size)
  else Result := '';
end;

{ A server of this folder, under its own name or the one setup gave its file. }
function IsServerImage(const Image, AppDirectory: String): Boolean;
var
  Name: String;
begin
  Name := ExtractFileName(Image);
  Result := (CompareText(Name, ServerFileName) = 0) or (CompareText(Name, ServerFileName + AsideSuffix) = 0);
  if Result then Result := CompareText(RealDirectory(ExtractFileDir(Image)), AppDirectory) = 0;
end;

function StopServer(ProcessId: DWORD; const AppDirectory: String): Boolean;
var
  Process: UINT_PTR;
  Refusal: Longint;
begin
  Result := False;
  Refusal := 0;
  { One handle for the check and the end: a reused process id cannot hit another program. }
  Process := OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION or PROCESS_TERMINATE or SYNCHRONIZE, False, ProcessId);
  if Process = 0 then begin
    Refusal := DLLGetLastError;
    { Only to tell whether the refused process is one of ours. }
    Process := OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, ProcessId);
    if Process = 0 then Exit;
  end;
  if IsServerImage(ProcessImagePath(Process), AppDirectory) then begin
    if Refusal <> 0 then
      Log(Format('Could not stop server %d: error %d', [ProcessId, Refusal]))
    else if not TerminateProcess(Process, 1) then
      Log(Format('Could not stop server %d: error %d', [ProcessId, DLLGetLastError]))
    else if WaitForSingleObject(Process, ProcessExitWaitMs) <> WAIT_OBJECT_0 then
      Log(Format('Server %d did not end in time.', [ProcessId]))
    else begin
      Log(Format('Stopped server %d', [ProcessId]));
      Result := True;
    end;
  end;
  CloseHandle(Process);
end;

function StopServers: Integer;
var
  ProcessIds: TProcessIds;
  Returned: DWORD;
  Index, Count: Integer;
  AppDirectory: String;
begin
  Result := 0;
  if not K32EnumProcesses(ProcessIds, MaxProcessCount * ProcessIdBytes, Returned) then begin
    Log(Format('Could not list the processes: error %d', [DLLGetLastError]));
    Exit;
  end;
  if Returned = MaxProcessCount * ProcessIdBytes then Log('The process list may be truncated.');
  AppDirectory := RealDirectory(ExpandConstant('{app}'));
  Count := Returned div ProcessIdBytes;
  for Index := 0 to Count - 1 do
    if StopServer(ProcessIds[Index], AppDirectory) then Result := Result + 1;
end;

{ A scanner can hold a file for a moment. }
function RenameWithRetry(const Source, Target: String): Boolean;
var
  Round: Integer;
begin
  Result := False;
  for Round := 1 to ReleaseRounds do begin
    Result := RenameFile(Source, Target);
    if Result then Exit;
    Sleep(ReleaseDelayMs);
  end;
end;

{ /NOCLOSEAPPLICATIONS, unless a switch that asks for closing is also given. }
function ClosingRefused: Boolean;
var
  Index: Integer;
  Refused, Requested: Boolean;
begin
  Refused := False;
  Requested := False;
  for Index := 1 to ParamCount do begin
    if CompareText(ParamStr(Index), '/NOCLOSEAPPLICATIONS') = 0 then Refused := True;
    if (CompareText(ParamStr(Index), '/CLOSEAPPLICATIONS') = 0) or
       (CompareText(ParamStr(Index), '/FORCECLOSEAPPLICATIONS') = 0) then Requested := True;
  end;
  Result := Refused and not Requested;
end;

{ Removes the server file, so that no client can start it during the copy. Renaming closes the
  door, and deleting proves that nothing runs it: a running program cannot be deleted. }
function ReleaseServerFile: Boolean;
var
  Server, Aside: String;
  Round, Stopped: Integer;
  MayStop: Boolean;
begin
  Server := ExpandConstant('{app}\') + ServerFileName;
  Aside := Server + AsideSuffix;
  Result := True;
  if FileExists(Server) then begin
    if FileExists(Aside) then DeleteFile(Aside);
    Result := RenameWithRetry(Server, Aside);
    if not Result then begin
      Log('The server file could not be renamed; nothing was changed.');
      Exit;
    end;
  end else if not FileExists(Aside) then Exit;

  MayStop := not ClosingRefused;
  Stopped := 0;
  Result := False;
  for Round := 1 to ReleaseRounds do begin
    if MayStop then Stopped := Stopped + StopServers;
    Result := DeleteFile(Aside);
    if Result then Break;
    Sleep(ReleaseDelayMs);
  end;
  Log(Format('Servers stopped: %d', [Stopped]));
  if not Result then begin
    if RenameWithRetry(Aside, Server) then Log('The server file is still in use; it was put back.')
    else Log('The server file is still in use and could not be put back: ' + Aside);
  end;
end;

{ Everything that can fail happens here, before the first file is replaced. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not ReleaseServerFile then Result := ExpandConstant('{cm:ServerStillRunning}');
end;

procedure InitializeWizard;
var
  Selected, CodexHome, ClaudeHome, GeminiHome: String;
begin
  { The window title has no version while the welcome page is enabled. }
  WizardForm.WelcomeLabel2.Caption := 'Winsight {#AppVersion}' + #13#10#13#10 + ExpandConstant('{cm:Intro}');
  Selected := '';
  CodexHome := GetEnv('CODEX_HOME');
  if CodexHome = '' then CodexHome := AddBackslash(GetEnv('USERPROFILE')) + '.codex';
  if DirExists(CodexHome) then Selected := 'codex';
  if DirExists(ExpandConstant('{userappdata}\Claude')) then Selected := Selected + ',claude_desktop';
  ClaudeHome := GetEnv('CLAUDE_CONFIG_DIR');
  if ClaudeHome = '' then ClaudeHome := AddBackslash(GetEnv('USERPROFILE')) + '.claude';
  if FileExists(AddBackslash(GetEnv('USERPROFILE')) + '.claude.json') or DirExists(ClaudeHome) then Selected := Selected + ',claude_code';
  GeminiHome := GetEnv('GEMINI_CLI_HOME');
  if GeminiHome = '' then GeminiHome := GetEnv('USERPROFILE');
  if DirExists(AddBackslash(GeminiHome) + '.gemini') then Selected := Selected + ',gemini';
  if not WizardSilent then WizardSelectTasks(Selected);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Clients, Options: String;
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then begin
    Clients := '';
    if WizardIsTaskSelected('codex') then Clients := 'codex';
    if WizardIsTaskSelected('claude_desktop') then Clients := Clients + ',claude-desktop';
    if WizardIsTaskSelected('claude_code') then Clients := Clients + ',claude-code';
    if WizardIsTaskSelected('gemini') then Clients := Clients + ',gemini';
    Options := '';
    if WizardIsTaskSelected('yield_to_user') then Options := ' --yield-ms {#YieldToUserMs}';
    ConfigurationFailed := not Exec(ExpandConstant('{app}\configure\winsight-configure.exe'),
      'install "' + ExpandConstant('{app}\winsight-mcp.exe') + '" "' + Clients + '"' + Options,
      ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
    if not ConfigurationFailed then ConfigurationFailed := ResultCode <> 0;
    if ConfigurationFailed then begin
      Log('Client registration failed; see Winsight setup log.');
      if not WizardSilent then MsgBox(ExpandConstant('{cm:ConfigurationFailed}'), mbError, MB_OK);
    end;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpFinished then begin
    if ConfigurationFailed then WizardForm.FinishedLabel.Caption := ExpandConstant('{cm:ConfigurationFailed}')
    else WizardForm.FinishedLabel.Caption := ExpandConstant('{cm:Finished}');
  end;
end;

function GetCustomSetupExitCode: Integer;
begin
  if ConfigurationFailed then Result := 3 else Result := 0;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  Succeeded: Boolean;
begin
  if CurUninstallStep <> usUninstall then Exit;
  if FileExists(ExpandConstant('{app}\client-registration.json')) then begin
    Succeeded := Exec(ExpandConstant('{app}\configure\winsight-configure.exe'),
      'uninstall "' + ExpandConstant('{app}\winsight-mcp.exe') + '" manifest',
      ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
    if Succeeded then Succeeded := ResultCode = 0;
    if not Succeeded then begin
      if not UninstallSilent then MsgBox(ExpandConstant('{cm:UninstallFailed}'), mbError, MB_OK);
      Abort;
    end;
  end;
end;
