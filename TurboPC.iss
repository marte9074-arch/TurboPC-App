; Instalador de TurboPC generado con Inno Setup.
; Compilar con: ISCC.exe TurboPC.iss  (o ejecutar build-installer.ps1)

#define MyAppName "TurboPC"
#define MyAppVersion "1.2.0"
#define MyAppPublisher "TurboPC"
#define MyAppExeName "TurboPC-App.exe"

[Setup]
AppId={{8F2A6C1E-3B7D-4E5A-9C21-7D4B6A9E2F10}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=installer
OutputBaseFilename=TurboPC-Setup-{#MyAppVersion}
SetupIconFile=app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "Crear un acceso directo en el Escritorio"; GroupDescription: "Accesos directos:"; Flags: checkedonce
Name: "startup"; Description: "Iniciar TurboPC automáticamente al iniciar sesión"; GroupDescription: "Inicio automático:"; Flags: checkedonce
Name: "sensor"; Description: "Instalar el driver de sensores PawnIO (temperatura real de CPU)"; GroupDescription: "Componentes opcionales:"; Flags: unchecked

[Files]
Source: "publish\TurboPC-App.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "app.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "install-pawnio.ps1"; DestDir: "{tmp}"; Flags: deleteafterinstall
Source: "install-startup.ps1"; DestDir: "{tmp}"; Flags: deleteafterinstall

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\app.ico"
Name: "{group}\Desinstalar {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\app.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Ejecutar {#MyAppName}"; Flags: nowait postinstall skipifsilent
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{tmp}\install-pawnio.ps1"""; StatusMsg: "Instalando driver de sensores (PawnIO)..."; Flags: runhidden waituntilterminated; Tasks: sensor
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{tmp}\install-startup.ps1"" -Exe ""{app}\{#MyAppExeName}"""; StatusMsg: "Configurando inicio automático con Windows..."; Flags: runhidden waituntilterminated; Tasks: startup

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""TurboPC"" /F"; Flags: runhidden waituntilterminated; RunOnceId: "DelStartupTask"
