; Die Oberfläche kommt aus der App selbst (SetupWindow). Diese Datei entpackt sie kurz in den
; Temp-Ordner, zeigt sie an und arbeitet danach unsichtbar im Hintergrund (siehe [Code]).
#ifndef AppVer
  #define AppVer "1.2"
#endif
#ifndef AppSource
  #define AppSource "bin\win-x64\publish"
#endif
; Fürs Setup-Fenster nicht nötig (Vorschaubilder, KI-Bibliotheken, fremde Sprachen) – so startet es schneller.
; Gleiche Auswahl wie in NeededByUi unten.
#define NotForUi "\Assets\AppLogo.png,\Assets\Tweaks\*,\??\*,\??-*\*,\???-*\*,\onnxruntime.dll,\DirectML.dll,\Microsoft.Windows.AI.*,\Microsoft.ML.*,\Microsoft.Windows.Search*,\Microsoft.Windows.Widgets*,\Microsoft.Windows.Workloads*,\Microsoft.Asg.*,\Microsoft.DiaSymReader*,\mscordaccore*,\mscordbi.dll"

[Setup]
AppName=Windows Cleaner
AppVersion={#AppVer}
AppPublisher=gitAvelton
AppPublisherURL=https://github.com/gitAvelton/WindowsCleaner
; WICHTIG: Keine AppId hinzufügen/ändern! Die 1.0-Installer wurden ohne AppId
; gebaut – eine neue AppId würde das Update als separates Programm installieren
; statt die 1.0-Version zu ersetzen.
CloseApplications=yes
RestartApplications=yes
DefaultDirName={autopf}\WindowsCleaner
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DefaultGroupName=Windows Cleaner
SetupIconFile=Assets\app.ico
UninstallDisplayIcon={app}\WindowsCleaner.exe
OutputDir=.
OutputBaseFilename=WindowsCleaner-Setup
Compression=lzma
SolidCompression=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
WizardStyle=modern dynamic
WizardBackColorDynamicDark=#202020
LanguageDetectionMethod=uilanguage
; Die Sprache wird im eigenen Setup-Fenster gewählt und mit /LANG übergeben.
ShowLanguageDialog=no
; Updates übernehmen die beim ersten Installieren gewählte Sprache ohne Nachfrage.
UsePreviousLanguage=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[CustomMessages]
english.CreateStartMenuIcon=Create a Start Menu shortcut
german.CreateStartMenuIcon=Startmenüverknüpfung erstellen

[Tasks]
Name: "startmenuicon"; Description: "{cm:CreateStartMenuIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
; Zuerst die Dateien fürs Setup-Fenster (stehen vorn im Archiv und sind schnell entpackt). Inno speichert
; jede Datei nur einmal, die Setup-Datei wird dadurch nicht größer.
Source: "{#AppSource}\Assets\AppLogo.png"; DestDir: "{tmp}\ui\Assets"; Flags: dontcopy
Source: "{#AppSource}\*"; DestDir: "{tmp}\ui"; Excludes: "{#NotForUi}"; Flags: dontcopy recursesubdirs
Source: "{#AppSource}\de-DE\*"; DestDir: "{tmp}\ui\de-DE"; Flags: dontcopy recursesubdirs
Source: "{#AppSource}\en-us\*"; DestDir: "{tmp}\ui\en-us"; Flags: dontcopy recursesubdirs
Source: "{#AppSource}\de\*"; DestDir: "{tmp}\ui\de"; Flags: dontcopy recursesubdirs
; Dieselben Dateien in derselben Reihenfolge installieren, sonst müsste Inno das Archiv ständig von vorn entpacken.
; Der letzte Eintrag nimmt alles, was dabei noch nicht installiert wurde.
Source: "{#AppSource}\Assets\AppLogo.png"; DestDir: "{app}\Assets"; Flags: ignoreversion; AfterInstall: RememberFile
Source: "{#AppSource}\*"; DestDir: "{app}"; Excludes: "{#NotForUi}"; Flags: ignoreversion recursesubdirs; AfterInstall: RememberFile
Source: "{#AppSource}\de-DE\*"; DestDir: "{app}\de-DE"; Flags: ignoreversion recursesubdirs; AfterInstall: RememberFile
Source: "{#AppSource}\en-us\*"; DestDir: "{app}\en-us"; Flags: ignoreversion recursesubdirs; AfterInstall: RememberFile
Source: "{#AppSource}\de\*"; DestDir: "{app}\de"; Flags: ignoreversion recursesubdirs; AfterInstall: RememberFile
Source: "{#AppSource}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: NotYetInstalled

[Registry]
; Gewählte Sprache für die App merken. Bei einer normalen Installation immer setzen,
; bei einem stillen Update nur, wenn noch nichts gespeichert ist – so bleibt eine
; in den Einstellungen der App geänderte Sprache über Updates erhalten.
Root: HKCU; Subkey: "Software\WindowsCleaner"; ValueType: string; ValueName: "Language"; ValueData: "de"; Languages: german; Check: SaveChosenLanguage; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKCU; Subkey: "Software\WindowsCleaner"; ValueType: string; ValueName: "Language"; ValueData: "en"; Languages: english; Check: SaveChosenLanguage; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKCU; Subkey: "Software\WindowsCleaner"; ValueType: string; ValueName: "Language"; ValueData: "de"; Languages: german; Check: not SaveChosenLanguage; Flags: createvalueifdoesntexist uninsdeletevalue uninsdeletekeyifempty
Root: HKCU; Subkey: "Software\WindowsCleaner"; ValueType: string; ValueName: "Language"; ValueData: "en"; Languages: english; Check: not SaveChosenLanguage; Flags: createvalueifdoesntexist uninsdeletevalue uninsdeletekeyifempty

; Beim Deinstallieren mit entfernen, sonst gälte eine spätere Neuinstallation als Update.
Root: HKCU; Subkey: "Software\WindowsCleaner"; ValueType: none; ValueName: "SeenVersion"; Flags: dontcreatekey uninsdeletevalue

[Icons]
Name: "{autoprograms}\Windows Cleaner"; Filename: "{app}\WindowsCleaner.exe"; Tasks: startmenuicon
Name: "{autodesktop}\Windows Cleaner"; Filename: "{app}\WindowsCleaner.exe"; Tasks: desktopicon

[Run]
; Startet die App nach der Installation bzw. nach einem stillen Update neu.
Filename: "{app}\WindowsCleaner.exe"; Description: "{cm:LaunchProgram,Windows Cleaner}"; Flags: nowait postinstall; Check: not StartedByUi

[UninstallRun]
; Geplante Bereinigung beim Deinstallieren mit entfernen.
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""WindowsCleaner_AutoClean"" /F"; Flags: runhidden; RunOnceId: "DeleteAutoCleanTask"

[Code]
// Ablauf: Setup-Datei -> InitializeSetup zeigt das Fenster der App -> dieses startet dieselbe
// Setup-Datei noch einmal mit /VERYSILENT /UI=1, die dann ohne eigene Oberfläche installiert.
// Der Updater (auch der von 1.1) ruft mit /SILENT auf; dann läuft das Fenster von selbst durch.

function SetEnvironmentVariable(Name: String; Value: Cardinal): Boolean;
  external 'SetEnvironmentVariableW@kernel32.dll stdcall';

function HasSwitch(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then
      Result := True;
end;

function StartedByUi: Boolean;
begin
  Result := ExpandConstant('{param:UI|0}') = '1';
end;

// Gewählte Sprache immer speichern; bei einem Update bleibt die in der App eingestellte.
function SaveChosenLanguage: Boolean;
begin
  Result := (not WizardSilent) or (ExpandConstant('{param:SAVELANG|0}') = '1');
end;

// Gleiche Auswahl wie NotForUi oben: nur das Nötige kopieren, damit das Fenster schnell erscheint.
function NeededByUi(const Name: String; IsFolder: Boolean): Boolean;
var
  Skip: TArrayOfString;
  I: Integer;
begin
  Result := True;
  if IsFolder then
  begin
    if CompareText(Name, '\Assets\Tweaks') = 0 then
      Result := False
    else if Pos('\', Copy(Name, 2, 255)) = 0 then
      Result := (CompareText(Name, '\Assets') = 0) or (CompareText(Name, '\Microsoft.UI.Xaml') = 0) or
        (CompareText(Name, '\de') = 0) or (CompareText(Name, '\de-DE') = 0) or (CompareText(Name, '\en-us') = 0);
    Exit;
  end;
  Skip := ['\onnxruntime.dll', '\DirectML.dll', '\Microsoft.Windows.AI.', '\Microsoft.ML.', '\Microsoft.Windows.Search',
    '\Microsoft.Windows.Widgets', '\Microsoft.Windows.Workloads', '\Microsoft.Asg.', '\Microsoft.DiaSymReader', '\mscordaccore', '\mscordbi.dll', '\unins'];
  for I := 0 to GetArrayLength(Skip) - 1 do
    if CompareText(Copy(Name, 1, Length(Skip[I])), Skip[I]) = 0 then
      Result := False;
end;

var
  Installed: TStringList;

procedure RememberFile;
begin
  if Installed = nil then
  begin
    Installed := TStringList.Create;
    Installed.Sorted := True;
  end;
  Installed.Add(Lowercase(ExpandConstant(CurrentFileName)));
end;

// Vor dem Kopieren (Berechnung des Fortschritts) wird geschätzt, danach zählt, was wirklich installiert wurde.
function NotYetInstalled: Boolean;
var
  Name, Folder: String;
begin
  if Installed <> nil then
    Result := Installed.IndexOf(Lowercase(ExpandConstant(CurrentFileName))) < 0
  else
  begin
    Name := Copy(CurrentFileName, Length('{app}') + 1, 1000);
    Folder := ExtractFileDir(Name);
    Result := not NeededByUi(Name, False) or ((Folder <> '\') and (Folder <> '') and not NeededByUi(Folder, True));
  end;
end;

function DwmSetWindowAttribute(Wnd: HWND; Attribute: Cardinal; var Value: Integer; Size: Cardinal): Integer;
  external 'DwmSetWindowAttribute@dwmapi.dll stdcall delayload';

function AllowSetForegroundWindow(ProcessId: Cardinal): Boolean;
  external 'AllowSetForegroundWindow@user32.dll stdcall';

function SplashText(Form: TSetupForm; const Text, FontName: String; Size, Top: Integer; Color: TColor): TNewStaticText;
begin
  Result := TNewStaticText.Create(Form);
  Result.Parent := Form;
  Result.Font.Name := FontName;
  Result.Font.Size := Size;
  Result.Font.Color := Color;
  Result.Caption := Text;
  Result.Left := ScaleX(72);
  Result.Top := ScaleY(Top);
end;

// Gleiche Sprache wie das Fenster danach: bei der Installation die von Windows, sonst die der App.
function SplashMessage(FollowApp: Boolean): String;
var
  Language: String;
begin
  if not (FollowApp and RegQueryStringValue(HKCU, 'Software\WindowsCleaner', 'Language', Language)) then
    if GetUILanguage and $3FF = 7 then
      Language := 'de'
    else
      Language := 'en';
  if Language = 'de' then
    Result := 'Wird vorbereitet...'
  else
    Result := 'Getting things ready...';
end;

// Kleiner Startbildschirm im Aussehen der App, solange entpackt wird.
// Das Setup-Fenster blendet ihn aus, sobald es da ist.
function ShowSplash(const Logo, Text: String): TSetupForm;
var
  Light: Cardinal;
  Image: TBitmapImage;
  Version: TWindowsVersion;
  Regular, Bold: String;
  Value: Integer;
begin
  Result := CreateCustomForm(ScaleX(272), ScaleY(72), False, False);
  Result.BorderStyle := bsNone;
  Result.ClientWidth := ScaleX(272);
  Result.ClientHeight := ScaleY(72);
  Result.Position := poScreenCenter;
  Result.Caption := 'Windows Cleaner';
  if not RegQueryDWordValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Themes\Personalize', 'AppsUseLightTheme', Light) then
    Light := 1;
  if Light = 0 then
    Result.Color := $202020
  else
    Result.Color := $F3F3F3;

  Image := TBitmapImage.Create(Result);
  Image.Parent := Result;
  Image.SetBounds(ScaleX(16), ScaleY(16), ScaleX(40), ScaleY(40));
  Image.Stretch := True;
  Image.BackColor := Result.Color;
  Image.PngImage.LoadFromFile(Logo);

  GetWindowsVersionEx(Version);
  Regular := 'Segoe UI';
  Bold := 'Segoe UI Semibold';
  if Version.Build >= 22000 then
  begin
    Regular := 'Segoe UI Variable Text';
    Bold := 'Segoe UI Variable Text Semibold';
  end;
  if Light = 0 then
  begin
    SplashText(Result, 'Windows Cleaner', Bold, 11, 15, $FFFFFF);
    SplashText(Result, Text, Regular, 9, 38, $C8C8C8);
  end
  else
  begin
    SplashText(Result, 'Windows Cleaner', Bold, 11, 15, $1A1A1A);
    SplashText(Result, Text, Regular, 9, 38, $5D5D5D);
  end;

  // Runde Ecken, Rahmen und Schatten wie bei jedem Windows-11-Fenster (unter Windows 10 ohne Wirkung).
  try
    Value := 1 - Light;
    DwmSetWindowAttribute(Result.Handle, 20, Value, 4);
    Value := 2;
    DwmSetWindowAttribute(Result.Handle, 33, Value, 4);
  except
  end;

  Result.Show;
  Result.Update;
end;
function InitializeSetup: Boolean;
var
  Splash: TSetupForm;
  Ui, Ready, Mode: String;
  Code: Integer;
begin
  Result := True;
  if StartedByUi or HasSwitch('/VERYSILENT') then
    Exit;

  try
    ExtractTemporaryFiles('{tmp}\ui\Assets\AppLogo.png');
    Splash := ShowSplash(ExpandConstant('{tmp}\ui\Assets\AppLogo.png'), SplashMessage(HasSwitch('/SILENT')));
    ExtractTemporaryFiles('{tmp}\ui\*');
    // Vom Updater geerbt: zeigt auf die alte Installation, deren Dateien gleich ersetzt werden.
    SetEnvironmentVariable('MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY', 0);
    Ui := ExpandConstant('{tmp}\ui\WindowsCleaner.exe');
    Ready := ExpandConstant('{tmp}\ready.txt');
    AllowSetForegroundWindow($FFFFFFFF);
    if HasSwitch('/SILENT') then
      Mode := '--setup-update='
    else
      Mode := '--setup=';
    Exec(Ui, '"' + Mode + ExpandConstant('{srcexe}') + '" "--ready=' + Ready + '" --splash=' + IntToStr(Splash.Handle),
      ExpandConstant('{tmp}'), SW_SHOWNORMAL, ewWaitUntilTerminated, Code);
    // Nur wenn das Fenster gar nicht erscheinen konnte, übernimmt zur Sicherheit die Inno-Oberfläche.
    Result := not FileExists(Ready);
  except
    Log('Setup-Fenster: ' + GetExceptionMessage);
  end;
  // Sonst bliebe der Startbildschirm vor der Inno-Oberfläche stehen.
  if Result and (Splash <> nil) then
    Splash.Hide;
end;

var
  LastPercent: Integer;

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
var
  Percent: Integer;
  FileName: String;
begin
  FileName := ExpandConstant('{param:PROGRESS|}');
  if (FileName = '') or (MaxProgress <= 0) then
    Exit;
  Percent := Round(CurProgress * 100.0 / MaxProgress);
  if Percent <> LastPercent then
    if SaveStringToFile(FileName, IntToStr(Percent), False) then
      LastPercent := Percent;
end;

// Update von 1.0/1.1: merken, welche Version bisher lief. Die App zeigt beim ersten Start die Neuerungen seitdem.
procedure CurStepChanged(CurStep: TSetupStep);
var
  Previous: String;
begin
  if (CurStep = ssInstall) and not RegValueExists(HKCU, 'Software\WindowsCleaner', 'SeenVersion') then
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\Windows Cleaner_is1', 'DisplayVersion', Previous) then
      RegWriteStringValue(HKCU, 'Software\WindowsCleaner', 'SeenVersion', Previous);
end;

procedure CopyFolder(const Source, Target, Relative: String);
var
  Find: TFindRec;
  Name: String;
begin
  ForceDirectories(Target + Relative);
  if FindFirst(Source + Relative + '\*', Find) then
  try
    repeat
      Name := Relative + '\' + Find.Name;
      if (Find.Name = '.') or (Find.Name = '..') or
         not NeededByUi(Name, Find.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0) then
        Continue;
      if Find.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then
        CopyFolder(Source, Target, Name)
      else if not CopyFile(Source + Name, Target + Name, False) then
        RaiseException('Kopieren: ' + Name);
    until not FindNext(Find);
  finally
    FindClose(Find);
  end;
end;

// Deinstallation: Das Fenster läuft aus einer Kopie im Temp-Ordner, damit der Programmordner
// vollständig gelöscht werden kann, und ruft dieses Programm mit /VERYSILENT /UI=1 wieder auf.
function InitializeUninstall: Boolean;
var
  Splash: TSetupForm;
  Target, Ready: String;
  Code, I: Integer;
begin
  Result := True;
  if StartedByUi or UninstallSilent then
    Exit;

  Target := GetTempDir + 'WindowsCleaner-Uninstall-' + GetDateTimeString('yyyymmddhhnnss', #0, #0);
  try
    Splash := ShowSplash(ExpandConstant('{app}\Assets\AppLogo.png'), SplashMessage(True));
    Ready := Target + '\ready.txt';
    AllowSetForegroundWindow($FFFFFFFF);
    CopyFolder(ExpandConstant('{app}'), Target, '');
    SetEnvironmentVariable('MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY', 0);
    Result := not Exec(Target + '\WindowsCleaner.exe', '"--setup-uninstall=' + ExpandConstant('{uninstallexe}') + '" "--ready=' + Ready + '" --splash=' + IntToStr(Splash.Handle),
      GetTempDir, SW_SHOWNORMAL, ewNoWait, Code);
    // Startbildschirm stehen lassen, bis das Fenster da ist (höchstens 30 s). Lässt sich die Datei vorher
    // löschen, läuft das Programm nicht mehr: Es ist abgestürzt und die Inno-Oberfläche übernimmt.
    if not Result then
      for I := 1 to 600 do
        if FileExists(Ready) then
          Break
        else if DeleteFile(Target + '\WindowsCleaner.exe') then
        begin
          Result := not FileExists(Ready);
          Break;
        end
        else
          Sleep(50);
  except
    Log('Deinstallationsfenster: ' + GetExceptionMessage);
  end;
  if Result then
  begin
    if Splash <> nil then
      Splash.Hide;
    DelTree(Target, True, True, True);
  end;
end;