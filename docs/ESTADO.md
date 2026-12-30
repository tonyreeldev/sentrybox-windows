# Estado del port a Windows

Guía de arquitectura: `docs/ARQUITECTURA-MAC.md` (copia de la versión de Mac; el plan de Windows está en §5–§7).

## Decisiones
- 2026-12-10: Avalonia UI (no WinUI 3).
- 2026-12-10: .NET 10 LTS en lugar de .NET 8 (.NET 8 dejó de tener soporte el 10/11/2026).
- Código en GitHub privado `tonyreeldev/sentrybox-windows`; OneDrive solo para MEMORIA.md (no el repo).
- Git personal: autor "Tony Reel" <225264666+tonyreeldev@users.noreply.github.com>, sin Co-Authored-By.
- En TRDEVHOME git guarda la cuenta Yaba09: hacer pull/push con `gh` de tonyreeldev.

## Decisión: contraseñas
Windows no pide permiso por entrada (macOS sí), así que no hace falta la «entrada única» de Mac: una
credencial por contraseña en el Administrador de credenciales (además evita su límite de 2,5 KB por
credencial). Nombre de cuenta igual que en Mac.

## Ícono
`src/SentryBox.App/Assets/SentryBox.ico` (16–256 px) sacado de `Resources/AppIcon-1024.png` de la Mac, recortado al
cuadrado redondeado; es el ícono del .exe (ApplicationIcon) y de todas las ventanas.

## Diseño (10/12/2026)
Referencia: `docs/diseno/terminal-servidores-sftp.html` (Stitch). Aplicado con SentryBox como nombre (el diseño decía
«Términa»), SSH en naranja (en el diseño, azul) y textos de Windows (Administrador de credenciales, PowerShell).
Barra superior a todo el ancho (marca, pestañas con ícono, «Nueva terminal», «SFTP» (activo desde el paso 6)),
tarjetas de servidor (punto, nombre, sistema, usuario@host:puerto, ícono de llave o candado; menú con clic derecho:
terminal, detalles, editar, comprobar, eliminar), filtros en un botón junto al buscador, importar al pie; terminal
enmarcada con franja superior (destino, tipo de clave, «Conectado · ms», columnas×filas) e inferior (huella verificada).
Fuentes Outfit / Public Sans / Fira Code (OFL) en pesos estáticos y subconjunto de Material Symbols (Apache 2.0) en
`src/SentryBox.App/Assets/Fonts` (scripts/static-fonts.py y scripts/subset-icons.py, con fonttools).

## Terminal: xterm.js (10/12/2026)
- La terminal integrada ahora es **xterm.js 6.0** (el motor de VS Code y Tabby) dentro de WebView2 (`Avalonia.Controls.WebView` 12.1.2). Reemplaza a Iciclecreek.Avalonia.Terminal, que dibujaba mal los íconos de Nerd Font y los segmentos de oh-my-posh.
- Archivos en `src/SentryBox.App/Assets/xterm/` (xterm.js, fit, unicode11, web-links, webgl; licencia MIT). Al abrir una pestaña se copian a `%LOCALAPPDATA%\SentryBox\xterm` y se navega a `terminal-<hash>.html` (NavigateToString de WebView2 corta a 2 MB).
- `Terminal/XtermView.cs`: puente con `invokeCSharpAction` (salida en lotes base64 con `sb.write`); copiar/pegar como Windows Terminal (Ctrl+C con selección, Ctrl+V, clic derecho); enlaces http(s) en el navegador; Ctrl+Mayús+T/W y Ctrl+K pasan a la app. `LocalShell` abre pwsh con ConPTY (Porta.Pty).
- La apariencia sale del perfil predeterminado de Windows Terminal (`WindowsTerminalSettings`): fuente, tamaño y esquema de colores.
- `app.manifest` (Windows 10/11, PerMonitorV2): sin él Avalonia no puede crear la ventana nativa de WebView2.
- Probado: terminal local con oh-my-posh (blue-owl) en colores y con íconos; SSH a server26.
- Ojo al probar desde Claude Code: su consola trae `NO_COLOR=1` y oh-my-posh sale sin colores; abrir la app sin esa variable.

