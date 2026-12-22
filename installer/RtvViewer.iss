; Instalador de RTV Viewer (Inno Setup 6).
; Antes de compilar, publica la app en ..\publish (ver README del proyecto).
; Compilar: ISCC.exe RtvViewer.iss  ->  genera installer\output\RtvViewer-Setup-<versión>.exe

#define AppName "RTV Viewer"
#define AppVersion "1.0.0"
#define AppExe "RtvViewer.exe"
#define PublishDir "..\publish"

[Setup]
AppId={{0E326368-49E5-4EFB-A1EE-D7EB662BAE85}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisherURL=https://aps.autodesk.com/myapps
SetupIconFile=..\RtvViewer\Resources\app.ico
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
UninstallDisplayIcon={app}\{#AppExe}
OutputDir=output
OutputBaseFilename=RtvViewer-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Instalación por usuario: no pide permisos de administrador y la carpeta de la app se puede escribir.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "Crear un icono en el escritorio"; GroupDescription: "Accesos directos:"

[Files]
; La app completa (incluye .NET y WebView2 loader). Sin los .pdb.
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "aps-credentials.json,*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
; Credenciales APS del proyecto. Se sobrescriben en cada instalación para no conservar una plantilla vacía de una versión anterior.

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\Desinstalar {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Abrir {#AppName}"; Flags: nowait postinstall skipifsilent
