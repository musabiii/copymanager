#ifndef AppVersion
  #error AppVersion must be supplied by Build-Release.ps1
#endif
#ifndef PublishDir
  #error PublishDir must be supplied by Build-Release.ps1
#endif

[Setup]
AppId={{E0064300-8D3A-4698-A049-231AD702B563}
AppName=CopyManager
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
DefaultDirName={localappdata}\Programs\CopyManager
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
UninstallDisplayIcon={app}\CopyManager.exe
SetupIconFile=..\Assets\CopyManager.ico
OutputBaseFilename=CopyManager-{#AppVersion}-win-x64-Setup
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "autostart"; Description: "{cm:AutoStartOption}"
Name: "desktopicon"; Description: "{cm:DesktopIconOption}"

[CustomMessages]
russian.AutoStartOption=Запускать CopyManager при входе в Windows
russian.DesktopIconOption=Создать ярлык на рабочем столе
english.AutoStartOption=Start CopyManager when I sign in to Windows
english.DesktopIconOption=Create a desktop shortcut

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
Type: files; Name: "{userstartup}\CopyManager.lnk"; Check: not WizardIsTaskSelected('autostart')
Type: files; Name: "{userdesktop}\CopyManager.lnk"; Check: not WizardIsTaskSelected('desktopicon')

[Icons]
Name: "{userprograms}\CopyManager"; Filename: "{app}\CopyManager.exe"; WorkingDir: "{app}"
Name: "{userstartup}\CopyManager"; Filename: "{app}\CopyManager.exe"; WorkingDir: "{app}"; Tasks: autostart
Name: "{userdesktop}\CopyManager"; Filename: "{app}\CopyManager.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\CopyManager.exe"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,CopyManager}"; Flags: nowait postinstall skipifsilent