## Pasos
1. Base — HECHA (10/12/2026, probada en TR-DEV-WK)
   - [x] SentryBox.Core: modelo `Server`, `ServerJson` (mismo formato que Mac; probado con el servers.json real:
         24 servidores, idéntico al reescribir), `ServerStore` (archivo dañado se aparta, guardado atómico),
         orden natural, filtros y búsqueda, `ServerStatus`/`HealthCheck`/`PortProbe`, `ISecretStore` +
         `WindowsCredentialStore` (Administrador de credenciales, una credencial «SentryBox/<UUID>-ssh» por
         contraseña). 50 pruebas xUnit.
   - [x] Probar `WindowsCredentialStore` en Windows (`dotnet test` agrega sus casos solo en Windows): pasa.
   - [x] `ServerDraft` (formulario, mismos mensajes que Mac) y `ServerCatalog` (guardar/borrar con contraseñas).
   - [x] SentryBox.App (Avalonia 12.2.1 + CommunityToolkit.Mvvm): lista agrupada, búsqueda (Ctrl+K), fichas
         SSH/VNC/RDP con cantidad, filtro de estado, punto en línea (cada 30 s), detalle con accesos,
         formulario nuevo/editar, eliminar con confirmación. Colores de la versión de Mac. 11 pruebas de ViewModels.
   - [x] Probar la app en Windows: `dotnet run --project src/SentryBox.App` (lee %APPDATA%\SentryBox\servers.json;
         se puede copiar el servers.json de la Mac). Revisar aspecto, contraseñas en el Administrador de credenciales.

Variables para desarrollo: `SENTRYBOX_SERVERS=<ruta>` (otra lista), `SENTRYBOX_SELECT=<nombre>` (abrir con ese
servidor elegido). En Mac la app corre con contraseñas solo en memoria.
2. SSH (terminal) + huellas + importar ~/.ssh/config — EN CURSO (10/12/2026, TR-DEV-WK)
   - [x] Core (`src/SentryBox.Core/Ssh/`): `SshConfigParser`/`SshConfigLoader` (Include relativo, `~`, comodines,
         rutas con espacios entre comillas, ciclos), `ImportPlan` (+ `Apply`, `ServerCatalog.Import`), `KnownHosts`
         (mismo archivo que ssh.exe: listas, `[host]:puerto`, comodines, negación, nombres cifrados `|1|`, añadir sin
         reescribir, reemplazar solo las líneas del host), `SshBanner` (saludo por TCP), `SshConnector` (SSH.NET 2026.0.1:
         contraseña + keyboard-interactive, clave con frase, agente OpenSSH/Pageant + IdentityFile de ~/.ssh/config +
         claves por defecto; pide primero los tipos de clave ya conocidos; ProxyJump de un salto con reenvío local),
         `SshSessionPool` (una conexión por servidor compartida = sustituto de ControlMaster).
   - [x] App: pestañas (Servidor + terminales), `TerminalTabView` (hoy con xterm.js, ver arriba; antes Iciclecreek.Avalonia.Terminal 4.2.1)
         (`AttachConnection` + `SshPtyConnection` sobre `ShellStream`), terminal local (pwsh, Ctrl+Mayús+T),
         ventanas de huella (nueva/cambiada, textos de Mac) y de contraseña/frase (guardar en el Administrador de
         credenciales), importar de ~/.ssh/config con sistema detectado por el saludo, doble clic = terminal.
   - [x] Probado en vivo: server26 (clave work_ed25519 vía Include work_config) → terminal PowerShell, teclado OK.
   - [ ] Probar a mano: terminal local, importar, huella nueva, contraseña, ProxyJump, reconectar tras cortar.
   - Atajos del control: copiar Ctrl+Mayús+C (o Ctrl+C con selección), pegar Ctrl+Mayús+V / Mayús+Insert.
