# SentryBox: cómo está armado (guía para la versión de Windows)

Fecha: 2026-12-10 · Versión descrita: 1.0.0 (Mac) · Repositorio público: github.com/tonyreeldev/sentrybox

Este documento explica cómo está construida la versión de Mac y qué hay que reemplazar para hacer una
versión de Windows. La lógica (qué hace cada función, con qué valores) está fijada por las **423 pruebas**
de `Tests/`: son la mejor especificación para portar, porque dicen exactamente qué entra y qué sale.

---

## 1. Qué hace la app (resumen funcional)

| Función | Cómo lo hace en Mac |
|---|---|
| Lista de servidores con grupos, filtros (en línea / sin conexión; SSH / VNC / RDP) y búsqueda ⌘K | SwiftUI; lista guardada en JSON |
| Estado en línea (punto verde/rojo, latencia) | conexión TCP al puerto principal cada 30 s (`PortProbe`, `HealthCheck`) |
| Terminal SSH en pestañas | `ssh` del sistema dentro de un emulador de terminal (SwiftTerm) |
| Contraseñas | Llavero de macOS, **una sola entrada** con un JSON de todas; `ssh` las pide a un ayudante `SSH_ASKPASS` |
| Confirmar huellas SSH | `ssh-keyscan` + `known_hosts` (ventana propia antes de conectar) |
| Archivos (SFTP) + editor + respaldos `.bak` | `sftp -b -` en modo lote, **reutilizando la conexión maestra** de la terminal (ControlMaster) |
| VNC integrado (incl. RealVNC RA2 cifrado) | cliente RFB propio en Swift (`SentryboxVNC`) |
| RDP | genera un `.rdp` y lo abre con Windows App |
| Monitor (CPU, RAM, discos, procesos) | script de solo lectura por SSH: `sh` en Linux, PowerShell en Windows |
| «Vigilar» + alertas | lectura cada 60 s con su propia conexión maestra; motor de alertas; notificaciones + barra de menús |
| Importar | `~/.ssh/config` (con Include), Tabby `config.yaml`, claves `.ppk`/OpenSSH, notas de texto |
| Detección de sistema | saludo SSH (`OpenSSH_for_Windows` = Windows) |

---

## 2. Módulos (Swift Package, `Package.swift`)

```
Sources/
├── SentryboxCore/        lógica pura, sin interfaz (≈ lo más portable)
│   ├── Server.swift, ServerStore.swift          modelo y guardado JSON
│   ├── SecretVault.swift, Keychain.swift        contraseñas (una entrada en el Llavero)
│   ├── SSHCommand.swift                         arma los argumentos de ssh (ControlMaster, askpass, ProxyJump…)
│   ├── SSHConfigParser/Loader.swift             lee ~/.ssh/config (Include, globs, ciclos)
│   ├── SSHFileImport.swift, SSHKeyFile.swift    importar Tabby, .ppk, claves, notas
│   ├── SSHBanner.swift, HostKeys.swift          saludo SSH (sistema) y huellas (ssh-keyscan/known_hosts)
│   ├── PortProbe.swift, ConnectionTest.swift    estado en línea y «Probar conexión» con diagnóstico
│   ├── ProcessRunner.swift                      ejecutar procesos con tiempo límite
│   ├── RemoteLaunch.swift, VNCLaunch/Detect     .rdp, visores externos, instalación con Homebrew
│   ├── Files/   RemoteFiles (protocolo), SFTPCommand/Transport (sftp -b), RemoteSave (respaldos .bak),
│   │            TextDocument (codificación/finales de línea), SyntaxHighlighter, LineDiff, FileKind
│   └── Monitor/ LinuxMonitor (script sh + parser), WindowsMonitor (PowerShell + parser JSON),
│                MonitorReader, MonitorSample/History/Format, AlertEngine, AlertText, OpenSSHGuide
├── SentryboxVNC/         cliente VNC (RFB 3.8) propio
│   ├── RFBClient, RFBMessages, RFBBytes, ConnectionIO (Network.framework)
│   ├── RFBSecurity (ninguna, VNC clásica DES, Tight), RA2/ (RSA + AES-EAX de RealVNC)
│   ├── Decoders/ Raw, CopyRect, Tight (zlib + JPEG), ZRLE, pseudo-encodings
│   └── Framebuffer, KeyMapper (teclas Mac → keysyms X11), Clipboard (Latin-1 y ampliado UTF-8), Quality
├── Sentrybox/            la app (SwiftUI, solo Mac)
│   ├── AppModel.swift            estado central (@Observable): servidores, pestañas, salud, monitor, alertas
│   ├── SentryboxApp.swift        ventana, menús, barra de menús, ciclo de vida
│   ├── Views/                    barra lateral, formulario, detalle, pestañas, terminal, VNC, bienvenida, ajustes
│   ├── Files/                    explorador, editor (NSTextView), respaldos, diferencias
│   ├── Monitor/                  MonitorCenter (programa lecturas), filas, panel con gráficas
│   ├── Alerts/                   AlertCenter, Notifier (UserNotifications), MenuBarContent, LoginItem
│   └── Demo/                     modo demostración (SENTRYBOX_DEMO=1)
└── sentrybox-askpass/    ejecutable que ssh llama para pedir la contraseña (la lee del Llavero)
```

