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
CloseApplications=force
RestartApplications=no
SetupLogging=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"

[Messages]
; A client may start its server again right after setup closed it; the default text does not say what to do then.
english.ErrorReplacingExistingFile=A file could not be replaced, usually because an application started Winsight again. Close the applications that use Winsight, then choose Try again.
french.ErrorReplacingExistingFile=Un fichier n'a pas pu être remplacé, en général parce qu'une application a relancé Winsight. Fermez les applications qui utilisent Winsight, puis choisissez Recommencer.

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
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "client-registration.json"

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
var
  ConfigurationFailed: Boolean;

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