3. RDP con mstsc — HECHA (10/12/2026, TR-DEV-WK): el mismo .rdp que la Mac (RemoteDesktop.FileContents, UTF-16) en
   %LOCALAPPDATA%\SentryBox\rdp, abierto con mstsc.exe. Botón «Escritorio remoto» en el detalle y en el menú de la tarjeta.
4. Monitor — HECHA (10/12/2026, TR-DEV-WK, probada con server26)
   - Core `src/SentryBox.Core/Monitor/`: `MonitorScripts` (los scripts sh y PowerShell de la Mac copiados tal cual;
     saltos de línea \n), `LinuxMonitor`/`WindowsMonitor` (parsers), `MonitorHistory` (120 muestras), `MonitorFormat`,
     `MetricLevels`, `SshMonitorReader` (ejecuta el script por la conexión SSH.NET que ya abrió la terminal:
     `SshSessionPool.TryAcquireOpen`; el sistema sale del saludo SSH de esa conexión; «Vigilar» abre su propia
     conexión sin preguntar nada: sin huella confirmada da «Confirma la huella abriendo una terminal»), `MonitorCenter`
     (cada 5 s con terminal, cada 60 s vigilados, nunca dos lecturas a la vez por servidor; avisa el sistema mal guardado
     y lo corrige; evento `Observed` para las alertas del paso 5). 15 pruebas con los casos de la Mac.
   - App: `ServerMonitorViewModel` por servidor (se actualiza en su lugar), franja en la tarjeta (mini gráfico de CPU,
     CPU/RAM/DISCO, encendido; colores de la Mac, ámbar > 75 %, rojo > 90 %, gris si el dato es viejo), panel en el
     detalle (gráficas de 10 min de CPU y RAM con `MonitorChart`, discos, procesos ordenables por CPU/RAM, sistema,
     «Conectar para ver el monitor»). El detalle ahora tiene barra de desplazamiento.
   - Probado: server26 (Windows Server 2019) → CPU, RAM, C: 93 % en rojo, E:, 10 procesos; una lectura cada ~7 s.
   - Falta probar: un Linux (n8n-prod). «Vigilar» probado con las alertas.
   - Desarrollo: `SENTRYBOX_OPEN=ssh-detail` abre la terminal del servidor elegido y a los 6 s muestra su detalle.
5. Alertas + bandeja + notificaciones — HECHA (11/12/2026, TR-DEV-WK, probada con server26)
   - Core `Monitor/Alerts.cs`: `AlertEngine` (port exacto: disco > 90 % hasta ≤ 85 %; CPU/RAM > 90 % 5 min hasta ≤ 80 %;
     «no responde» 3 min; hueco > 150 s reinicia; re-aviso cada 30 min), `AlertText` (textos de la Mac), `INotifier`,
     `AlertCenter` (solo «Vigilar»; silenciar; avisos activos; `Prune`). 13 pruebas con los casos de la Mac.
   - App: `Alerts/WindowsNotifier` (toasts de Windows sin paquete: AppUserModelID «TonyReel.SentryBox» registrado en
     HKCU\Software\Classes\AppUserModelId con nombre e ícono; clic = abre el servidor), `Alerts/AppTray` (ícono en la
     bandeja solo si hay vigilados; punto rojo con avisos; menú: estado de cada vigilado, avisos activos, Abrir SentryBox,
     Silenciar avisos, Abrir al iniciar sesión, Salir), `LoginItem` (HKCU\…\Run con `--background`: arranca solo en la
     bandeja). Con vigilados, cerrar la ventana la oculta; «Salir de SentryBox» cierra de verdad. Avisos en rojo en el
     panel del monitor.
   - La app (y sus pruebas) compila para `net10.0-windows10.0.19041.0` en Windows (API de toasts); en la Mac, `net10.0`.
   - Probado: server26 vigilado sin terminal → conexión propia, aviso «Disco C: al 93 % (57 GB libres)» en el panel y
     notificación en el historial de Windows; cerrar la ventana la deja en la bandeja.