Dependencia externa única: **SwiftTerm 1.21.0** (emulador de terminal).

---

## 3. Datos y dónde viven

| Dato | Mac | Formato |
|---|---|---|
| Lista de servidores | `~/Library/Application Support/Sentrybox/servers.json` | JSON (array de `Server`, claves ordenadas) |
| Contraseñas | Llavero, servicio `dev.tonyreel.sentrybox`, cuenta `sentrybox-vault` | JSON `{ "<uuid>.ssh": "...", "<uuid>.vnc": "..." }` |
| Huellas SSH | `~/.ssh/known_hosts` (el de siempre) | OpenSSH |
| Huellas VNC (RA2) | `~/Library/Application Support/Sentrybox/vnc_known_hosts` | `host:puerto huella` |
| Sockets ControlMaster | `~/Library/Caches/Sentrybox/cm/<sha1 de usuario@host:puerto>` | sockets Unix |
| Preferencias | UserDefaults (visor VNC, bienvenida vista) | — |

Modelo `Server` (JSON):
```
id (UUID) · name · group · host · os ("linux"|"windows")
ssh?  { port, user, auth: agent | password | key(path), proxyJump? }
vnc?  { port, hasPassword, viewer?, user? }
rdp?  { port, user?, width?, height?, shareDrives }
watch (Bool, «Vigilar»)
```
**Para Windows: conviene usar el mismo JSON** (así se podría copiar la lista entre equipos).

---

## 4. Flujos clave (lo que hay que reproducir)

### 4.1 SSH y la conexión maestra
- Cada servidor tiene una conexión maestra (`ControlMaster=auto`, `ControlPersist`, `ControlPath` explícito
  con SHA-1 de `usuario@host:puerto` normalizado). Terminal, Archivos y Monitor **la comparten**: una sola
  autenticación, sin volver a pedir contraseña.
- Opciones fijas: `ServerAliveInterval=10`, `ServerAliveCountMax=3`; primera conexión con
  `StrictHostKeyChecking=ask` tras confirmar la huella en la app.
- Contraseñas: `SSH_ASKPASS` + `SSH_ASKPASS_REQUIRE=force` → `sentrybox-askpass`, que solo responde a una
  pregunta de contraseña del `usuario@host` esperado (`AskpassPolicy.shouldAnswer`). Nunca en argumentos,
  variables con el secreto, archivos ni registros.

### 4.2 Archivos
- `sftp -b -` con órdenes en lote sobre la maestra; el listado `ls -la` se interpreta (`SFTPListing`).
- Guardar (`RemoteSave.save`): se descarga el contenido actual; si **no es igual byte a byte** al que se
  abrió, no se pisa (se muestran diferencias). Si es igual: se rotan los respaldos (`.bak.4` se borra,
  `.bak.3`→`.bak.4`… `.bak`→`.bak.1`), se sube el contenido actual como `.bak` con los permisos del original
  (enlaces simbólicos: `0600`) y se sobrescribe el archivo (conserva dueño y permisos). Sin permiso para el
  respaldo: avisa y no guarda. Archivos nuevos `.env*`, `*.key`, `*.pem` se crean con `0600`.
- Codificación UTF-8 (con/sin BOM) o Latin-1; LF/CRLF se respetan. >5 MB o binarios: solo descargar.

### 4.3 Monitor
- Linux: script `sh` (`LC_ALL=C`) que imprime `clave=valor`: `/proc/stat` dos veces, `free`, `df -kP`,
  `top -b -n 2` (o `ps`), uptime, carga.
- Windows: PowerShell 4/5.1 con `-EncodedCommand`, `$ProgressPreference='SilentlyContinue'`; CPU con
  `Win32_PerfRawData_PerfOS_Processor` leído dos veces a 0,5 s; procesos con `Get-Process` (delta de
  `TotalProcessorTime` / núcleos); salida JSON. ~5 s por lectura.
