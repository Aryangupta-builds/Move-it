; Inno Setup 6.3+ script - builds inner-out\MOVE-IT-Inner.exe (embedded in the custom MOVE-IT-Setup.exe window, see installer\setup-window\)
; Features used: WizardStyle=modern, several image files per setting (100/125/150/200 % scaling, Inno 6.0+), [Messages], CreateCustomPage, ShellExec.
; NOT used: 'modern dynamic' (needs 6.4+) and custom wizard fonts. The images come from tools\make_wizard_images.py (run it, then commit the Assets\wizard-*.bmp files).
#define AppVer "2.0.0"
#ifndef PublishDir
  #define PublishDir "..\publish"
#endif

[Setup]
; AppId stays "MoveIt" so version 1.2 installs are upgraded, not duplicated
AppId=MoveIt
AppName=Move It
AppVersion={#AppVer}
AppVerName=Move It {#AppVer}
VersionInfoVersion={#AppVer}
AppPublisher=Aryan Gupta
DefaultDirName={autopf}\MOVE IT
DisableWelcomePage=no
DisableProgramGroupPage=yes
; the plain Inno exe is only the inner part of the custom setup window (installer\setup-window\). It must never be shipped, so it has its own name and folder.
OutputBaseFilename=MOVE-IT-Inner
OutputDir=..\inner-out
SetupIconFile=..\Assets\logo.ico
WizardImageFile=..\Assets\wizard-100.bmp,..\Assets\wizard-125.bmp,..\Assets\wizard-150.bmp,..\Assets\wizard-200.bmp
WizardSmallImageFile=..\Assets\wizard-small-100.bmp,..\Assets\wizard-small-125.bmp,..\Assets\wizard-small-150.bmp,..\Assets\wizard-small-200.bmp
UninstallDisplayIcon={app}\MoveIt.exe
UninstallDisplayName=Move It
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog commandline
UsedUserAreasWarning=no
; setup closes Move It itself (see PrepareToInstall): the plain Windows "applications are using files" page is never shown
CloseApplications=no
WizardStyle=modern
; the tasks page leads straight to the Install button (no extra "ready" page), like a game / emulator setup
DisableReadyPage=yes
; one big window, same percent in both directions so the hero picture is not stretched
WizardSizePercent=140,140
; weak PCs: a second click on Setup while the first one is still starting does not start a second installer; the compiler uses its own process (less memory while building)
SetupMutex=MoveItSetupMutex
LZMAUseSeparateProcess=yes
; no extra restart check or folder-in-use scan: Move It is closed by PrepareToInstall, and nothing else is shared
RestartApplications=no

[Messages]
WelcomeLabel1=Move It
WelcomeLabel2=Move everything between any device.%n%nFiles, photos and whole folders go straight between your laptop, PC and phone. No cloud, no account.%n%nSetup takes about a minute.
WizardSelectTasks=Make it yours
SelectTasksDesc=Pick what setup should add.
SelectTasksLabel2=Tick the boxes you want. You can change all of this later in Windows.
FinishedHeadingLabel=Move It is ready
FinishedLabel=Setup is done. Tick the box below to open Move It now, then click Finish.
FinishedLabelNoIcons=Setup is done. Click Finish to close it.

[Tasks]
Name: "desktopicon"; Description: "Add a shortcut on the desktop"; GroupDescription: "Shortcuts:"
Name: "startmenu"; Description: "Add a shortcut in the Start menu"; GroupDescription: "Shortcuts:"
Name: "startup"; Description: "Start Move It when I sign in to Windows"; GroupDescription: "Options:"; Flags: unchecked

[InstallDelete]
; shortcuts left by 1.2
Type: files; Name: "{autoprograms}\MoveIt\MoveIt.lnk"
Type: dirifempty; Name: "{autoprograms}\MoveIt"
Type: files; Name: "{autodesktop}\MoveIt.lnk"
; shortcuts named "MOVE IT" (1.3 / 1.4): removed first, so the new "Move It" shortcut is created with the right spelling (file names ignore case, so a plain overwrite would keep the old capital letters)
Type: files; Name: "{autoprograms}\MOVE IT.lnk"
Type: files; Name: "{autodesktop}\MOVE IT.lnk"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
; the right-click helper (built by tools\build_shellext.ps1). Optional: without it the plain registry verb below is used. restartreplace: Explorer keeps the DLL loaded, so an update is finished after a restart instead of failing.
Source: "..\shellext\bin\MoveItMenu.dll"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist restartreplace uninsrestartdelete

[Icons]
Name: "{autoprograms}\Move It"; Filename: "{app}\MoveIt.exe"; Tasks: startmenu
Name: "{autodesktop}\Move It"; Filename: "{app}\MoveIt.exe"; Tasks: desktopicon
; right-click files or folders in File Explorer > Send to > Move It
Name: "{usersendto}\Move It"; Filename: "{app}\MoveIt.exe"

[Registry]
; right-click files or folders in File Explorer > "Share with MOVE IT" (Windows 11: under "Show more options").
; HKA = HKCU for an "only for me" install, HKLM for an all-users install. One fixed key name, so an update cannot add a second entry; uninstall removes it.
Root: HKA; Subkey: "Software\Classes\AllFilesystemObjects\shell\MoveIt.Share"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Share with MOVE IT"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\AllFilesystemObjects\shell\MoveIt.Share"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\MoveIt.exe,0"
; a cascading menu: Share with MOVE IT > Locally / Globally. SubCommands = "" tells Explorer to read the entries under \shell. The old direct command is gone (an update replaces it).
Root: HKA; Subkey: "Software\Classes\AllFilesystemObjects\shell\MoveIt.Share"; ValueType: string; ValueName: "SubCommands"; ValueData: ""
; Player = also offered for several selected items (Explorer shows it for up to 100)
Root: HKA; Subkey: "Software\Classes\AllFilesystemObjects\shell\MoveIt.Share"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"
Root: HKA; Subkey: "Software\Classes\AllFilesystemObjects\shell\MoveIt.Share\shell\1Locally"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Locally (same Wi-Fi)"
Root: HKA; Subkey: "Software\Classes\AllFilesystemObjects\shell\MoveIt.Share\shell\1Locally"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"
Root: HKA; Subkey: "Software\Classes\AllFilesystemObjects\shell\MoveIt.Share\shell\1Locally\command"; ValueType: string; ValueName: ""; ValueData: """{app}\MoveIt.exe"" --share --local ""%1"""
Root: HKA; Subkey: "Software\Classes\AllFilesystemObjects\shell\MoveIt.Share\shell\2Globally"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Globally (anywhere)"
Root: HKA; Subkey: "Software\Classes\AllFilesystemObjects\shell\MoveIt.Share\shell\2Globally"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"
Root: HKA; Subkey: "Software\Classes\AllFilesystemObjects\shell\MoveIt.Share\shell\2Globally\command"; ValueType: string; ValueName: ""; ValueData: """{app}\MoveIt.exe"" --share --global ""%1"""
; Send to a device (laptop or phone): same entry as the Store menu (shellext/MoveItMenu.cpp). Plain paths, exactly what the Send to shortcut starts MoveIt.exe with: the question "which device?" comes next, nothing is sent before the person picks one.
Root: HKA; Subkey: "Software\Classes\AllFilesystemObjects\shell\MoveIt.Share\shell\3SendToDevice"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Send to a device (laptop or phone)"
Root: HKA; Subkey: "Software\Classes\AllFilesystemObjects\shell\MoveIt.Share\shell\3SendToDevice"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"
Root: HKA; Subkey: "Software\Classes\AllFilesystemObjects\shell\MoveIt.Share\shell\3SendToDevice\command"; ValueType: string; ValueName: ""; ValueData: """{app}\MoveIt.exe"" ""%1"""
; right-click a folder > "Organize this folder with MOVE IT" (Phase 10): opens the Folder Organizer with that folder chosen. One folder only. Nothing is moved until the person previews and presses "Sort now". Uninstall removes it.
Root: HKA; Subkey: "Software\Classes\Directory\shell\MoveIt.Organize"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Organize this folder with MOVE IT"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Directory\shell\MoveIt.Organize"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\MoveIt.exe,0"
Root: HKA; Subkey: "Software\Classes\Directory\shell\MoveIt.Organize"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"
Root: HKA; Subkey: "Software\Classes\Directory\shell\MoveIt.Organize\command"; ValueType: string; ValueName: ""; ValueData: """{app}\MoveIt.exe"" --organize ""%1"""
; With MoveItMenu.dll installed, Explorer asks it (ExplorerCommandHandler) and the entry is shown ONLY when two or more folders are selected, with the whole selection in one start. Without the DLL, the plain verb below is used (it cannot count, so it also shows for one folder).
Root: HKA; Subkey: "Software\Classes\CLSID\{{9D4E2B7C-1A6F-4C3D-8E52-3B7A9F0C6D28}\InProcServer32"; ValueType: string; ValueName: ""; ValueData: "{app}\MoveItMenu.dll"; Flags: uninsdeletekey; Check: ShellDllPresent
Root: HKA; Subkey: "Software\Classes\CLSID\{{9D4E2B7C-1A6F-4C3D-8E52-3B7A9F0C6D28}\InProcServer32"; ValueType: string; ValueName: "ThreadingModel"; ValueData: "Apartment"; Check: ShellDllPresent
Root: HKA; Subkey: "Software\Classes\Directory\shell\MoveIt.SyncFolders"; ValueType: string; ValueName: "ExplorerCommandHandler"; ValueData: "{{9D4E2B7C-1A6F-4C3D-8E52-3B7A9F0C6D28}"; Check: ShellDllPresent
; select two or more folders, right-click > "Sync selected folders with MOVE IT" (Upgrade Phase 3): opens the Sync Setup page with the folders listed. Nothing syncs until the person chooses the direction and confirms.
; Explorer starts one MoveIt.exe per selected folder (MultiSelectModel Player); the running Move It waits until they stop arriving and shows ONE setup page. The page lists every folder it received and has an Add folder button. Uninstall removes it.
Root: HKA; Subkey: "Software\Classes\Directory\shell\MoveIt.SyncFolders"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Sync selected folders with MOVE IT"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Directory\shell\MoveIt.SyncFolders"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\MoveIt.exe,0"
Root: HKA; Subkey: "Software\Classes\Directory\shell\MoveIt.SyncFolders"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"
Root: HKA; Subkey: "Software\Classes\Directory\shell\MoveIt.SyncFolders\command"; ValueType: string; ValueName: ""; ValueData: """{app}\MoveIt.exe"" --sync ""%1"""; Check: not ShellDllPresent

[Run]
; keep TCP 50507 for Move It: Windows (Hyper-V / WSL) can otherwise reserve it. Does nothing if it is already taken.
Filename: "netsh"; Parameters: "int ipv4 add excludedportrange protocol=tcp startport=50507 numberofports=1 store=persistent"; Flags: runhidden; Check: IsAdminInstallMode
Filename: "netsh"; Parameters: "advfirewall firewall delete rule name=""MoveIt"""; Flags: runhidden; Check: IsAdminInstallMode
Filename: "netsh"; Parameters: "advfirewall firewall add rule name=""MoveIt"" dir=in action=allow program=""{app}\MoveIt.exe"" profile=any remoteip=localsubnet enable=yes"; Flags: runhidden; Check: IsAdminInstallMode
; one fixed value name = no duplicate startup entries; written for the signed-in user
Filename: "reg.exe"; Parameters: "add HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v MoveIt /t REG_SZ /d ""\""{app}\MoveIt.exe\"" --startup"" /f"; Flags: runhidden runasoriginaluser; Tasks: startup
Filename: "reg.exe"; Parameters: "delete HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v MoveIt /f"; Flags: runhidden runasoriginaluser; Tasks: not startup
Filename: "{app}\MoveIt.exe"; Description: "Launch Move It"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\MOVE-IT-Uninstall.exe"
Type: filesandordirs; Name: "{app}"
; an old "MOVE IT" shortcut that an earlier version left behind goes too (same file name as "Move It" on Windows)
Type: files; Name: "{autoprograms}\MOVE IT.lnk"
Type: files; Name: "{autodesktop}\MOVE IT.lnk"
Type: files; Name: "{autoprograms}\Move It.lnk"
Type: files; Name: "{autodesktop}\Move It.lnk"

[UninstallRun]
Filename: "netsh"; Parameters: "advfirewall firewall delete rule name=""MoveIt"""; Flags: runhidden; RunOnceId: "fw"; Check: IsAdminInstallMode
Filename: "netsh"; Parameters: "int ipv4 delete excludedportrange protocol=tcp startport=50507 numberofports=1 store=persistent"; Flags: runhidden; RunOnceId: "port"; Check: IsAdminInstallMode

[Code]
// true when the right-click helper DLL was installed (Files are installed before Registry entries are written)
function ShellDllPresent: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\MoveItMenu.dll'));
end;

const
  AccentDark = $FF913E;    { #3E91FF - Inno Setup colours are BGR }
  AccentLight = $EB6325;   { #2563EB }
  ReportUrl = 'https://github.com/Aryangupta-builds/Move-it/issues';

var
  IsLight: Boolean;
  Bg, Card, Txt, Muted, Accent: TColor;
  FactsPage: TWizardPage;
  ReportLink: TNewStaticText;

procedure ReportLinkClick(Sender: TObject);
var ErrorCode: Integer;
begin
  ShellExec('open', ReportUrl, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;

{ Windows "app mode" (Settings > Personalization > Colors). Light when the value is missing (old Windows). }
function AppsUseLightTheme: Boolean;
var V: Cardinal;
begin
  Result := True;
  if RegQueryDWordValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Themes\Personalize', 'AppsUseLightTheme', V) then
    Result := (V <> 0);
end;

{ one palette for the whole wizard; every page gets a background and a text colour from it, so nothing is ever dark-on-dark or light-on-light }
procedure PickColors;
begin
  IsLight := AppsUseLightTheme;
  if IsLight then
  begin
    Bg := $FAF6F5;      { #F5F6FA }
    Card := $FFFFFF;
    Txt := $16100E;     { #0E1016 }
    Muted := $73645D;   { #5D6473 }
    Accent := AccentLight;
  end else
  begin
    Bg := $100B0B;      { #0B0B10 }
    Card := $1E1814;    { #14181E }
    Txt := $F6F4F4;     { #F4F4F6 }
    Muted := $B5A9A1;   { #A1A9B5 }
    Accent := AccentDark;
  end;
end;

procedure StyleLabel(L: TNewStaticText; Size: Integer; Bold: Boolean; Col: TColor);
begin
  L.Font.Color := Col;
  L.Font.Size := Size;
  if Bold then L.Font.Style := [fsBold];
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
  Sym.Font.Size := 16;
  Sym.Font.Color := Accent;
  Sym.Caption := Symbol;

  Hd := TNewStaticText.Create(Page);
  Hd.Parent := Page.Surface;
  Hd.Left := ScaleX(34);
  Hd.Top := Top;
  Hd.AutoSize := True;
  Hd.Font.Style := [fsBold];
  Hd.Font.Size := 12;
  Hd.Font.Color := Txt;
  Hd.Caption := Head;

  Tx := TNewStaticText.Create(Page);
  Tx.Parent := Page.Surface;
  Tx.Left := ScaleX(34);
  Tx.Top := Top + ScaleY(20);
  Tx.AutoSize := False;
  Tx.WordWrap := True;
  Tx.Width := Page.SurfaceWidth - ScaleX(34);
  Tx.Height := ScaleY(34);
  Tx.Font.Size := 10;
  Tx.Font.Color := Muted;
  Tx.Caption := Body;

  Result := Top + ScaleY(62);
end;

procedure ApplyTheme;
begin
  PickColors;
  { every surface: the window, the welcome and finish pages (they are NOT children of the inner page), the inner pages, the header }
  WizardForm.Color := Bg;
  WizardForm.WelcomePage.Color := Bg;
  WizardForm.FinishedPage.Color := Bg;
  WizardForm.InnerPage.Color := Bg;
  WizardForm.MainPanel.Color := Bg;
  WizardForm.Bevel.Visible := False;
  WizardForm.Bevel1.Visible := False;
  { header of the inner pages: smaller title so it is not cut off, description right under it }
  StyleLabel(WizardForm.PageNameLabel, 13, True, Txt);
  WizardForm.PageDescriptionLabel.Font.Color := Muted;
  WizardForm.PageDescriptionLabel.Top := WizardForm.PageNameLabel.Top + ScaleY(26);
  { welcome + finish: huge title, muted body }
  StyleLabel(WizardForm.WelcomeLabel1, 30, True, Txt);
  WizardForm.WelcomeLabel1.Height := ScaleY(56);
  StyleLabel(WizardForm.WelcomeLabel2, 11, False, Muted);
  StyleLabel(WizardForm.FinishedHeadingLabel, 26, True, Txt);
  WizardForm.FinishedHeadingLabel.Height := ScaleY(50);
  StyleLabel(WizardForm.FinishedLabel, 11, False, Muted);
  { install folder page }
  WizardForm.DirEdit.Color := Card;
  WizardForm.DirEdit.Font.Color := Txt;
  WizardForm.SelectDirLabel.Font.Color := Muted;
  WizardForm.SelectDirBrowseLabel.Font.Color := Muted;
  WizardForm.DiskSpaceLabel.Font.Color := Muted;
  { lists and progress texts }
  WizardForm.TasksList.Color := Card;
  WizardForm.TasksList.Font.Color := Txt;
  WizardForm.TasksList.Font.Size := 11;
  WizardForm.SelectTasksLabel.Font.Color := Muted;
  WizardForm.RunList.Color := Card;
  WizardForm.RunList.Font.Color := Txt;
  WizardForm.RunList.Font.Size := 11;
  StyleLabel(WizardForm.StatusLabel, 13, True, Txt);
  WizardForm.FilenameLabel.Font.Color := Muted;
  { the main button is bold; its size and place are left to Setup (a wider Next button used to cover Cancel) }
  WizardForm.NextButton.Font.Style := [fsBold];
end;

procedure InitializeWizard;
var Y: Integer; Foot: TNewStaticText;
begin
  ApplyTheme;
  { page 2: what setup will do (replaces the old plain information text box; same facts as install-notes.txt) }
  FactsPage := CreateCustomPage(wpWelcome, 'Before you install', 'Four quick things to know.');
  FactsPage.Surface.Color := Bg;
  Y := ScaleY(4);
  Y := AddFact(FactsPage, Y, #$2194, 'Direct transfers', 'Files go straight between your devices on your local network.');
  Y := AddFact(FactsPage, Y, #$25C6, 'Firewall', 'An administrator install adds a Windows Firewall rule so your phone and laptops on the same Wi-Fi can reach Move It (home, work or public Wi-Fi, but only devices on your own network, never the internet). An "Only for me" install adds none: allow access when Windows asks.');
  Y := AddFact(FactsPage, Y, #$25B6, 'Starting with Windows', 'Off, unless you tick it on the next page.');
  Y := AddFact(FactsPage, Y, #$25CF, 'Your settings', 'Settings and history live in %LOCALAPPDATA%\MoveIt. Uninstall keeps them unless you choose to delete them.');

  Foot := TNewStaticText.Create(FactsPage);
  Foot.Parent := FactsPage.Surface;
  Foot.Left := 0;
  Foot.Top := Y + ScaleY(2);
  Foot.AutoSize := False;
  Foot.WordWrap := True;
  Foot.Width := FactsPage.SurfaceWidth;
  Foot.Height := ScaleY(40);
  Foot.Font.Color := Muted;
#ifdef Signed
  Foot.Caption := 'Good to know: this installer is code-signed. Windows shows who published it before you continue. A brand-new release can still get a short SmartScreen notice.';
#else
  Foot.Caption := 'Good to know: this installer is not code-signed, so Windows SmartScreen may show a warning. Choose "More info", then "Run anyway".';
#endif

  { finish page: link to report a problem }
  ReportLink := TNewStaticText.Create(WizardForm);
  ReportLink.Parent := WizardForm.FinishedPage;
  ReportLink.Caption := 'Report a problem';
  ReportLink.Cursor := crHand;
  ReportLink.Font.Color := Accent;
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

{ MOVE IT is closed here, quietly, so the plain Windows "these applications are using files" page (black and unreadable) never appears }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var Code: Integer;
begin
  Result := '';
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /T /IM MoveIt.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(700);
end;

{ fallback only: if someone runs unins000.exe directly (the normal Uninstall button opens the custom MOVE IT window instead), keep Inno's own uninstall window readable too }
procedure InitializeUninstallProgressForm;
begin
  PickColors;
  UninstallProgressForm.Color := Bg;
  UninstallProgressForm.InnerPage.Color := Bg;
  UninstallProgressForm.StatusLabel.Font.Color := Txt;
  UninstallProgressForm.StatusLabel.Font.Size := 11;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var D: String;
begin
  if Step <> usPostUninstall then exit;
  RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'MoveIt');
  D := ExpandConstant('{localappdata}\MoveIt');
  if DirExists(D) and (SuppressibleMsgBox('Also delete Move It settings and transfer history?' + #13#10 +
     'Your received files are not deleted.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
  begin
    { only these files: the Incoming folder can still hold received files }
    DeleteFile(D + '\settings.json');
    DeleteFile(D + '\history.json');
    DeleteFile(D + '\crash.log');
    RemoveDir(D);
  end;
end;
