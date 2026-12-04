; Inno Setup 6.3+ script - builds MOVE-IT-Setup.exe
; Features used: WizardStyle=modern, several image files per setting (100/125/150/200 % scaling, Inno 6.0+), [Messages], CreateCustomPage, ShellExec.
; NOT used: 'modern dynamic' (needs 6.4+) and custom wizard fonts. The images come from tools\make_wizard_images.py (run it, then commit the Assets\wizard-*.bmp files).
#define AppVer "1.4.0"
#ifndef PublishDir
  #define PublishDir "publish"
#endif

[Setup]
; AppId stays "MoveIt" so version 1.2 installs are upgraded, not duplicated
AppId=MoveIt
AppName=MOVE IT
AppVersion={#AppVer}
AppVerName=MOVE IT {#AppVer}
VersionInfoVersion={#AppVer}
AppPublisher=Aryan Gupta
DefaultDirName={autopf}\MOVE IT
DisableWelcomePage=no
DisableProgramGroupPage=yes
OutputBaseFilename=MOVE-IT-Setup
OutputDir=installer-out
SetupIconFile=Assets\logo.ico
WizardImageFile=Assets\wizard-100.bmp,Assets\wizard-125.bmp,Assets\wizard-150.bmp,Assets\wizard-200.bmp
WizardSmallImageFile=Assets\wizard-small-100.bmp,Assets\wizard-small-125.bmp,Assets\wizard-small-150.bmp,Assets\wizard-small-200.bmp
UninstallDisplayIcon={app}\MoveIt.exe
UninstallDisplayName=MOVE IT
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog commandline
UsedUserAreasWarning=no
CloseApplications=yes
WizardStyle=modern
; the tasks page leads straight to the Install button (no extra "ready" page), like a game / emulator setup
DisableReadyPage=yes
WizardSizePercent=120,110

[Messages]
WelcomeLabel1=MOVE IT
WelcomeLabel2=Move everything between any device.%n%nFiles, photos and whole folders go straight between your laptop, PC and phone. No cloud, no account.%n%nSetup takes about a minute.
WizardSelectTasks=Make it yours
SelectTasksDesc=Pick what setup should add.
SelectTasksLabel2=Tick the boxes you want. You can change all of this later in Windows.
FinishedHeadingLabel=MOVE IT is ready
FinishedLabel=Setup is done. Tick the box below to open MOVE IT now, then click Finish.
FinishedLabelNoIcons=Setup is done. Click Finish to close it.

[Tasks]
Name: "desktopicon"; Description: "Add a shortcut on the desktop"; GroupDescription: "Shortcuts:"
Name: "startmenu"; Description: "Add a shortcut in the Start menu"; GroupDescription: "Shortcuts:"
Name: "startup"; Description: "Start MOVE IT when I sign in to Windows"; GroupDescription: "Options:"; Flags: unchecked

[InstallDelete]
; shortcuts left by 1.2
Type: files; Name: "{autoprograms}\MoveIt\MoveIt.lnk"
Type: dirifempty; Name: "{autoprograms}\MoveIt"
Type: files; Name: "{autodesktop}\MoveIt.lnk"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\MOVE IT"; Filename: "{app}\MoveIt.exe"; Tasks: startmenu
Name: "{autodesktop}\MOVE IT"; Filename: "{app}\MoveIt.exe"; Tasks: desktopicon

[Run]
Filename: "netsh"; Parameters: "advfirewall firewall delete rule name=""MoveIt"""; Flags: runhidden; Check: IsAdminInstallMode
Filename: "netsh"; Parameters: "advfirewall firewall add rule name=""MoveIt"" dir=in action=allow program=""{app}\MoveIt.exe"" profile=private enable=yes"; Flags: runhidden; Check: IsAdminInstallMode
; one fixed value name = no duplicate startup entries; written for the signed-in user
Filename: "reg.exe"; Parameters: "add HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v MoveIt /t REG_SZ /d ""\""{app}\MoveIt.exe\"" --startup"" /f"; Flags: runhidden runasoriginaluser; Tasks: startup
Filename: "reg.exe"; Parameters: "delete HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v MoveIt /f"; Flags: runhidden runasoriginaluser; Tasks: not startup
Filename: "{app}\MoveIt.exe"; Description: "Launch MOVE IT"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "netsh"; Parameters: "advfirewall firewall delete rule name=""MoveIt"""; Flags: runhidden; RunOnceId: "fw"; Check: IsAdminInstallMode

[Code]
const
  AccentColor = $FF913E;   { #3E91FF - Inno Setup colours are BGR }
  ReportUrl = 'https://github.com/Aryangupta-builds/Move-it/issues';

var
  FactsPage: TWizardPage;
  ReportLink: TNewStaticText;

procedure ReportLinkClick(Sender: TObject);
var ErrorCode: Integer;
begin
  ShellExec('open', ReportUrl, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;

{ one fact row: a coloured symbol, a bold heading and a short text. Returns the Top of the next row. }
function AddFact(Page: TWizardPage; Top: Integer; const Symbol, Head, Body: String): Integer;
var Sym, Hd, Tx: TNewStaticText;
begin
  Sym := TNewStaticText.Create(Page);
  Sym.Parent := Page.Surface;
  Sym.Left := 0;
  Sym.Top := Top;
  Sym.AutoSize := True;
  Sym.Font.Size := 14;
  Sym.Font.Color := AccentColor;
  Sym.Caption := Symbol;

  Hd := TNewStaticText.Create(Page);
  Hd.Parent := Page.Surface;
  Hd.Left := ScaleX(30);
  Hd.Top := Top;
  Hd.AutoSize := True;
  Hd.Font.Style := [fsBold];
  Hd.Font.Size := 11;
  Hd.Font.Color := $FFFFFF;
  Hd.Caption := Head;

  Tx := TNewStaticText.Create(Page);
  Tx.Parent := Page.Surface;
  Tx.Left := ScaleX(30);
  Tx.Top := Top + ScaleY(17);
  Tx.AutoSize := False;
  Tx.WordWrap := True;
  Tx.Width := Page.SurfaceWidth - ScaleX(30);
  Tx.Height := ScaleY(32);
  Tx.Font.Color := $B5A9A1;
  Tx.Caption := Body;

  Result := Top + ScaleY(54);
end;

{ ---------- dark "launcher" look: near-black window, big white headings, blue accent (like the BlueStacks / game-launcher setups) ---------- }
const
  BgColor = $100B0B;      { #0B0B10 }
  CardColor = $1E1814;    { #14181E }
  TextColor = $FFFFFF;
  MutedColor = $B5A9A1;   { #A1A9B5 }

procedure DarkLabel(L: TNewStaticText; Size: Integer; Bold: Boolean; Col: TColor);
begin
  L.Font.Color := Col;
  L.Font.Size := Size;
  if Bold then L.Font.Style := [fsBold];
end;

procedure ApplyDarkTheme;
begin
  WizardForm.Color := BgColor;
  WizardForm.InnerPage.Color := BgColor;
  WizardForm.MainPanel.Color := BgColor;
  WizardForm.Bevel.Visible := False;
  WizardForm.Bevel1.Visible := False;
  WizardForm.PageNameLabel.Font.Color := TextColor;
  WizardForm.PageNameLabel.Font.Size := 14;
  WizardForm.PageDescriptionLabel.Font.Color := MutedColor;
  { welcome + finish: huge title, muted body }
  DarkLabel(WizardForm.WelcomeLabel1, 30, True, TextColor);
  WizardForm.WelcomeLabel1.Height := ScaleY(56);
  WizardForm.WelcomeLabel2.Font.Color := MutedColor;
  WizardForm.WelcomeLabel2.Font.Size := 11;
  DarkLabel(WizardForm.FinishedHeadingLabel, 26, True, TextColor);
  WizardForm.FinishedHeadingLabel.Height := ScaleY(50);
  WizardForm.FinishedLabel.Font.Color := MutedColor;
  WizardForm.FinishedLabel.Font.Size := 11;
  { lists and progress texts }
  WizardForm.TasksList.Color := CardColor;
  WizardForm.TasksList.Font.Color := TextColor;
  WizardForm.TasksList.Font.Size := 10;
  WizardForm.SelectTasksLabel.Font.Color := MutedColor;
  WizardForm.RunList.Color := BgColor;
  WizardForm.RunList.Font.Color := TextColor;
  WizardForm.RunList.Font.Size := 10;
  WizardForm.StatusLabel.Font.Color := TextColor;
  WizardForm.StatusLabel.Font.Size := 12;
  WizardForm.FilenameLabel.Font.Color := MutedColor;
  { bigger buttons, the main one stands out }
  WizardForm.NextButton.Height := ScaleY(34);
  WizardForm.NextButton.Width := ScaleX(120);
  WizardForm.NextButton.Font.Style := [fsBold];
  WizardForm.NextButton.Font.Size := 10;
end;

procedure InitializeWizard;
var Y: Integer; Foot: TNewStaticText;
begin
  ApplyDarkTheme;
  { page 2: what setup will do (replaces the old plain information text box; same facts as install-notes.txt) }
  FactsPage := CreateCustomPage(wpWelcome, 'Before you install', 'Four quick things to know.');
  Y := 0;
  Y := AddFact(FactsPage, Y, #$2194, 'Direct transfers', 'Files go straight between your devices on your local network.');
  Y := AddFact(FactsPage, Y, #$25C6, 'Firewall', 'An administrator install adds a Windows Firewall rule for private networks. An "Only for me" install adds none: allow access when Windows asks.');
  Y := AddFact(FactsPage, Y, #$25B6, 'Starting with Windows', 'Off, unless you tick it on the next page.');
  Y := AddFact(FactsPage, Y, #$25CF, 'Your settings', 'Settings and history live in %LOCALAPPDATA%\MoveIt. Uninstall keeps them unless you choose to delete them.');

  Foot := TNewStaticText.Create(FactsPage);
  Foot.Parent := FactsPage.Surface;
  Foot.Left := 0;
  Foot.Top := Y + ScaleY(2);
  Foot.AutoSize := False;
  Foot.WordWrap := True;
  Foot.Width := FactsPage.SurfaceWidth;
  Foot.Height := ScaleY(34);
  Foot.Font.Color := $B5A9A1;
  Foot.Caption := 'Good to know: this installer is not code-signed, so Windows SmartScreen may show a warning. Choose "More info", then "Run anyway".';

  { finish page: link to report a problem }
  ReportLink := TNewStaticText.Create(WizardForm);
  ReportLink.Parent := WizardForm.FinishedPage;
  ReportLink.Caption := 'Report a problem';
  ReportLink.Cursor := crHand;
  ReportLink.Font.Color := AccentColor;
  ReportLink.Font.Style := [fsUnderline];
  ReportLink.AutoSize := True;
  ReportLink.Left := WizardForm.FinishedLabel.Left;
  ReportLink.Top := WizardForm.RunList.Top + WizardForm.RunList.Height + ScaleY(10);
  ReportLink.OnClick := @ReportLinkClick;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  { the run list gets its final size when the finish page opens: put the link right under it }
  if CurPageID = wpFinished then
    ReportLink.Top := WizardForm.RunList.Top + WizardForm.RunList.Height + ScaleY(10);
end;

{ fallback only: if someone runs unins000.exe directly (the normal Uninstall button opens the custom MOVE IT window instead), keep Inno's own uninstall window dark too }
procedure InitializeUninstallProgressForm;
begin
  UninstallProgressForm.Color := BgColor;
  UninstallProgressForm.InnerPage.Color := BgColor;
  UninstallProgressForm.StatusLabel.Font.Color := TextColor;
  UninstallProgressForm.StatusLabel.Font.Size := 11;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var D: String;
begin
  if Step <> usPostUninstall then exit;
  RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'MoveIt');
  D := ExpandConstant('{localappdata}\MoveIt');
  if DirExists(D) and (SuppressibleMsgBox('Also delete MOVE IT settings and transfer history?' + #13#10 +
     'Your received files are not deleted.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
  begin
    { only these files: the Incoming folder can still hold received files }
    DeleteFile(D + '\settings.json');
    DeleteFile(D + '\history.json');
    DeleteFile(D + '\crash.log');
    RemoveDir(D);
  end;
end;