- Antes de la primera lectura se detecta el sistema por el saludo SSH (un Windows con el script de `sh`
  se cuelga y agota `MaxSessions`).
- Cada 5 s con terminal/Archivos abiertos; cada 60 s los vigilados (con su propia maestra, que solo se abre
  si la huella ya está confirmada). Nunca dos lecturas a la vez por servidor. Historia: 120 muestras en memoria.

### 4.4 Alertas (solo «Vigilar»)
`AlertEngine` (lógica pura, con pruebas): disco >90 % (termina ≤85 %); CPU/RAM >90 % sostenido 5 min con
≥2 lecturas (termina ≤80 %); «no responde» 3 min seguidos; hueco >150 s entre lecturas (equipo dormido)
reinicia lo sostenido; una notificación al empezar y otra al resolver, re-aviso como mucho cada 30 min.
La app: icono en la barra de menús, al cerrar la ventana sigue viva si hay vigilados, sin App Nap.

### 4.5 VNC
Cliente RFB completo en Swift: negociación de seguridad (None, VNC Auth con DES, Tight, RA2/RA2ne de
RealVNC con RSA + AES-EAX y huella del servidor), codificaciones Raw/CopyRect/Tight/ZRLE, portapapeles en
ambos sentidos (extendido UTF-8), Ctrl+Alt+Supr, calidad automática (sin pérdida en LAN).

---

## 5. Dependencias de la plataforma y su equivalente en Windows

