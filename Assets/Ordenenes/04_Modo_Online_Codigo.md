# Especificación: Modo Online 1v1 con Código de Invitación (Estilo Among Us)

## Contexto y Restricciones Obligatorias
Lee `CLAUDE.md` antes de modificar archivos y respeta todas las reglas del proyecto:
- **Servicios permitidos:** Únicamente UGS **Authentication** (anónimo), **Cloud Save** (Custom Data en servidor / caché local) y **Cloud Code** (`CloudCode~/DuelModule/`). Prohibido usar Relay, Lobby, Netcode o Matchmaker.
- **Escena única:** Todo ocurre dentro de `Assets/Scenes/Rps.unity` usando `ScreenRouter` y un solo `UIDocument`.
- **Idioma:** Todo el código C#, nombres de clases, métodos, variables, logs y tests en **inglés**. Todos los textos visibles para el jugador en **español** registrados mediante `UiText` (nunca hardcodeados en controladores).
- **Estilos UI Toolkit (Unity 6.3):** Editar `Assets/UI/Styles/theme.uss` (después de `main.uss`). No usar `gap`, `line-height` ni `@keyframes` en USS.

## Objetivo Funcional
Agregar el modo **2 jugadores online** en la pantalla **Elige un modo** para jugar entre dos PCs mediante un código de invitación corto, con selección secreta de 10 segundos por ronda (Mejor de 5).

## Tareas a Implementar

### 1. Autoridad en `DuelOnlineEngine` y `CloudCode~/DuelModule/`
- **Código de invitación:** Al llamar a `CreateDuel` en modo sala privada (`invite_mode`), generar un `invite_code` alfanumérico de 6 caracteres en mayúsculas (ej. `K7P9QX`), único y activo, almacenado en Cloud Save Custom Data junto con el `match_id`.
- **Unirse por código:** Permitir que `JoinDuel` acepte el `invite_code` de 6 caracteres para vincular al segundo `context.PlayerId` e iniciar la Ronda 1.
- **Ronda de 1 elección y temporizador de 10 segundos:**
  - Cada ronda dura **10 segundos** medidos con el reloj del servidor (`round_deadline_utc`), con un margen técnico de latencia de red de 1.5s para envíos en tránsito.
  - Cada jugador envía **1 sola jugada** (`Guerrero`, `Maga` o `Asesino`) mediante `SubmitSequence` / `SubmitPick` usando `requestId` idempotente.
  - **Ceguera total durante la ronda:** Mientras la ronda esté en curso (`WAITING_PICKS`), `DuelView` **debe ocultar** la elección del rival (`opponent_pick = null`) y el resultado/ganador de la ronda (`round_winner = null`). Ningún cliente puede saber qué eligió el otro ni quién ganó hasta que la ronda cierre.
  - **Cierre de ronda:** La ronda cierra cuando ambos jugadores enviaron su jugada o cuando expira el reloj de 10 segundos del servidor (si un jugador no eligió a tiempo, pierde la ronda por timeout de turno; si ninguno eligió, es empate).
  - Resolver el ganador del choque exclusivamente con `RpsRulesEngine` (primero en llegar a 3 rondas ganadas gana la serie).
- **Tests unitarios:** Escribir pruebas en `CloudCode~/DuelModule.Tests` cubriendo: creación y unión por `invite_code`, ocultamiento de jugada y ganador en `DuelView` antes del cierre, resolución al enviar ambos, timeout de 10 segundos y validación anti-trampas. Ejecutar `dotnet test` y verificar que pasen al 100%.

### 2. UI en Pantalla `Elige un modo` y Sala de Espera
- Agregar una tercera tarjeta en la pantalla de selección de modo (`Elige un modo`) con estética coherente con las tarjetas existentes:
  - Título: `2 jugadores online`
  - Subtítulo: `Crea o únete con código de invitación`
- Al seleccionar esta opción, mostrar el panel de sala online con dos flujos:
  - **Crear sala:** Muestra el código de 6 caracteres en grande, un botón para copiar el código al portapapeles (`GUIUtility.systemCopyBuffer`) y un indicador de espera (`Esperando rival...`) que sondea/escucha el push hasta que el segundo jugador se una.
  - **Unirse con código:** Campo de texto de 6 caracteres (auto-mayúsculas) y botón `Unirse`, mostrando mensajes claros de error si el código no existe, ya expiró o la sala está llena.

### 3. Pantalla de Selección con Temporizador (10s) y Sincronización VS
- Reutilizar el flujo de selección de luchador (`Guerrero`, `Maga`, `Asesino`) mostrando un contador visual de **10 a 0 segundos** sincronizado con `round_deadline_utc`.
- Al elegir un luchador, bloquear los botones de selección, enviar la jugada a `IDuelOnlineService` y mostrar el estado `Jugada fijada. Esperando al rival...` sin revelar nada del oponente.
- Escuchar `DuelPushPayload` y mantener un sondeo ligero (`GetDuel`) como respaldo hasta recibir la ronda cerrada.
- Al cerrarse la ronda en el servidor, poblar `RpsSeries` con el resultado oficial y navegar al **VS Screen** para ejecutar la revelación y animación Attack/Hurt existente.
- Si el proyecto no tiene Project ID vinculado o falla la red, degradar con aviso limpio sin bloquear la app.

## Criterios de Aceptación
1. `cd CloudCode~/DuelModule.Tests && dotnet test` compila y pasa todas las pruebas nuevas y existentes.
2. No hay warnings de importación en `Assets/UI/Styles/theme.uss`.
3. Ningún texto visible está hardcodeado fuera de `UiText`.
4. Durante los 10 segundos de elección, el JSON de `DuelView` no contiene la jugada del rival ni el ganador de la ronda.