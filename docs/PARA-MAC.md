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
