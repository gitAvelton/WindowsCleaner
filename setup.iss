[Setup]
AppName=Windows Cleaner
AppVersion=1.1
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
Source: "bin\win-x64\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Windows Cleaner"; Filename: "{app}\WindowsCleaner.exe"; Tasks: startmenuicon
Name: "{autodesktop}\Windows Cleaner"; Filename: "{app}\WindowsCleaner.exe"; Tasks: desktopicon

[Run]
; Startet die App nach der Installation bzw. nach einem stillen Update neu.
Filename: "{app}\WindowsCleaner.exe"; Description: "{cm:LaunchProgram,Windows Cleaner}"; Flags: nowait postinstall

[UninstallRun]
; Geplante Bereinigung beim Deinstallieren mit entfernen.
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""WindowsCleaner_AutoClean"" /F"; Flags: runhidden; RunOnceId: "DeleteAutoCleanTask"
