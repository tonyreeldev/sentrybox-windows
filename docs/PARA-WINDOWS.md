# Mejoras hechas en la Mac para llevar a Windows

> **Hecho (15/12/2026, TR-DEV-WK, rama `v0.3.0`)**: los cuatro puntos. Detalle en `docs/ESTADO.md` (sección v0.3.0).

Cosas que nacieron en la app de la Mac (versiones 1.0.3 y 1.0.4, 14/12/2026) y que hay que aplicar aquí antes de la
próxima versión de Windows (propuesta: **0.3.0**, en `src/SentryBox.App/SentryBox.App.csproj` y
`installer/SentryBox.iss`). El código de referencia de la Mac está en el repo público
[tonyreeldev/sentrybox](https://github.com/tonyreeldev/sentrybox) (commits `4d6555d` = 1.0.3 y `9317fe4` = 1.0.4).

Orden sugerido: 1 → 2 → 3 (dependen uno del otro) y 4 aparte. Al terminar cada uno: pruebas, prueba en vivo del
usuario y anotarlo en `docs/ESTADO.md`. En pruebas y capturas, solo nombres de ejemplo (nada de la lista real).

---

## 1. Monitor sin terminal (botón 〰)

Ver CPU, RAM y disco de un servidor **sin abrir la terminal**: conexión SSH de fondo (como «Vigilar», sin ventana)
leída cada **5 s** (como con la terminal abierta). Doble clic sigue abriendo la terminal.

**Core — `src/SentryBox.Core/Monitor/MonitorCenter.cs`** (Mac: `Sources/Sentrybox/Monitor/MonitorCenter.swift`)
- Conjunto nuevo `Peeking` (ids) + `SetPeek(id, on)`. No se guarda: al cerrar la app se apaga.
- En el tick: un servidor se lee si está en vivo (terminal/Archivos), **en Peeking** o vigilado.
  Intervalo = 5 s si en vivo **o en Peeking**; 60 s si solo vigilado. Necesita maestra propia si no está en vivo.
- Al cerrar maestras de «Vigilar» sobrantes: no cerrar si el id está en Peeking.
- Servidor borrado o sin SSH → se quita de Peeking.
- Si abrir la maestra falla (sin conexión o huella sin confirmar) → **se quita de Peeking** (no reintenta cada 5 s;
  «Vigilar» sí sigue reintentando). Huella sin confirmar → estado de error «Confirma la huella abriendo una terminal».
- `Stop()` vacía Peeking (además de cerrar maestras).

**App — `MainViewModel`** (Mac: `AppModel.toggleQuickMonitor`)
- `ToggleQuickMonitor(server)`: si está en Peeking → apagar. Si no: en demostración, encender directo; con bastión
  (ProxyJump) → aviso «X se conecta por un bastión: abre la terminal para ver su monitor»; si no, comprobar la huella:
  conocida → encender; inalcanzable → aviso «No se pudo contactar…»; desconocida o cambiada → la ventana de huella de
  siempre, pero al aceptar **enciende el monitor en vez de abrir la terminal** (HostKeyWindow con un «después: terminal
  | monitor»).
- Cerrar una pestaña de Archivos no cierra la maestra si el servidor está en Peeking.
- Doble clic en un servidor = abrir su conexión principal: SSH, si no VNC, si no RDP (`OpenDefault`), en la lista y en
  las tarjetas de Inicio.

**Pruebas** (Mac: `Tests/SentryboxAppTests/QuickMonitorTests.swift`): lee cada 5 s con maestra; apagar cierra la
maestra y pasa a sin conexión; apagar en un vigilado deja la maestra y vuelve a 60 s; fallo → se apaga solo; servidor
borrado → se quita; Stop vacía; huella conocida enciende sin pestaña; desconocida abre la ventana de huella con
«después: monitor»; inalcanzable avisa; cerrar Archivos no cierra la maestra del monitor.

---

## 2. Inicio = panel de la flota (diseño nuevo)

Reemplaza el Inicio actual (`HomeViewModel.cs` + bloque «Inicio» de `MainWindow.axaml`).
Mac: `Sources/Sentrybox/Views/HomeView.swift` y `Views/Fleet.swift`. Diseño original (Stitch) en la Mac:
`~/Documents/Sentrybox/code.html` (no está en git).

**Encabezado** (sin saludo ni fecha): a la izquierda botón «Alertas» con número (sin respuesta + críticos; baja a
«Necesitan atención»); a la derecha «Actualizado hace X s» (pulsable: vuelve a comprobar todos), «Ir a servidor ⌘K»
(Ctrl+K) y «Nueva terminal» (botón principal). Si hay una actualización lista (punto 4), una píldora verde
«SentryBox X lista» que reinicia y actualiza.

**Cuatro cifras pulsables** (icono arriba a la derecha y subtítulo abajo a la derecha):
- SERVIDORES — «registrados» → filtro Todos.
- EN LÍNEA (verde) — «95,8 % operativo» (un decimal; sin decimal si es entero: «100 % operativo») → filtro Todos.
- SIN RESPUESTA — fondo rojo si > 0, «Requiere revisión» / «Todos responden» → baja a Necesitan atención.
- CRÍTICOS — fondo ámbar si > 0, «Uso > 90 % o ≥ 120 ms» → baja a Necesitan atención.

**Reglas (Core, con pruebas)** — Mac `Fleet.swift`:
- Avisos de un servidor en línea, en este orden: latencia (≥ 100 ms aviso, ≥ 120 ms crítico), DISCO, RAM, CPU
  (> 75 % aviso, > 90 % crítico; el disco es el más lleno). Texto «133 ms», «DISCO 94%».
- Solo cuentan muestras **frescas** (estado del monitor = en vivo).
- Nivel del servidor = el aviso más grave. «Con alertas» = tiene algún aviso; «Críticos» = nivel crítico.
- Orden de la flota: críticos, avisos, normales con datos (por uso máximo, mayor primero), sin datos; luego nombre.
- «hace 12 s / hace 14 min / hace 3 h».

**Necesitan atención** (solo si hay algo): título + etiqueta roja «1 sin respuesta · 3 críticos».
- Por cada caído, tarjeta roja: icono de nube tachada, nombre + etiqueta «Sin respuesta», línea mono
  «IP · Windows · Sin señal desde las 14:05 (hace 2 h)» (o «Sin señal desde que abriste la app» si no respondió en
  toda la sesión: guardar `LastSeen[id]` cada vez que el chequeo de estado responde). Botones «Reintentar»
  (vuelve a comprobar ese servidor; «Comprobando…» mientras) y «Ver servidor».
- Debajo, rejilla de fichas de los **críticos**: punto rojo/ámbar, nombre y etiqueta con sus avisos
  («133 ms · DISCO 88%»); clic → el servidor.

**En línea** (solo servidores **con SSH** en línea): título + filtros «Todos (n) · Con alertas (n) · Windows · Linux»
y a la derecha «Pausar monitoreo» / «Reanudar monitoreo». Rejilla de tarjetas (mín. ~300 px):
- Punto (rojo crítico, ámbar aviso, verde), nombre, botón 〰 (solo al pasar el ratón), y a la derecha botones
  cuadrados Archivos (carpeta) y Terminal.
- Línea «Windows · 24 ms · encendido 15d 11h» (latencia en ámbar si ≥ 100 ms).
- Separador y los **indicadores de la antigua lista lateral, en grande**: mini gráfico de CPU de los últimos ~2 min
  (24 muestras, ocupa el ancho que sobra, 30 px de alto) + «CPU 45%»; barra vertical de RAM (10×30) + «RAM 60%»;
  anillo del disco más lleno (30 px, trazo 4) + «DISCO 93%» (tooltip con el nombre del disco). Cada métrica con su
  color (CPU celeste, RAM violeta, disco verde azulado), ámbar > 75 %, rojo > 90 %, gris sin datos.
- Clic = ver servidor; doble clic = abrir conexión. Los botones de la tarjeta no deben disparar el clic de la tarjeta.

**Monitor automático de Inicio** (decisión del usuario: solo mientras Inicio está a la vista) — Mac
`AppModel.startHomeMonitor / stopHomeMonitor / toggleHomeMonitorPause`:
- Al mostrarse Inicio: encender (SetPeek) los servidores con SSH, en línea, sin terminal/Archivos abiertos y con la
  **huella ya confirmada** (comprobación en paralelo, cacheada por sesión; aceptar una huella borra su caché).
  Recordar cuáles encendió Inicio (`HomePeeks`). Los que no tienen huella confirmada o van por bastión → `HomeSkipped`,
  aviso ámbar «N sin monitor: confirma su huella abriendo la terminal una vez».
- Si un servidor pasa a responder con Inicio a la vista → encenderlo también.
- Al salir de Inicio o con «Pausar monitoreo»: apagar **solo** los de `HomePeeks`; los encendidos a mano con 〰 se
  quedan. La pausa dura la sesión. Apagar a mano con 〰 uno de Inicio lo saca de `HomePeeks`.
- Cifra «VIGILADOS» desaparece; «Avisos activos» (de los vigilados) y «Sesiones abiertas» se quedan.

**Pruebas** (Mac: `FleetTests.swift`, `HomeTests.swift`): avisos y su orden, niveles de latencia, filtros, orden
por prioridad y por latencia, «% operativo», «hace X»; Inicio enciende solo en línea + huella conocida y apaga al
salir; los manuales sobreviven; pausa/reanudar.

---

## 3. Lista lateral compacta

Mac: `Sources/Sentrybox/Views/Sidebar.swift` (+ `SidebarBadge` en `Fleet.swift`, `AppModel.sidebarGroups`).
- Encabezado: «Servidores», conteo corto «23/24» (mono) y botón de refrescar.
- Buscador + **menú de protocolo** al lado («Proto: Todos», «SSH (24)», «VNC (5)», «RDP (1)») en lugar de las fichas.
- Selector «Todos · En línea · **Sin señal**» (antes «Sin conexión»).
- Grupos con encabezado en franja (nombre en mayúsculas + «5/5» mono a la derecha, plegables). Primero un grupo
  **«SIN CONEXIÓN»** en rojo con los que no responden (sacados de su grupo; conteo simple «1»). No aparece con el
  filtro «En línea».
- Filas compactas para **todos** los servidores (también VNC/RDP): punto + nombre completo + **una sola etiqueta**
  a la derecha (mono):
  - sin respuesta → «Sin señal» (rojo con fondo);
  - con avisos → el más grave con la primera palabra capitalizada («Disco 94%», «Ram 83%», «133 ms»; rojo o ámbar
    con fondo);
  - con SSH y el monitor en error → «Sin monitor» (gris, punto gris);
  - si no → la latencia «24 ms» (gris, punto verde); comprobando → «…».
- Al pasar el ratón la etiqueta se cambia por el botón 〰 (si hay SSH) y «⌨ Conectar» (abre SSH/VNC/RDP).
- Icono 〰 verde pequeño junto a la etiqueta solo si el monitor lo encendió el usuario a mano (no los de Inicio).
- Menú contextual: añadir «Ver el monitor» / «Dejar de ver el monitor».
- Se van los mini medidores de la fila (pasaron a las tarjetas de Inicio) y las fichas de protocolo.

**Pruebas**: reglas de la etiqueta; grupo «Sin conexión» primero y oculto con «En línea».

---

## 4. Actualizaciones automáticas

Decisiones del usuario (Mac): canal = **releases del repo público** (aquí `tonyreeldev/sentrybox-windows`, asset
`SentryBox-<versión>-setup-x64.exe`); al detectar una versión mayor **se descarga sola y se instala al cerrar** la app.
Mac: `Sources/SentryboxCore/Update/UpdateFeed.swift`, `Sources/Sentrybox/Update/Updater.swift`,
`Update/UpdateSettings.swift`.

**Core** (con pruebas):
- `AppVersion` comparable por números (`v0.3.10 > v0.3.9`, «1.0» = «1.0.0», texto inválido → null).
- Leer `https://api.github.com/repos/tonyreeldev/sentrybox-windows/releases/latest` (cabeceras
  `Accept: application/vnd.github+json`, `User-Agent: SentryBox-Updater`): descartar borradores y preliminares,
  tag que no sea versión, sin el asset del instalador, o URL que no sea https. Variable `SENTRYBOX_UPDATE_FEED`
  para apuntar a un canal de prueba (`file:///…/latest.json`, también en modo demostración).

**App**:
- Revisar 8 s después de abrir y luego cada 24 h, si el interruptor está activo (por defecto sí; guardado en ajustes).
- Descargar a `%LOCALAPPDATA%\SentryBox\Actualizaciones\<versión>\`. Si falla o no pasa la verificación, borrar esa
  carpeta. Al abrir, borrar descargas de versiones ≤ la actual.
- **Verificación** (punto a decidir con el usuario): la Mac exige que la descarga esté firmada con el **mismo
  certificado** que la app instalada (certificado propio que solo existe en esa Mac). En Windows lo equivalente:
  firmar el instalador y el .exe con un certificado propio de firma de código (`New-SelfSignedCertificate -Type
  CodeSigningCert`, guardado solo en el almacén del usuario de este PC, **nunca en OneDrive ni en el repo**) con
  `signtool sign` en `scripts/build-installer.ps1`, y que el actualizador compare la huella (thumbprint) del firmante
  del instalador descargado con la del firmante del propio `SentryBox.exe` (y que la firma sea íntegra). Sin firma
  propia → el actualizador se desactiva solo (como en la Mac con compilaciones ad-hoc).
- **Instalar al cerrar**: al salir, si hay versión lista, lanzar un proceso desacoplado que espere a que termine el
  proceso de la app y ejecute el instalador en silencio (`/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`; revisar en
  `installer/SentryBox.iss` que el instalador por usuario no pida permisos y que `CloseApplications` no moleste).
  «Reiniciar y actualizar» = lo mismo y volver a abrir la app al terminar.
- Interfaz: Ajustes → sección «Actualizaciones» (interruptor «Descargar las versiones nuevas e instalarlas al cerrar»,
  estado: «Versión X: es la última (revisado a las HH:mm)», «Descargando la versión X…», «La versión X está lista: se
  instala al cerrar SentryBox», errores; botones «Buscar ahora» / «Reiniciar y actualizar»; texto «Busca al abrir y
  cada 24 h en github.com/tonyreeldev/sentrybox-windows. Solo instala versiones firmadas con el mismo certificado que
  esta.»), opción de menú «Buscar actualizaciones…» con el resultado en un aviso, y la píldora en Inicio.
- La primera versión con actualizador se instala a mano; desde ahí, las siguientes llegan solas. Publicar siempre desde
  el PC que tiene el certificado.

**Pruebas** (Mac: `UpdateFeedTests.swift`, `UpdaterTests.swift`): versiones; lectura de la release y rechazos;
con apps/instaladores falsos y canal `file://`: descarga y queda lista, misma versión → al día, firma ajena →
rechazada y caché borrada, versión distinta a la anunciada → rechazada; instalar al cerrar lanza el instalador solo si
hay versión lista. Prueba real de punta a punta con un canal local antes de publicar: una versión N detecta N+1, la
instala al cerrar; una N+1 firmada con otro certificado se rechaza.