6. Archivos SFTP + editor + respaldos — HECHA en código (11/12/2026, TR-DEV-WK).
   - Core `src/SentryBox.Core/Files/`: `IRemoteFiles` (+ `RemoteFilesException` con los textos de la Mac), `RemotePath`,
     `Permissions`, `EntrySort` (carpetas primero, orden natural), `FileKinds`, `RemoteSave` (5 respaldos rotativos
     `.bak`…`.bak.4` con los permisos del original, conflicto, borrado en el servidor, sin permiso para respaldar),
     `TextDocument` (UTF-8/BOM/Latin-1, LF/CRLF/mixto, binario, 5 MB, sangría), `LineDiff` (LCS).
   - `SftpRemoteFiles` (SSH.NET `SftpClient`): reutiliza los datos de la conexión compartida del pool (sin pedir otra
     vez la contraseña) y solo acepta la misma clave de servidor que ya verificó esa conexión. `ReconnectingRemoteFiles`
     reabre una vez si se pierde la conexión.
   - App: pestaña «SFTP» (`FilesTabViewModel`/`FilesTabView`) desde el botón SFTP de la barra (servidor de la terminal a
     la vista o el elegido) o «Archivos» en el detalle. Lista con Nombre/Tamaño/Permisos/Modificado/Acción como el
     diseño; atrás/adelante/arriba/inicio, ruta editable, subir (selector o arrastrar), nueva carpeta/archivo,
     renombrar, borrar (pregunta), copiar ruta, descargar a Descargas («nombre (2)»). Editor AvaloniaEdit 12 +
     TextMate (Dark+) con Ctrl+S, preguntas en línea (conflicto con «Ver diferencias», recrear, guardar sin respaldo,
     guardar al salir), panel de respaldos (restaurar/comparar) y vista de diferencias.
   - Pruebas: 16 de Core (casos de la Mac) + 6 de la pestaña con archivos en memoria. Total 308 OK.
   - Probado en vivo por el usuario (11/12/2026): todo correcto.
7. VNC integrado — HECHA en código (10/12/2026, TR-DEV-WK), adelantada a pedido: port de SentryboxVNC a
   src/SentryBox.Core/Vnc (RFB 3.3/3.7/3.8, Raw/CopyRect/ZRLE/Tight con JPEG vía Skia, cursor, tamaño dinámico,
   portapapeles clásico y ampliado, VNC Auth DES, Tight, RealVNC RA2 128/256 con RSA + AES-EAX, vnc_known_hosts en
   %APPDATA%\SentryBox con el mismo formato que la Mac, rechazo de downgrade). Pestaña VNC enmarcada con Ajustar
   (ventana/1:1, calidad), Ctrl+Alt+Supr, escribir el portapapeles, pantalla completa (F11). AltGr llega como el carácter
   ya hecho. Probado en vivo con server26 y produccion (RealVNC 5, tipos 13/133/5/129/192 → elige 129): la huella
   y el intercambio RSA/EAX completo funcionan; falta ver la pantalla con la contraseña VNC (la pone el usuario).
   Ventana propia y visor externo: ver la sección «VNC en ventana propia» más abajo.

## Probar conexión (11/12/2026, TR-DEV-WK)
- `Core/Health/ConnectionTest.cs` (port de ConnectionTest.swift, mismos textos): DNS, puerto, saludo SSH/VNC, RDP, clave
  (falta, .pub, no es clave, con frase) e inicio de sesión real con clave o agente. Nunca envía contraseñas (con
  contraseña se detiene tras el saludo). La clave del servidor se verifica contra una copia temporal de known_hosts
  (`SshConnector.ForTest`): una clave nueva solo se acepta durante la prueba; una cambiada detiene la prueba.
