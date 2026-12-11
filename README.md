# SentryBox para Windows

**Tus servidores Linux y Windows, desde Windows, en una sola app.** Terminal SSH, archivos con editor,
pantalla remota VNC, escritorio remoto RDP, monitor en vivo y alertas en la bandeja.

Es la versión de Windows de [SentryBox para Mac](https://github.com/tonyreeldev/sentrybox): la misma
idea y el mismo formato de lista de servidores. Cada servidor es una tarjeta: ves si está en línea y
cómo va de CPU, RAM y disco, y con un clic abres lo que necesites. Las contraseñas se guardan solo en
el Administrador de credenciales de Windows.

App de escritorio en C# / .NET 10 (LTS) con Avalonia UI, para Windows 10 (1809) o posterior y
Windows 11, x64. Código abierto (GPL-3.0).

![Ventana principal: lista de servidores con su estado y el monitor de un servidor Linux](docs/capturas/principal.png)

| Inicio: resumen, avisos y servidores vigilados | Servidor Windows con OpenSSH |
|---|---|
| ![Pantalla de inicio](docs/capturas/inicio.png) | ![Monitor de un servidor Windows](docs/capturas/windows.png) |

| Base de datos con la RAM en ámbar (más del 75 %) |
|---|
| ![Monitor de un servidor de base de datos](docs/capturas/base-de-datos.png) |

*Capturas hechas con el modo demostración: servidores ficticios.*

## Qué hace

- **Terminal SSH** en pestañas (xterm.js, con la fuente y los colores de tu perfil de Windows Terminal):
  contraseña, clave (también `.ppk` de PuTTY), agente OpenSSH o Pageant, ProxyJump de un salto y
  confirmación de la huella de cada servidor (en el mismo `known_hosts` que `ssh.exe`). También
  **terminal local** (PowerShell 7, Windows PowerShell o cmd).
- **Archivos y editor** por SFTP: navegar, subir arrastrando, descargar, editar con coloreado de
  sintaxis y **respaldos automáticos** (`.bak` … `.bak.4`) de cada archivo que guardas. Si el archivo
  cambió en el servidor, muestra las diferencias en vez de pisarlo.
- **Pantalla remota VNC integrada**, en pestaña o en ventana propia: copiar y pegar, Ctrl+Alt+Supr,
  pantalla completa (F11) y RealVNC cifrado con RA2. TigerVNC o RealVNC Viewer como respaldo.
- **Escritorio remoto RDP** con Conexión a Escritorio remoto (`mstsc`).
- **Monitor:** CPU, RAM, discos y procesos de Linux y Windows por la misma conexión SSH, sin instalar
  nada en el servidor.
- **Alertas:** los servidores marcados con «Vigilar» avisan con notificaciones de Windows y un ícono
  en la bandeja (disco > 90 %, CPU o RAM > 90 % durante 5 minutos, 3 minutos sin responder).
- **Inicio:** resumen de servidores en línea y sin respuesta, avisos activos y vigilados en vivo.
- **Importar** desde `~/.ssh/config` (con `Include`), Tabby, claves de PuTTY o una nota de texto.
- **Probar conexión** en el formulario (dice qué falla) y búsqueda rápida con **Ctrl+K**.

## Instalar

En [Releases](../../releases) baja `SentryBox-<versión>-setup-x64.exe` y ábrelo. Se instala solo para
tu usuario (en `%LOCALAPPDATA%\Programs\SentryBox`), sin pedir permisos de administrador.

El instalador no está firmado con un certificado de código, así que Windows SmartScreen puede avisar
la primera vez: pulsa **Más información → Ejecutar de todas formas**. En Windows 10 hace falta
WebView2 (ya viene en Windows 11); el instalador avisa si falta.

Tus datos quedan en `%APPDATA%\SentryBox` (`servers.json`, mismo formato que la versión de Mac, y
`settings.json`). Desinstalar no los borra.

## Compilar

Con el SDK de .NET 10 (`winget install Microsoft.DotNet.SDK.10`):

```powershell
dotnet test                                   # pruebas
dotnet run --project src/SentryBox.App        # abrir la app
pwsh -NoProfile -File scripts\build-installer.ps1   # instalador en dist\ (necesita Inno Setup 6)
```

**Modo demostración:** con `SENTRYBOX_DEMO=1` la app abre servidores ficticios con un monitor simulado,
sin tocar tu lista, tus ajustes, el Administrador de credenciales ni la red. Las capturas de este
README se hicieron así:

```powershell
$env:SENTRYBOX_DEMO = "1"; $env:SENTRYBOX_SELECT = "web-01"
dotnet run --project src/SentryBox.App
```

## Seguridad

- Contraseñas solo en el Administrador de credenciales de Windows (una credencial por contraseña);
  nunca en archivos, argumentos ni registros.
- Huellas SSH y VNC confirmadas por ti la primera vez; si cambian, no conecta.
- El monitor solo lee (no instala nada ni ejecuta órdenes con permisos de administrador).

## Limitaciones

- Sin túneles SSH. El historial del monitor se guarda solo en memoria.
- Las alertas funcionan mientras SentryBox está abierto (en ventana o en la bandeja).
- Archivos: sin `sudo`; solo se edita lo que el usuario de SSH puede escribir.
- ProxyJump con contraseña en el salto no está soportado (el salto debe usar clave o agente).

## Apoyar el proyecto

Si te sirve, puedes invitarme un café en [Ko-fi](https://ko-fi.com/tonyreel).

## Licencia

GPL-3.0. Incluye xterm.js (MIT), fuentes Outfit, Public Sans y Fira Code (OFL) y Material Symbols
(Apache 2.0).
