# steamn't

Lanzador ligero para la biblioteca de Steam (WinForms, .NET Framework 4.8, sin dependencias).

## Compilar

```powershell
.\build.ps1        # genera bin\steamnt.exe (con steamn't cerrado: bandeja → Salir)
```

## Qué hace

- **Biblioteca**: lee `libraryfolders.vdf` y los `appmanifest_*.acf`; portadas desde `appcache\librarycache` o el CDN de Steam.
  Vista de lista o de cuadrícula, favoritos, categorías y juegos ocultos (`bin\games.json`).
- **Jugar**: arranca Steam en segundo plano con `SteamArgs` y `-applaunch <id>`, más las opciones de lanzamiento del juego.
  Al cerrar el juego, espera a que acaben las descargas y apaga Steam si lo abrió steamn't.
- **Actualizar**: pide a Steam (`steam://validate/<id>`) que verifique el juego y descargue lo que falte, sin lanzarlo ni mostrar su ventana.
  *Actualizar todo* lo hace con los pendientes.
- **Progreso**: sale de `logs\content_log.txt` de Steam. El porcentaje es una estimación: Steam solo anota la velocidad
  una vez por minuto y entre medias se usa el tráfico de red del equipo.
- **Cierre automático**: cuando no queda nada instalándose o actualizándose, cierra Steam si lo abrió steamn't.
- **Buscar actualizaciones**: consulta la versión publicada con SteamCMD (sesión anónima), sin abrir Steam. Automático cada
  `CheckUpdatesHours` horas si SteamCMD está instalado.
- **Actualización programada**: cada día a una hora fija, con opción de apagar el PC (cuenta atrás de 2 minutos; no se apaga
  si alguien lo está usando, hay un juego abierto o algo ha fallado). El PC y steamn't deben estar encendidos.
- **Mover a otra biblioteca**: con Steam cerrado; copia, comprueba tamaños y solo entonces borra el original.
- **Desinstalar**: a través de Steam (`steam://uninstall/<id>`).
- **Actualizar con SteamCMD**: abre una consola con `+app_update <id>`. La contraseña se escribe en esa consola.
- **Bandeja**: al cerrar la ventana sigue en la bandeja; notifica cuando termina una actualización o falla.

## Configuración

`bin\steamnt.ini` (también desde *Opciones → Editar steamnt.ini*). La clave y el token de la Web API se guardan cifrados
con DPAPI: solo sirven para este usuario de Windows. Los errores van a `bin\steamnt.log`.

## Estructura

```
src/Steamnt/
  Library/   parser VDF, bibliotecas, portadas, preferencias por juego, mover juegos
  Launcher/  arranque de Steam, vigilancia de juegos y descargas, ocultar su ventana
  Updates/   SteamCMD y búsqueda de versiones
  UI/        ventana principal, cuadrícula, cabecera, diálogos
```