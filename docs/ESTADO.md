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

## Pasos
1. Base — EN CURSO
   - [x] SentryBox.Core: modelo `Server`, `ServerJson` (mismo formato que Mac; probado con el servers.json real:
         24 servidores, idéntico al reescribir), `ServerStore` (archivo dañado se aparta, guardado atómico),
         orden natural, filtros y búsqueda, `ServerStatus`/`HealthCheck`/`PortProbe`, `ISecretStore` +
         `WindowsCredentialStore` (Administrador de credenciales, una credencial «SentryBox/<UUID>-ssh» por
         contraseña). 50 pruebas xUnit.
   - [ ] Probar `WindowsCredentialStore` en Windows (`dotnet test` agrega sus casos solo en Windows).
   - [ ] SentryBox.App (Avalonia): ventana con la lista agrupada, búsqueda, fichas de filtro, estado en línea,
         formulario de servidor.
2. SSH (terminal) + huellas + importar ~/.ssh/config
3. RDP con mstsc
4. Monitor
5. Alertas + TrayIcon + toasts
6. Archivos SFTP + editor + respaldos
7. VNC

## Retomar en Windows
```powershell
gh repo clone tonyreeldev/sentrybox-windows "$env:USERPROFILE\Documents\SentryBox-Windows"
cd "$env:USERPROFILE\Documents\SentryBox-Windows"
git config user.name "Tony Reel"
git config user.email "225264666+tonyreeldev@users.noreply.github.com"
winget install Microsoft.DotNet.SDK.10
dotnet test
```
