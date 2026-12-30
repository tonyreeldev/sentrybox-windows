# Mejoras hechas en Windows para llevar a la Mac

Cosas que nacieron en la versión Windows y que conviene aplicar después en la app de la Mac.

## Inicio (11/12/2026)
Pantalla que se ve cuando no hay servidor ni pestaña elegidos (en la Mac hoy es el vacío «Elige un servidor»):
- Saludo según la hora («Buenos días / Buenas tardes / Buenas noches») y la fecha.
- Cuatro cifras: servidores, en línea, sin respuesta (rojo solo si > 0), vigilados.
- «Todo en orden» cuando no hay avisos ni servidores caídos.
- Avisos activos y servidores que no responden; cada fila lleva al servidor.
- Tarjetas de los vigilados con CPU / RAM / disco en vivo (clic → detalle).
- Sesiones abiertas (terminales, SFTP, VNC), clic → la pestaña.
- Atajos «Ir a servidor (⌘K)» y «Terminal local».
- Sin servidores: tarjeta de primer uso (importar, o crear Linux / VNC / RDP).
- Botón «Inicio» (ícono de casa) con forma de pestaña, antes de las pestañas, resaltado cuando se está en Inicio; también la marca «SentryBox» vuelve a Inicio (deselecciona; las pestañas siguen abiertas).
- Código de referencia: `src/SentryBox.App/ViewModels/HomeViewModel.cs` y el bloque «Inicio» de `Views/MainWindow.axaml`.

## Enlace a la versión de Windows en el README (11/12/2026, TR-DEV-WK)
El README del repo público de la Mac ya tiene, debajo de «App nativa (SwiftUI)…», el párrafo «¿Usas Windows?» con el
enlace a este repo (commit 391bf58 en tonyreeldev/sentrybox). **Copiarlo al README de ~/Documents/Sentrybox** antes de
volver a correr scripts/publish-tree.sh, o se pierde.

## Atajos del sistema a pantalla completa en VNC (30/12/2026, TR-DEV-WK)
En Windows, Windows+R o Alt+Tab actuaban en el servidor y también en el equipo local; corregido en la 0.3.2
(`Views/KeyboardCapture.cs`). **Comprobar en la Mac** si pasa lo mismo a pantalla completa con ⌘Tab, ⌘Espacio, etc.; si
pasa, capturarlos con un CGEventTap (pide permiso de Accesibilidad) solo mientras la pantalla remota ocupa el monitor.

## Disco más lleno en NAS (0.3.1, 15/12/2026)
Llevar el arreglo del QNAP: ver «v0.3.1» en `docs/ESTADO.md`.