| Pieza en Mac | Archivo(s) | En Windows |
|---|---|---|
| SwiftUI / AppKit (interfaz) | `Sources/Sentrybox/**` | **reescribir en Avalonia UI** (ver §6) |
| SwiftTerm (terminal) | `TerminalTab.swift` | ConPTY + `ssh.exe` (o canal shell de SSH.NET) y un control de terminal para Avalonia: motor VT de **XtermSharp** (hermano en C# de SwiftTerm, del mismo autor) dibujado en un control propio, o xterm.js en un WebView (evaluar antes de elegir) |
| Llavero (`Security`) | `Keychain.swift`, `SecretVault.swift` | **Administrador de credenciales** (`CredWrite/CredRead`) o DPAPI; mantener «una sola entrada JSON» |
| `ssh`/`sftp`/`ssh-keyscan` del sistema | `SSHCommand`, `SFTPCommand`, `HostKeys` | OpenSSH de Windows (`C:\Windows\System32\OpenSSH`) existe, **pero no soporta ControlMaster** (ver §7) |
| `SSH_ASKPASS` | `sentrybox-askpass` | Win32-OpenSSH lo admite con `SSH_ASKPASS_REQUIRE=force`; con una librería SSH no hace falta |
| Network.framework (TCP) | `PortProbe`, `ConnectionIO` | `System.Net.Sockets` / `TcpClient` |
| CryptoKit / CommonCrypto (SHA-1, AES, DES) | `SSHCommand`, `RA2/*`, `RFBSecurity` | `System.Security.Cryptography` (AES, SHA, RSA); DES sigue disponible |
| zlib | `ZlibStream.swift` | `System.IO.Compression.ZLibStream` (.NET 6+) |
| ImageIO (JPEG de Tight) | `Decoders/Tight.swift` | `System.Drawing`/WIC o SkiaSharp |
| UserNotifications | `Alerts/Notifier.swift` | Avalonia no trae notificaciones del sistema: toasts de Windows con `CommunityToolkit.WinUI.Notifications` (o `Microsoft.Toolkit.Uwp.Notifications`) detrás de una interfaz `INotifier` |
| MenuBarExtra | `Alerts/MenuBarContent.swift` | **`TrayIcon` de Avalonia** (incluido, con menú nativo) |
| SMAppService (abrir al iniciar) | `Alerts/LoginItem.swift` | clave `HKCU\…\Run` o tarea programada «al iniciar sesión» |
| App Nap (`beginActivity`) | `AppModel.updateKeepAwake` | no hace falta (no hay App Nap); ojo con «Eficiencia» de Windows 11 |
| Windows App (RDP) | `RemoteLaunch.rdpFileContents` | **`mstsc.exe archivo.rdp`** (nativo; mismo formato `.rdp`) |
| Homebrew (instalar apps) | `RemoteLaunch` | `winget` |
| `~/Library/...` | `ServerStore.defaultURL` etc. | `%APPDATA%\SentryBox\` |
| Teclas Mac → keysyms | `KeyMapper.swift` | tabla nueva para teclas virtuales de Windows (VK_*) |
| Firma «Sentrybox Dev» (Llavero confía entre compilaciones) | `scripts/*` | firma de código opcional; SmartScreen avisará sin certificado |

---

## 6. Recomendación para la versión de Windows

**Decisión del usuario (2026-12-10): C# / .NET 8 con Avalonia UI** (no WinUI 3).
- Ventaja: el mismo código de interfaz corre en Windows, Linux y macOS; patrón MVVM
  (CommunityToolkit.Mvvm) para separar vistas y lógica, como `AppModel` en la versión de Mac.
- Lo propio de Windows (credenciales, toasts, `mstsc`, inicio de sesión, ConPTY) va detrás de interfaces
  (`ICredentialStore`, `INotifier`, `IRemoteDesktop`, `ILoginItem`, `ITerminalBackend`) para no atar la app a
  Windows y poder probar con implementaciones falsas, igual que en Mac (`Notifier`, `FilesConnector`).
- Proyectos sugeridos: `SentryBox.Core` (biblioteca, sin interfaz: equivale a `SentryboxCore`),
  `SentryBox.Vnc` (equivale a `SentryboxVNC`), `SentryBox.App` (Avalonia), `SentryBox.Tests` (xUnit).
- Gráficas del monitor: LiveCharts2 o ScottPlot para Avalonia (o dibujo propio, como las líneas actuales).
- Editor de código: **AvaloniaEdit** (coloreado de sintaxis, números de línea, buscar).
- Swift en Windows existe, pero no hay SwiftUI ni equivalente maduro de interfaz: solo se podría reutilizar
  `SentryboxCore`, y su parte de procesos/criptografía depende de Apple. Portar a C# es más directo.
- Portar en este orden (cada paso se prueba con los mismos casos de `Tests/`):
  1. Modelo + `servers.json` + credenciales + estado en línea + lista con filtros.
  2. SSH (terminal ConPTY) + huellas + importar `~/.ssh/config`.
  3. RDP con `mstsc` (lo más fácil y lo más usado en Windows).
  4. Monitor (los dos scripts y sus parsers son texto: se copian tal cual; los parsers se traducen).
  5. Alertas (`AlertEngine` es lógica pura: traducción directa con sus pruebas) + `TrayIcon` + toasts.
  6. Archivos SFTP + editor + respaldos.
  7. VNC (lo más grande: el cliente RFB y RA2 se traducen módulo a módulo).
- Librería SSH sugerida: **SSH.NET** (Renci.SshNet): una sesión por servidor compartida por terminal,
  SFTP y monitor, que sustituye a ControlMaster. Alternativa: seguir con `ssh.exe` para la terminal y usar
  SSH.NET solo para SFTP y monitor (pero entonces se autentica dos veces).

---

## 7. Trampas conocidas al portar

- **ControlMaster no existe en el OpenSSH de Windows.** Todo el diseño de «una sola conexión compartida»
  hay que rehacerlo con una librería SSH (sesión propia en el proceso de la app).
- `ProxyJump` en SSH.NET se hace con reenvío de puertos encadenado (no es automático).
- Huellas: guardar en el mismo formato de `known_hosts` para compatibilidad con `ssh.exe`.
- El script de Windows del monitor ya está probado con PowerShell 4 y 5.1 en Windows Server real
  (evitar `Win32_PerfFormattedData_PerfProc_Process`: tarda ~13 s).
- Rutas con espacios y `ñ`/tildes en SFTP: hay pruebas para eso en `SFTPCommandTests`/`SFTPListingTests`.
- Portapapeles VNC: Latin-1 en el modo clásico; UTF-8 solo con el portapapeles ampliado.
- Notificaciones: igual que en Mac, pedir permiso/avisar la primera vez que se marca «Vigilar».
- Publicación: mantener `scripts/check-public.sh` (patrones privados fuera del repo, en
  `~/.config/sentrybox/private-patterns`) antes de subir cualquier cosa.

---

## 8. Cómo se compila y publica hoy (Mac)

```sh
swift test                      # 423 pruebas
scripts/build-app.sh            # dist/SentryBox.app firmada con "Sentrybox Dev"
scripts/capturas.sh             # capturas del README en modo demostración
scripts/check-public.sh         # comprobación de datos privados
scripts/publish-tree.sh <clon>  # exporta el árbol limpio a un clon marcado con .sentrybox-public
```
Documentos de diseño de cada etapa (privados, no se publican): `docs/superpowers/specs/` y `docs/superpowers/plans/`.