- Formulario: botón «Probar conexión» con la lista de resultados (✓/⚠/✗); detecta Windows/Linux por el saludo SSH.
- Pruebas: 8 de Core + 1 del formulario. Total 317 OK. Probado en vivo por el usuario: todo bien.

## Ctrl+K: selector rápido (11/12/2026, TR-DEV-WK)
- `Core/Servers/QuickSwitcher.cs` (port de la Mac): empieza por > contiene (nombre, host, grupo) > subsecuencia.
- `QuickSwitcherWindow`: ventana propia (la terminal WebView2 taparía un panel dentro de la ventana). ↑↓ elegir,
  Intro ir (a su última pestaña o a su ficha), Ctrl+Intro conectar (SSH, VNC o RDP), Esc cerrar, doble clic.
  Busca en todos los servidores; si la búsqueda o los filtros de la lista lo ocultan, se quitan al saltar.
  Funciona también con el foco dentro de la terminal (xterm.js reenvía Ctrl+K).
- Pruebas: 2 de Core + 1 de la App. Total 320 OK. Probado en vivo por el usuario: todo bien.

## Importar desde archivo (11/12/2026, TR-DEV-WK)
- `Core/Ssh/SshFileImport.cs` (port de SSHFileImport.swift): config de OpenSSH (con Include), config.yaml de Tabby
  (perfiles ssh; `file:///C:/…` incluido), clave privada (comentario desde la .pub o con el ssh-keygen de Windows),
  clave pública, .ppk de PuTTY y notas de texto (etiquetas en español/inglés o la primera IP con `usuario@` y `-p`).
  Una clave se cruza con los perfiles de ~/.ssh/config y de Tabby (%APPDATA%\tabby\config.yaml) que la usan, o con
  su comentario usuario@host, para sacar la IP real. Diferencia con la Mac: la .ppk queda como clave (SSH.NET la lee).
- Ventana «Importar servidores SSH»: «Elegir archivo…» acepta todos esos formatos; botón «Desde Tabby» si está instalado.
- Formulario: «Cargar desde archivo…» (si hay varios hosts, se elige; si el nombre o host escrito coincide, se carga
  ese) y «Elegir…» clave completa solo los campos vacíos.
- Pruebas: 9 de Core + 3 del formulario. Total 332 OK. Probado en vivo por el usuario: todo bien.

## Retomar en Windows
```powershell
gh repo clone tonyreeldev/sentrybox-windows "$env:USERPROFILE\Documents\SentryBox-Windows"
cd "$env:USERPROFILE\Documents\SentryBox-Windows"
git config user.name "Tony Reel"
git config user.email "225264666+tonyreeldev@users.noreply.github.com"
winget install Microsoft.DotNet.SDK.10
dotnet test
```

## Ajustes, Bienvenida e Inicio (11/12/2026)
- **Inicio** (sin servidor elegido, reemplaza «Elige un servidor»): saludo y fecha, cifras (servidores, en línea, sin respuesta, vigilados), «Todo en orden», avisos activos, servidores que no responden, tarjetas de vigilados con CPU/RAM/disco en vivo y sesiones abiertas; atajos «Ir a servidor» (Ctrl+K) y «Terminal local». Sin servidores: tarjeta de primer uso (importar o crear Linux/VNC/RDP). Botón «Inicio» en la barra (forma de pestaña, resaltado en Inicio) y clic en «SentryBox» vuelven a Inicio.
- **Ajustes** (engranaje o Ctrl+,): abrir al iniciar sesión, ver la bienvenida otra vez, silenciar avisos (+ enlace a notificaciones de Windows si están apagadas), shell de la terminal local (automática / PowerShell 7 / Windows PowerShell / cmd), apariencia tomada de Windows Terminal, apps y componentes detectados, archivos de datos con «mostrar en carpeta», versión y Ko-fi.
- **Bienvenida** la primera vez (y desde Ajustes): credenciales de Windows, huella de cada servidor, claves SSH, avisos y bandeja, componentes; Ko-fi y «Empezar».
- Preferencias en `%APPDATA%\SentryBox\settings.json` (`welcomeShown`, `localShell`; sin secretos). `SENTRYBOX_SETTINGS` para pruebas.
- Pruebas: 278 Core + 59 App, todas verdes. Probado en vivo por el usuario: todo bien.

