; Omer PDF installer (Inno Setup 6)
; Build: run _build\publish.bat first (creates dist\app), then compile this script with ISCC.exe.
#define AppName "Omer PDF"
#define AppVersion "1.0.0"
#define AppExe "OmerPDF.exe"
#define ProgId "OmerPDF.Document"

[Setup]
AppId={{6C1E4B6A-7F1C-4C8E-9B4E-0D3A2F5E9A11}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Omer Osman
DefaultDirName={autopf}\Omer PDF
DefaultGroupName=Omer PDF
UninstallDisplayIcon={app}\{#AppExe}
OutputDir=..\dist
OutputBaseFilename=OmerPDF-Setup-{#AppVersion}
SetupIconFile=..\src\OmerPDF.App\Assets\omerpdf.ico
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
WizardStyle=modern
ChangesAssociations=yes
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "pdfassoc"; Description: "Open .pdf files with Omer PDF"; GroupDescription: "File association:"

[Files]
Source: "..\dist\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Omer PDF"; Filename: "{app}\{#AppExe}"
Name: "{group}\Uninstall Omer PDF"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Omer PDF"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; ProgID + "Open with" entry for .pdf (current user or all users, depending on install mode)
Root: HKA; Subkey: "Software\Classes\{#ProgId}"; ValueType: string; ValueName: ""; ValueData: "PDF Document (Omer PDF)"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\{#ProgId}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"",0"
Root: HKA; Subkey: "Software\Classes\{#ProgId}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""
Root: HKA; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: none; ValueName: "{#ProgId}"; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\.pdf"; ValueType: string; ValueName: ""; ValueData: "{#ProgId}"; Tasks: pdfassoc; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".pdf"; ValueData: ""
Root: HKA; Subkey: "Software\OmerPDF\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#AppName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\OmerPDF\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pdf"; ValueData: "{#ProgId}"
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "{#AppName}"; ValueData: "Software\OmerPDF\Capabilities"; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,Omer PDF}"; Flags: nowait postinstall skipifsilent
