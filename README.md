# steamn't

Lanzador ligero para la biblioteca de Steam (WinForms, .NET Framework 4.8, sin dependencias).

## Compilar y probar

```powershell
.\build.ps1        # genera bin\steamnt.exe (con steamn't cerrado: bandeja → Salir)
.\test.ps1         # pruebas automáticas; no tocan Steam ni tus datos
```

Para instalarlo: *Opciones → Archivos y versión → Instalar en este equipo*. Copia el programa y sus datos a
`%LOCALAPPDATA%\Programs\steamnt`, sin permisos de administrador. Se desinstala desde la configuración de Windows.

## Qué hace

### Biblioteca

- Lee `libraryfolders.vdf` y los `appmanifest_*.acf`; portadas desde `appcache\librarycache` o el CDN de Steam.
- Vista de lista o de cuadrícula, orden común a las dos, favoritos, categorías y juegos ocultos (`games.json`).
- **Selección múltiple** con Ctrl, Mayús o Ctrl+A para actualizar u organizar varios a la vez.
- **Juegos de fuera de Steam** (`external.json`): los instalados de Epic y GOG, o cualquier `.exe`.
- **Mover a otra biblioteca**: con Steam cerrado; copia, comprueba tamaños y solo entonces borra el original.
- **Desinstalar**: a través de Steam (`steam://uninstall/<id>`).
- **Novedades y parches** y **logros** desde la Web API (los logros necesitan clave o token).

### Jugar

- Arranca Steam en segundo plano con `SteamArgs` y `-applaunch <id>`, más las opciones de lanzamiento del juego.
  Al cerrar el juego, espera a que acaben las descargas y apaga Steam si lo abrió steamn't.
- **Perfil por juego**: resolución, plan de energía y programas que cerrar mientras se juega. Se deshace al salir, también
  si steamn't se cerró entretanto (`profile.json`).
- Desde la bandeja (recientes y favoritos), con un **atajo global** (Ctrl+Alt+S) o con **mando** (XInput).

### Actualizar

- Pide a Steam (`steam://validate/<id>`) que verifique el juego y descargue lo que falte, sin lanzarlo ni mostrar su ventana.
- **Cola** con orden, pausa y reanudación. Steam no tiene una orden externa de pausa: pausar lo cierra, y él conserva lo ya
  descargado. Si steamn't se cierra a mitad, al volver retoma lo pendiente (`session.json`).
- **Progreso**: sale de `logs\content_log.txt` de Steam. El porcentaje es una estimación: Steam solo anota la velocidad
  una vez por minuto y entre medias se usa el tráfico de red del equipo.
- **Copias de partidas**: antes de actualizar, guarda en zip las carpetas elegidas de cada juego (`partidas\`, las últimas 10).
  Solo en las actualizaciones pedidas desde steamn't; restaurar hace antes una copia de lo actual.
- **Cierre automático**: cuando no queda nada instalándose o actualizándose, cierra Steam si lo abrió steamn't.
- **Buscar actualizaciones**: consulta la versión publicada con SteamCMD (sesión anónima), sin abrir Steam. Automático cada
  `CheckUpdatesHours` horas si SteamCMD está instalado.
- **Actualización programada**: cada día a una hora fija, con opción de apagar el PC (cuenta atrás de 2 minutos; no se apaga
  si alguien lo está usando, hay un juego abierto o algo ha fallado). El PC y steamn't deben estar encendidos.
- **Actualizar con SteamCMD**: abre una consola con `+app_update <id>`. La contraseña se escribe en esa consola.

### Además

- **Estadísticas**: horas por semana, más jugados y juegos olvidados. Las partidas se leen del registro de Steam, así que
  incluyen las de los meses que conserve (`sessions.json`).
- **Limpieza de disco**: juegos por tamaño y restos sin juego instalado. Los restos van a la papelera, solo los marcados.

## Configuración

*Opciones → Ajustes*, o `steamnt.ini` junto al ejecutable. La clave y el token de la Web API se guardan cifrados con DPAPI:
solo sirven para este usuario de Windows. Los errores van a `steamnt.log`.

## Publicar una versión

1. Subir el número en `src\Steamnt\Version.cs`, compilar y probar.
2. `gh release create v1.2.0 bin\steamnt.exe --notes "…"`

steamn't busca cada día la última versión publicada y, si se acepta, la descarga, comprueba su SHA-256 y se reinicia.
Solo funciona si el repositorio es público: GitHub no muestra las versiones de uno privado sin iniciar sesión.

## Estructura

```
src/Steamnt/
  Library/   bibliotecas, portadas, preferencias, historial, juegos externos, partidas, limpieza, Web API
  Launcher/  arranque de Steam, cola, vigilancia de juegos y descargas, perfiles
  Updates/   SteamCMD, búsqueda de versiones y actualización de steamn't
  UI/        ventana principal, cuadrícula, diálogos, atajo y mando
tests/       pruebas automáticas
```
