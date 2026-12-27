; Instalátor Twinfile (Inno Setup 6.6 nebo novější). Sestaví ho publish.ps1 -Installer, samostatně:
;   ISCC.exe /DVersion=1.2.3 installer\Twinfile.iss
; Instaluje jen pro přihlášeného uživatele, bez práv správce.

#ifndef Version
  #error Chybí číslo verze: /DVersion=1.2.3
#endif
#define Output "..\publish"

[Setup]
; AppId se nesmí změnit, podle něj se pozná předchozí instalace.
AppId={{6B0B7C0E-3C39-4E0B-9C55-6E2F1B7D52A4}
AppName=Twinfile
AppVersion={#Version}
AppVerName=Twinfile {#Version}
AppPublisher=Miroslav Klouda
AppPublisherURL=https://github.com/mklouda4/Twinfile
AppUpdatesURL=https://github.com/mklouda4/Twinfile/releases
VersionInfoVersion={#Version}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
DefaultDirName={autopf}\Twinfile
DisableDirPage=no
DisableProgramGroupPage=yes
SetupIconFile=..\src\Twinfile\Assets\twinfile.ico
UninstallDisplayIcon={app}\Twinfile.exe
UninstallDisplayName=Twinfile
WizardStyle=modern dynamic
Compression=lzma2/max
SolidCompression=yes
OutputDir={#Output}
OutputBaseFilename=Twinfile-setup
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "cs"; MessagesFile: "compiler:Languages\Czech.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
cs.TypeFull=Twinfile i web
en.TypeFull=Twinfile and web
cs.TypeDesktop=Jen Twinfile
en.TypeDesktop=Twinfile only
cs.TypeCustom=Vlastní
en.TypeCustom=Custom
cs.WebComponent=Web: správce souborů v prohlížeči, jen pro tento počítač
en.WebComponent=Web: file manager in the browser, for this computer only
cs.WebShortcut=Spustí správce souborů v prohlížeči
en.WebShortcut=Starts the file manager in the browser
cs.CloseTwinfile=Twinfile je spuštěný. Zavři ho a pokračuj.
en.CloseTwinfile=Twinfile is running. Close it and continue.
cs.CloseWeb=Web Twinfile je spuštěný. Ukonči ho (Ctrl+C v jeho okně) a pokračuj.
en.CloseWeb=The Twinfile web is running. Stop it (Ctrl+C in its window) and continue.
cs.DeleteSettings=Smazat i nastavení, štítky, skripty a uložené servery?%n%n%1%n%nPoužívá je i přenosná verze Twinfile, pokud ji máš.
en.DeleteSettings=Delete settings, tags, scripts and saved servers too?%n%n%1%n%nThe portable version of Twinfile uses them as well, if you have one.

[Types]
Name: "full"; Description: "{cm:TypeFull}"
Name: "desktop"; Description: "{cm:TypeDesktop}"
Name: "custom"; Description: "{cm:TypeCustom}"; Flags: iscustom

[Components]
Name: "main"; Description: "Twinfile"; Types: full desktop custom; Flags: fixed
Name: "web"; Description: "{cm:WebComponent}"; Types: full

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[InstallDelete]
; Zbytky předchozí verze. Jen když ve složce opravdu je web Twinfile, uživatel mohl vybrat i svou složku.
Type: filesandordirs; Name: "{app}\web\wwwroot"; Check: HasWeb

[Files]
Source: "{#Output}\Twinfile.exe"; DestDir: "{app}"; Flags: ignoreversion; Components: main; BeforeInstall: WaitForTwinfile
Source: "{#Output}\web\*"; DestDir: "{app}\web"; Flags: ignoreversion recursesubdirs; Components: web
Source: "{#Output}\web.ps1"; DestDir: "{app}"; Flags: ignoreversion; Components: web
Source: "{#Output}\Twinfile Web.cmd"; DestDir: "{app}"; Flags: ignoreversion; Components: web

[Icons]
Name: "{autoprograms}\Twinfile"; Filename: "{app}\Twinfile.exe"; WorkingDir: "{app}"
; Když web běží na pozadí, má už zástupce od web.ps1 -Install.
Name: "{autoprograms}\Twinfile Web"; Filename: "{app}\Twinfile Web.cmd"; WorkingDir: "{app}"; IconFilename: "{app}\Twinfile.exe"; Comment: "{cm:WebShortcut}"; Components: web; Check: not WebInBackground
Name: "{autodesktop}\Twinfile"; Filename: "{app}\Twinfile.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Twinfile.exe"; Description: "{cm:LaunchProgram,Twinfile}"; Flags: nowait postinstall skipifsilent; Check: not IsUpdate
Filename: "{app}\Twinfile.exe"; Flags: nowait; Check: IsUpdate

[UninstallRun]
; Vrátí Průzkumníka, jinak by po odinstalaci nešly otevírat složky.
Filename: "{app}\Twinfile.exe"; Parameters: "--uninstall"; RunOnceId: "Explorer"

[Code]
var
  Background: Boolean;

function HasWeb: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\web\Twinfile.Web.exe'));
end;

function WebInBackground: Boolean;
begin
  Result := Background;
end;

{ Spuštěný program nejde otevřít pro zápis. }
function IsRunning(const Path: String): Boolean;
var
  Stream: TFileStream;
begin
  Result := False;
  if not FileExists(Path) then
    exit;
  try
    Stream := TFileStream.Create(Path, fmOpenReadWrite or fmShareDenyNone);
    Stream.Free;
  except
    Result := True;
  end;
end;

{ Aktualizace spuštěná z Twinfile (/UPDATE=1): po instalaci ho zase otevře. }
function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:UPDATE|0}') = '1';
end;

function PowerShell(const Arguments: String): Integer;
begin
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), '-NoProfile -NonInteractive ' + Arguments, '', SW_HIDE, ewWaitUntilTerminated, Result) then
    Result := -1;
end;

{ Úlohu po přihlášení zastaví, jen když spouští web z téhle složky. Vrátí, jestli taková je. }
function StopBackground: Boolean;
var
  Folder: String;
begin
  Folder := ExpandConstant('{app}');
  StringChangeEx(Folder, '''', '''''', True);
  Result := PowerShell('-Command "$t = Get-ScheduledTask -TaskName ''Twinfile Web'' -ErrorAction SilentlyContinue; ' +
    'if (-not $t -or -not ([string]$t.Actions[0].Arguments).Contains(''' + Folder + '\web.ps1'')) { exit 0 }; ' +
    'Stop-ScheduledTask -InputObject $t; ' +
    'Get-Process Twinfile.Web -ErrorAction SilentlyContinue | Where-Object Path -eq ''' + Folder + '\web\Twinfile.Web.exe'' | Stop-Process -Force; exit 3"') = 3;
end;

procedure RemoveBackground;
var
  Script: String;
begin
  Script := ExpandConstant('{app}\web.ps1');
  if StopBackground and FileExists(Script) then
    PowerShell('-ExecutionPolicy RemoteSigned -File "' + Script + '" -Uninstall');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  I: Integer;
begin
  { Twinfile se po spuštění aktualizace teprve zavírá. }
  for I := 1 to 60 do
    if IsUpdate and IsRunning(ExpandConstant('{app}\Twinfile.exe')) then
      Sleep(250);
  Background := StopBackground;
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if (CurStep = ssInstall) and not WizardIsComponentSelected('web') and HasWeb then
  begin
    { Web se při změně instalace odebírá. }
    RemoveBackground;
    Background := False;
    DelTree(ExpandConstant('{app}\web'), True, True, True);
    DeleteFile(ExpandConstant('{app}\web.ps1'));
    DeleteFile(ExpandConstant('{app}\Twinfile Web.cmd'));
    DeleteFile(ExpandConstant('{autoprograms}\Twinfile Web.lnk'));
  end;
  if (CurStep = ssPostInstall) and Background then
    Exec(ExpandConstant('{sys}\schtasks.exe'), '/run /tn "Twinfile Web"', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function WaitForClose(const Path, Text: String): Boolean;
begin
  Result := True;
  while Result and IsRunning(Path) do
    Result := SuppressibleMsgBox(Text, mbError, MB_OKCANCEL, IDCANCEL) = IDOK;
end;

{ Běžný Twinfile v tu chvíli už Windows zavřely. Spuštěný jako správce zavřít nejde, na to musí uživatel. }
procedure WaitForTwinfile;
var
  Path: String;
  I: Integer;
begin
  Path := ExpandConstant('{app}\Twinfile.exe');
  for I := 1 to 20 do
    if IsRunning(Path) then
      Sleep(250);
  WaitForClose(Path, CustomMessage('CloseTwinfile'));
end;

function InitializeUninstall: Boolean;
begin
  { Web na pozadí se zastaví sám, až uživatel odinstalaci potvrdí. }
  Result := WaitForClose(ExpandConstant('{app}\Twinfile.exe'), CustomMessage('CloseTwinfile'));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Settings: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    RemoveBackground;
    WaitForClose(ExpandConstant('{app}\web\Twinfile.Web.exe'), CustomMessage('CloseWeb'));
  end;
  if CurUninstallStep = usPostUninstall then
  begin
    Settings := ExpandConstant('{userappdata}\Twinfile');
    if DirExists(Settings) and (SuppressibleMsgBox(FmtMessage(CustomMessage('DeleteSettings'), [Settings]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
      DelTree(Settings, True, True, True);
  end;
end;
