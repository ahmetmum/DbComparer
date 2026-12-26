; Kullanım: ISCC /DAppVersion=0.1.0 installer\DbComparer.iss   (önce publish\win-x64 oluşturulmalı)
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

[Setup]
; Bu kimlik değişirse Windows yeni sürümü ayrı bir uygulama sayar.
AppId={{6B0D5C1E-3C0E-4B8E-9C55-7E1B6C2F4A10}
AppName=DbComparer
AppVersion={#AppVersion}
AppPublisherURL=https://github.com/ahmetmum/DbComparer
DefaultDirName={autopf}\DbComparer
DefaultGroupName=DbComparer
DisableProgramGroupPage=yes
; Yönetici izni istemez; kullanıcı klasörüne kurulur.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
ChangesAssociations=yes
CloseApplications=yes
SetupIconFile=..\src\DbComparer.App\app.ico
UninstallDisplayIcon={app}\DbComparer.exe
OutputDir=..\publish
OutputBaseFilename=DbComparer-{#AppVersion}-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[InstallDelete]
; Eski sürümden kalan kütüphaneler yenisiyle karışmasın.
Type: files; Name: "{app}\*.dll"

[Files]
Source: "..\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\DbComparer"; Filename: "{app}\DbComparer.exe"
Name: "{autodesktop}\DbComparer"; Filename: "{app}\DbComparer.exe"; Tasks: desktopicon

[Registry]
Root: HKA; Subkey: "Software\Classes\.dbcmp"; ValueType: string; ValueData: "DbComparer.Workspace"; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\DbComparer.Workspace"; ValueType: string; ValueData: "DbComparer workspace"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\DbComparer.Workspace\DefaultIcon"; ValueType: string; ValueData: "{app}\DbComparer.exe,0"
Root: HKA; Subkey: "Software\Classes\DbComparer.Workspace\shell\open\command"; ValueType: string; ValueData: """{app}\DbComparer.exe"" ""%1"""

[Run]
Filename: "{app}\DbComparer.exe"; Description: "{cm:LaunchProgram,DbComparer}"; Flags: nowait postinstall skipifsilent