## VNC en ventana propia y visor externo (11/12/2026)
- Botón «Abrir en ventana propia» (ícono ↗) en la barra de la pantalla remota: la misma sesión pasa a una ventana aparte, sin reconectar
  (título «<servidor> — Pantalla remota»). La pestaña queda como marcador: «Mostrar la ventana» / «Traer aquí».
- En la ventana propia: botón para volver a la pestaña; cerrar la ventana también la devuelve; cerrar la pestaña cierra la ventana.
  F11 / pantalla completa funciona en las dos (interfaz `IImmersiveHost`). El cursor remoto se conserva al mover la pantalla.
- Solo una vista tiene la pantalla a la vez (la otra suelta eventos y teclado), como `holdsView` de la Mac.
- Visor externo de respaldo: si el servidor solo ofrece un cifrado que el visor integrado no soporta, la tarjeta de «Sesión terminada»
  ofrece «Abrir con TigerVNC» o «Abrir con RealVNC Viewer» (el primero instalado, `host::puerto`), o «Descargar TigerVNC».
  Ajustes › Apps y componentes muestra si hay un visor externo instalado.
- Corregido (11/12): la imagen no se veía en la pestaña porque se reasignaba el DataContext de `VncScreen`; ahora
  `VncScreen.Holds` decide qué vista tiene la pantalla. Verificado con un servidor VNC de juguete local (127.0.0.1:5999,
  RFB 3.8 sin seguridad, Raw): imagen en la pestaña, en la ventana propia y al volver. `SENTRYBOX_OPEN=vnc` abre el
  VNC del servidor elegido al iniciar (desarrollo).
- Pruebas: 280 Core + 61 App, todas verdes. Probado en vivo por el usuario: todo bien.

## Instalador (11/12/2026, en curso)
- Commit `b9a3f0a` subido a `main` con todo lo anterior (IPs y nombres internos de las pruebas cambiados por 192.0.2.x
  y nombres genéricos).
- `installer/SentryBox.iss` (Inno Setup 6): instalación por usuario en `%LOCALAPPDATA%\Programs\SentryBox` sin
  administrador, acceso en el menú Inicio (con el AppUserModelID de las notificaciones), escritorio opcional, abrir al
  terminar, cierra la app si está en la bandeja. Al desinstalar quita «Abrir al iniciar sesión» y el registro de
  notificaciones; conserva servidores, ajustes y contraseñas. Avisa si falta WebView2 (Windows 10).
- `scripts/build-installer.ps1`: publica autocontenido win-x64 (ReadyToRun, sin .pdb, solo es/en) y compila
  `dist/SentryBox-<versión>-setup-x64.exe`.
- Compilado por el usuario (Inno Setup 6.7.3 con winget): `dist\SentryBox-0.1.0-setup-x64.exe` (56 MB). Correr el script con
  `pwsh -NoProfile` (el $PROFILE falla sin consola real y deja código 1). Probado por el usuario: todo bien.

## Perfil de Windows Terminal en Ajustes (11/12/2026)
- Ajustes › Terminal: «Perfil de Windows Terminal» (predeterminado o cualquiera visible). Su apariencia (fuente, tamaño,
  esquema y colores propios) vale para todas las terminales nuevas; se lee al abrir cada pestaña, sin reiniciar.
