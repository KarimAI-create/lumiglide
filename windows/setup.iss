[Setup]
AppId={{6D0E2C0B-6A2E-4C55-9C2B-7B0F1E6A9D31}
AppName=Lumiglide
AppVersion=1.1
AppPublisher=Lumiglide
DefaultDirName={localappdata}\Programs\Lumiglide
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
Compression=lzma2/fast
SolidCompression=yes
LZMANumBlockThreads=4
OutputBaseFilename=Lumiglide-Windows-Setup
SetupIconFile=app.ico
UninstallDisplayIcon={app}\Lumiglide.exe
WizardStyle=modern
CloseApplications=yes
[Tasks]
Name: desktop; Description: "Desktop shortcut"
Name: openwith; Description: "Add Lumiglide to the ""Open with"" list for videos"
[Files]
Source: "..\build\Lumiglide\*"; DestDir: "{app}"; Excludes: "\data\*,__pycache__"; Flags: recursesubdirs ignoreversion
[Icons]
Name: "{autoprograms}\Lumiglide"; Filename: "{app}\Lumiglide.exe"
Name: "{autodesktop}\Lumiglide"; Filename: "{app}\Lumiglide.exe"; Tasks: desktop
[Registry]
Root: HKCU; Subkey: "Software\Classes\Applications\Lumiglide.exe"; Flags: uninsdeletekey; Tasks: openwith
Root: HKCU; Subkey: "Software\Classes\Applications\Lumiglide.exe\shell\open\command"; ValueType: string; ValueData: """{app}\Lumiglide.exe"" ""%1"""; Tasks: openwith
#define T(str e) 'Root: HKCU; Subkey: "Software\Classes\Applications\Lumiglide.exe\SupportedTypes"; ValueType: string; ValueName: ".' + e + '"; ValueData: ""; Tasks: openwith'
#emit T("mp4")
#emit T("mkv")
#emit T("webm")
#emit T("avi")
#emit T("mov")
#emit T("m4v")
#emit T("ts")
#emit T("wmv")
#emit T("flv")
#emit T("mpg")
[Run]
Filename: "{app}\Lumiglide.exe"; Description: "Start Lumiglide"; Flags: nowait postinstall skipifsilent
[UninstallDelete]
Type: filesandordirs; Name: "{app}\data"
Type: filesandordirs; Name: "{app}\engine"
