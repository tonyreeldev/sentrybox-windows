; Instalador de SentryBox para Windows (Inno Setup 6).
; Se compila con scripts/build-installer.ps1, que publica la app y pasa la versión.
; Instalación por usuario (sin permisos de administrador), como las apps de terminal habituales.

#ifndef AppVersion
  #define AppVersion "0.3.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish\win-x64"
#endif

#define AppName "SentryBox"
#define AppExe "SentryBox.exe"

[Setup]
AppId={{6C1F5B0E-3D7A-4B8E-9C2D-5E4F1A7B9C30}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
; El actualizador comprueba que el instalador descargado diga la versión anunciada (ProductVersion).
VersionInfoVersion={#AppVersion}
VersionInfoProductVersion={#AppVersion}
VersionInfoProductTextVersion={#AppVersion}
AppPublisher=Tony Reel
AppPublisherURL=https://github.com/tonyreeldev
AppSupportURL=https://ko-fi.com/tonyreel
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist
OutputBaseFilename=SentryBox-{#AppVersion}-setup-x64
SetupIconFile=..\src\SentryBox.App\Assets\SentryBox.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Languages]
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "Crear un acceso directo en el escritorio"; GroupDescription: "Accesos directos:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; AppUserModelID: "TonyReel.SentryBox"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Abrir SentryBox"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Cierra SentryBox si sigue en la bandeja.
Filename: "{sys}\taskkill.exe"; Parameters: "/IM {#AppExe} /F"; Flags: runhidden; RunOnceId: "CerrarSentryBox"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Registry]
; Al desinstalar: quita «Abrir al iniciar sesión» y el registro de notificaciones. Los servidores, ajustes y
; contraseñas (Administrador de credenciales) se conservan por si se vuelve a instalar.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "SentryBox"; Flags: uninsdeletevalue dontcreatekey
Root: HKCU; Subkey: "Software\Classes\AppUserModelId\TonyReel.SentryBox"; Flags: uninsdeletekey dontcreatekey

[Code]
// La terminal usa Microsoft Edge WebView2 (viene con Windows 11; en Windows 10 puede faltar).
function HasWebView2(): Boolean;
var
  Version: String;
begin
  Result :=
    RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version) or
    RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version) or
    RegQueryStringValue(HKCU, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version);
  Result := Result and (Version <> '') and (Version <> '0.0.0.0');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if (CurStep = ssPostInstall) and not HasWebView2() and not WizardSilent() then
    if MsgBox('La terminal de SentryBox necesita Microsoft Edge WebView2 Runtime, que no está en este equipo.' + #13#10#13#10 +
              '¿Abrir la página de descarga de Microsoft?', mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', 'https://developer.microsoft.com/microsoft-edge/webview2/', '', '', SW_SHOWNORMAL, ewNoWait, Code);
end;