- «Shell de la terminal local» › «Automática»: la del perfil (commandline con variables y argumentos, PowerShell 7
  generado, WSL `wsl -d <nombre>`, carpeta inicial). Si el perfil no se puede abrir como terminal local (Azure Cloud
  Shell) o el programa no está, PowerShell 7 / Windows PowerShell. Elegir PowerShell/cmd a mano gana al perfil.
- El $PROFILE de PowerShell se carga siempre (la shell se abre normal).
- Core: `WtProfile`, `WtProfiles`, `LocalCommand`, `CommandLineParts`; `WindowsTerminalSettings.LoadProfiles`/`Parse(json, perfil)`.
- Pruebas: 283 Core + 61 App, todas verdes. Probado en vivo por el usuario: todo bien.

## Publicación (11/12/2026, TR-DEV-WK)
- Modo demostración `SENTRYBOX_DEMO=1` (`src/SentryBox.App/Demo.cs`, port de DemoData.swift): servidores ficticios en una
  carpeta temporal, estado y monitor simulados, sin credenciales reales ni red. `MonitorCenter.Seed` carga 10 min de historia.
- Capturas del README en `docs/capturas` (ventana maximizada, 1920×1020).
- Repo hecho público + release v0.2.0 con `SentryBox-0.2.0-setup-x64.exe`.

## Grupos y contraseñas visibles (11/12/2026, TR-DEV-WK) — v0.2.1
- Formulario: «Grupo» es un ComboBox editable con los grupos que ya existen (sin repetir, orden alfabético;
  `MainViewModel.GroupNames`), o se escribe uno nuevo.
- Contraseñas con `*` y botón de ojo (ToggleButton → `RevealPassword`): SSH y VNC del formulario, `SecretWindow`
  (contraseña SSH / frase de la clave) y `VncCredentialsWindow`.
- Detalle › Accesos: `AccessLineViewModel` por línea; las de SSH con contraseña y VNC con contraseña llevan ojo y
  muestran la contraseña guardada (seleccionable). `SecretReveal` la mantiene visible en los refrescos de la lista y la
  oculta al cambiar de servidor. Las claves SSH no llevan ojo (son archivos; la frase no se guarda).
- Pruebas: 283 Core + 63 App, todas verdes. Probado en vivo por el usuario: todo bien.
- Release v0.2.1 con `SentryBox-0.2.1-setup-x64.exe` (commit de versión `ae76a87`).

## v0.3.0: mejoras de la Mac 1.0.3 y 1.0.4 (15/12/2026, TR-DEV-WK) — rama `v0.3.0`

Lo de `docs/PARA-WINDOWS.md`, los cuatro puntos:

1. **Monitor sin terminal** (〰): `MonitorCenter.SetPeek` lee CPU/RAM/disco por una conexión propia cada 5 s sin abrir
   terminal; se apaga solo si el servidor no responde o la huella no está confirmada. Botones en la fila, la tarjeta de
   Inicio y el detalle del servidor. (`967ce11`)
2. **Inicio = panel de la flota**: KPIs, avisos activos, «Necesitan atención», tarjetas «En línea» con filtros y
   barras/anillo de uso, sesiones. Mientras Inicio está a la vista vigila él mismo los servidores SSH con huella conocida
   (pausable); no confirma huellas nuevas por su cuenta. Reglas en `Core/Monitor/Fleet.cs`. (`7c44f5c`)
3. **Lista lateral compacta**: filas de una línea con latencia o la alerta más grave, «SIN CONEXIÓN» primero, grupos
   plegables con «en línea/total», menú de protocolo y filtro segmentado. (`5a39984`)
