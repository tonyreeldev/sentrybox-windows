# Estado del port a Windows

Guía de arquitectura: `docs/ARQUITECTURA-MAC.md` (copia de la versión de Mac; el plan de Windows está en §5–§7).

## Decisiones
- 2026-12-10: Avalonia UI (no WinUI 3).
- 2026-12-10: .NET 10 LTS en lugar de .NET 8 (.NET 8 dejó de tener soporte el 10/11/2026).
- Código en GitHub privado `tonyreeldev/sentrybox-windows`; OneDrive solo para MEMORIA.md (no el repo).
- Git personal: autor "Tony Reel" <225264666+tonyreeldev@users.noreply.github.com>, sin Co-Authored-By.
- En TRDEVHOME git guarda la cuenta Yaba09: hacer pull/push con `gh` de tonyreeldev.

## Pasos
1. Base: modelo + servers.json + credenciales + estado en línea + lista con filtros — EN CURSO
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