4. **Actualizaciones automáticas** (`Core/Update`, `App/Update`):
   - Busca 8 s después de abrir y cada 24 h en releases/latest de `tonyreeldev/sentrybox-windows` (o en
     `SENTRYBOX_UPDATE_FEED`, admite `file:///…` para probar). Descarga `SentryBox-<ver>-setup-x64.exe` a
     `%LOCALAPPDATA%\SentryBox\Actualizaciones\<ver>\`.
   - Solo acepta un instalador con firma Authenticode íntegra (WinVerifyTrust) **del mismo certificado** que firmó el
     `SentryBox.exe` que corre, y cuya ProductVersion sea la anunciada. Si no, lo borra y lo dice.
   - Se instala al salir (proceso aparte de PowerShell: espera a que SentryBox termine, `/VERYSILENT`) o con «Reiniciar
     y actualizar» (píldora en Inicio, Ajustes). Bandeja: «Buscar actualizaciones…». Ajustes → ACTUALIZACIONES.
   - Una copia sin firmar (compilación de desarrollo) no se actualiza.
   - **Firma**: certificado propio `CN=SentryBox Dev (Tony Reel)` (RSA 3072, 10 años, clave NO exportable) solo en
     `Cert:\CurrentUser\My` de **TR-DEV-WK**; huella `D2CBC09A43A3B781F3EFA77A2EF9FB0D5C0E05DA`. `scripts/build-installer.ps1`
     firma el exe y el instalador (`-CreateCert` la primera vez, `-NoSign` para compilar sin firma). **Publicar siempre
     desde TR-DEV-WK**: si el certificado se pierde, las copias instaladas dejan de actualizarse solas (habría que
     instalar a mano una versión firmada con el nuevo).
   - La 0.2.1 instalada no tiene actualizador: a la 0.3.0 se llega instalándola a mano; desde ahí, automático.
   - Probado 15/12 con canal local: 0.3.0 firmada detecta 0.3.1 firmada (píldora «SentryBox 0.3.1 lista»); 0.3.1 sin
     firma se rechaza y se borra; el proceso de cierre espera, instala en silencio y vuelve a abrir la app.

Pruebas: Core 305, App 77. **Publicada como v0.3.0 el 15/12/2026.**

## v0.3.1: disco más lleno bien leído en NAS (15/12/2026, TR-DEV-WK)

En un QNAP (BusyBox, `df` sin `-x`) el «disco más lleno» era `/mnt/ext`, partición de sistema de 426 MB al 93 % que
no cambia: al liberar espacio en el volumen de datos no se veía. Ahora:
- El disco más lleno (Inicio, lista, avisos) no cuenta particiones de menos de 1 GiB si hay volúmenes más grandes.
- Un montaje dentro de otro con el mismo tamaño y uso (en el QNAP `HD_Station/usr`) es el mismo volumen: se cuenta una vez.
- `/sys/…` y `/proc/…` no son discos (en el QNAP `cgroup_root`).
- El detalle sigue mostrando todo, con los volúmenes primero y las particiones de sistema al final.

Pruebas: Core 306, App 77. Pendiente llevarlo a la Mac (mismo script y misma lógica).

## v0.3.2: atajos de Windows solo en el servidor (30/12/2026, TR-DEV-WK) — rama `v0.3.2`

Con la pantalla VNC a pantalla completa, Windows+R se abría en el servidor y también en el equipo local. Ahora
`Views/KeyboardCapture.cs` (gancho WH_KEYBOARD_LL en su propio hilo) le quita a Windows la tecla Windows y todo lo que se
pulse con ella, Alt+Tab, Alt+Esc, Alt+F4, Alt+Espacio y Ctrl+Esc, y `VncScreen` las envía al servidor.
- Solo a pantalla completa (F11) o con la ventana propia de VNC maximizada, conectada, con el foco y delante. En la
  ventana principal maximizada los atajos siguen siendo locales. F11 sale siempre.
- Ctrl+Alt+Supr no se puede capturar (botón de la barra). Windows+L: por confirmar.
- Al bloquear el equipo, UAC o perder el foco se sueltan todas las teclas.

Pruebas: Core 306, App 88. Probado en vivo por el usuario. **Publicada como v0.3.2 el 30/12/2026.**
