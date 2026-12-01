# DuelModule — autoridad del Duelo de Gremios entre dos cuentas (Cloud Code)

Módulo de Unity Cloud Code (C#, .NET 9) que es la **única autoridad** de un duelo entre dos jugadores. El cliente envía intenciones ("crear", "unirme", "estas son mis tres jugadas", "esta es mi jugada", "reclamar victoria") y dibuja lo que el servidor responde. Todo lo demás lo decide este módulo: quién está en el duelo, cuándo se cierra una ronda, el daño, el HP, el ganador y si el rival estuvo callado el tiempo suficiente.

El módulo sirve **dos modos** sobre las mismas reglas, la misma persistencia y las mismas vistas:

| Modo (`mode` al crear) | Qué es | Cómo se juega |
|---|---|---|
| `duel` (por defecto) | El "Duelo de Gremios" asíncrono de 100 HP | 3 choques por ronda, 15 de daño por choque ganado, KO o tope de rondas, "reclamar victoria" tras 10 minutos de silencio |
| `rps_invite` | Sala privada 1v1 con **código de invitación** (estilo Among Us) | Una jugada oculta por jugador y ronda, la ronda se cierra a los **10 s** del reloj del servidor, primero en ganar 3 rondas |

No reescribe las reglas del equipo: ejecuta las suyas. `DuelResolver` (3 choques, 15 de daño, KO y tope de rondas), `DuelTimeout` ("reclamar victoria"), `DuelMoveCodec`, `RpsRulesEngine` y `DuelStateDto` de `Assets/Scripts/Core` se **compilan dentro del módulo** con `<Compile Include>`. Lo que añade `DuelOnlineEngine` es quién puede hacer qué, en qué orden y qué ve cada jugador.

> Documentación de Cloud Code usada: https://docs.unity.com/en-us/cloud-code/3.0.0 (módulos C#, *push messages*, errores y límites).
>
> **Aviso de versión:** esa documentación es la de Cloud Code **3.0.0**, pero el paquete de cliente `com.unity.services.cloudcode` 3.0.0 exige Unity 6000.7. Este proyecto usa Unity 6000.3, así que el cliente usa la **2.10.4**, que ya incluye las suscripciones a mensajes (desde la 2.4.0). El módulo de servidor no depende de esa versión.

## 1. Por qué hace falta (el problema del documento compartido)

Hoy `DuelCloudService` guarda cada duelo en **Cloud Save Player Data**. Hay dos problemas para un PvP entre dos cuentas:

1. **Cada cuenta ve su propia copia.** Dos jugadores no comparten un documento, así que no hay partida común.
2. **Player Data es de la clase Default: el propio jugador puede escribirla con su token** desde la API REST, sin pasar por el juego (lección `ERR-KB-006` de TTTXO). Un cliente modificado podría poner `hp: 100`, `ganador: yo` o cambiar su secuencia después de ver la del rival. Y si el documento compartido contuviera ambas `secuencia_actual`, cada jugador **descargaría la secuencia pendiente del rival** antes de enviar la suya (información oculta expuesta).

Por eso el estado autoritativo vive en este módulo, en Cloud Save *custom data* que solo se lee y escribe con el *service token*, y el cliente solo recibe una **vista proyectada por jugador** (`DuelView`). La copia de Player Data pasa a ser una caché local.

## 2. El sistema de mensajes

Cloud Code ofrece dos canales y el juego usa los dos:

| Canal | Quién → quién | Para qué | API |
|---|---|---|---|
| **Llamada a función** | cliente → módulo | Enviar una intención. La respuesta es siempre la vista actualizada del duelo. | cliente: `CloudCodeService.Instance.CallModuleEndpointAsync<T>`; servidor: `[CloudCodeFunction]` |
| **Mensaje push** | módulo → cliente | Avisar al rival de que algo cambió ("ve a consultar tu duelo"). | servidor: `IPushClient.SendPlayerMessageAsync`; cliente: `CloudCodeService.Instance.SubscribeToPlayerMessagesAsync` |

El mensaje push **nunca lleva una jugada**: es un aviso liviano (`DuelPushPayload`: código, evento, ronda, fase) con `messageType = "duel_updated"`. Quien lo recibe llama a `GetDuel` y obtiene *su* vista. La documentación no garantiza la entrega de los push (solo llegan a clientes ya suscritos), por eso el cliente **también sondea `GetDuel`**; el push hace que se sienta inmediato y el sondeo lo hace correcto si se pierde.

### Funciones (contrato en `Assets/Scripts/Core/Duel/Online/DuelOnlineContract.cs`)

| Función | Quién la llama | Parámetros | Qué valida el servidor |
|---|---|---|---|
| `CreateDuel` | Jugador A | `requestId`, `displayName`, `mode` (`duel` o `rps_invite`) | El código se deriva de `(playerId, requestId)`: un reintento encuentra el mismo duelo y nunca crea dos. Si el código existe y no es un reintento tuyo, `conflict` y **no se sobrescribe**. El código es el **`invite_code`** de 6 caracteres que la sala muestra. |
| `JoinDuel` | Jugador B | `matchCode` (el código de invitación), `requestId`, `displayName` | El duelo existe, espera rival, no es el tuyo y no está lleno. Abre la ronda 1 (con su reloj de 10 s en `rps_invite`) y avisa al creador (push `rival_joined`). |
| `SubmitSequence` | Cada jugador, una vez por ronda (`duel`) | `matchCode`, `moves` (3 de `Guerrero`/`Maga`/`Asesino`), `expectedRound`, `requestId` | Ver el orden de comprobaciones más abajo. La secuencia se guarda **oculta**; al llegar la segunda, resuelve la ronda con `DuelResolver`. Un `rps_invite` responde `wrong_state`. |
| `SubmitPick` | Cada jugador, una vez por ronda (`rps_invite`) | `matchCode`, `move` (`Guerrero`/`Maga`/`Asesino`), `expectedRound`, `requestId` | Una sola jugada oculta. Si ya llegaron las dos, cierra la ronda al momento; si no, la cierra el reloj. Una jugada fuera de la ventana (10 s + 1,5 s de margen) responde `wrong_state`. |
| `GetDuel` | Ambos (push + sondeo) | `matchCode` | Eres participante. Aplica primero el reloj. Nunca devuelve la jugada pendiente del rival. |
| `ClaimVictory` | Quien está esperando (`duel`) | `matchCode`, `requestId` | `DuelTimeout.TryClaimVictory` con el **reloj del servidor**: ya jugaste esta ronda, el rival no, y pasaron los 10 minutos. Si no, `claim_not_available`. En `rps_invite` no aplica. |

La identidad del jugador sale **siempre** de `context.PlayerId`, nunca de un parámetro.

### Qué ve cada jugador (`DuelView`)

La vista se construye por jugador (`DuelOnlineEngine.BuildView`): su HP y el del rival, si cada uno ya envió (`YouHaveSubmitted`, `RivalHasSubmitted`), su **propia** secuencia pendiente (para reconectar), el estado por jugador en el vocabulario del equipo (`TU_TURNO` / `ESPERANDO_RIVAL` / `FINALIZADO`), la hora (del servidor) en que se desbloquea "reclamar victoria" y la **última ronda cerrada** (ahí sí aparecen las dos secuencias, juntas).

En una sala privada la vista añade `invite_code`, `round_deadline_utc` (unix, reloj del servidor), `your_score`/`rival_score` y, de la última ronda cerrada, `last_round.your_pick`, `last_round.rival_pick`, `last_round.winner` y los dos `timed_out`. Mientras la ronda está abierta (`round_state = waiting_picks`) **`opponent_pick` y `round_winner` viajan como `null`**: nadie puede saber qué eligió el otro ni quién ganó hasta que la ronda cierre.

`Result` informa del desenlace sin lanzar excepciones: `applied`, `replayed`, `stale_round`, `already_submitted`, `wrong_state`, `invalid_argument`, `not_a_participant`, `not_found`, `claim_not_available`, `conflict`.

## 3. Diagrama de una ronda

### Modo `duel` (100 HP, tres choques)

```
Cliente A                 DuelModule (Cloud Code + Cloud Save)               Cliente B
   | SubmitSequence([G,G,A], r=2) ──►  guarda A=[G,G,A] (oculta)                 |
   | ◄── vista: YouHaveSubmitted, RivalHasSubmitted=false                        |
   |                           ── push "rival_submitted" ───────────────────────►|
   |                                                       GetDuel ◄─────────────|
   |                                                       vista: RivalHasSubmitted=true (sin la secuencia)
   |                           ◄──── SubmitSequence([M,A,A], r=2) ───────────────|
   |                           resuelve con DuelResolver: 3 choques, daño, HP    |
   |                           ronda=3; push "round_resolved" ──────────────────►|
   | (push) → GetDuel ───────► vista: LastRound con los 3 choques de los dos     |
   |  animar choques                                          animar choques     |
```

### Modo `rps_invite` (sala privada, una jugada y 10 segundos)

```
Cliente A                 DuelModule (Cloud Code + Cloud Save)               Cliente B
   | CreateDuel(mode=rps_invite) ───►  documento con Code=invite_code            |
   | ◄── vista: waiting_for_rival, invite_code=K7P9QX                            |
   |  (muestra/copia el código y sondea GetDuel cada ~1 s)                       |
   |                           ◄──── JoinDuel(matchCode=K7P9QX) ─────────────────|
   |                           abre ronda 1: round_deadline_utc = ahora + 10 s   |
   |                           push "rival_joined" ────────────────────────────►|  ◄── vista: ronda 1 abierta
   | (sondeo) ───────────────► GetDuel                                            |
   | ◄── ronda 1 abierta, tu jugada pendiente                                    |
   |  elegir (10 s)                                                              |  elegir (10 s)
   | SubmitPick(Guerrero, r=1) ──► guarda A=Guerrero (oculta)                     |
   |                           ── push "rival_submitted" ───────────────────────►|  (sabe que ya jugaste, no qué)
   |                           ◄──── SubmitPick(Asesino, r=1) ──────────────────|
   |                           cierra la ronda: RpsRulesEngine, Guerrero gana    |
   |                           ronda=2 con reloj nuevo; push "round_resolved"    |
   | ◄── LastRound: your_pick=Guerrero, rival_pick=Asesino, winner="you"         |
   |  VS Screen: revela y anima                              VS Screen: revela y anima
```

Si nadie juega, cualquier llamada posterior (el sondeo `GetDuel`) aplica el reloj: al pasar los 10 s + 1,5 s de margen la ronda se cierra sola. Si jugó uno, gana la ronda; si no jugó ninguno, empate y ronda nueva.

## 4. Reglas de autoridad (en `DuelOnlineEngine`, código puro y probado)

Orden de comprobaciones en cada acción de jugador (importa):

1. **Argumentos** (exactamente 3 jugadas, o una jugada válida en una sala privada; cada una un código válido).
2. **Pertenencia** al duelo.
3. **Idempotencia**: si el `requestId` ya se procesó, responde `replayed` sin tocar nada, **antes** de mirar la ronda. Si no, un reintento tras perder la respuesta parecería una secuencia "vieja".
4. **Fase** (en curso) y **modo** (`SubmitSequence` solo en `duel`, `SubmitPick` solo en `rps_invite`).
5. **Ronda** (`expectedRound == ronda actual`, si no `stale_round`).
6. **Una jugada por ronda**: no se puede cambiar una jugada oculta (`already_submitted`).

Además:

- **Información oculta:** las secuencias/jugadas pendientes viven solo en el registro del servidor; ninguna vista ni push las incluyen. En una sala privada, `opponent_pick` y `round_winner` son `null` mientras la ronda está abierta.
- **Reloj:** Cloud Code no tiene temporizadores. Cada llamada aplica primero el reloj (`Tick`): un duelo sin rival expira a los 10 min y **una ronda de sala privada se cierra al cumplirse los 10 s + 1,5 s de margen**. En `rps_invite`, quien no eligió pierde la ronda; si no eligió nadie, es empate. La ausencia del rival en el modo `duel` **no** se resuelve sola: es una reclamación explícita (`ClaimVictory`).
- **Serie de la sala privada:** primero en 3 rondas ganadas. Los empates no suman y repiten ronda; el tope de seguridad (`RpsMaxRounds = 20`) cierra como empate un duelo en el que nadie gana.
- **Concurrencia:** los dos jugadores escriben el mismo documento en la misma ronda. Se guarda con **write lock**: si otra llamada cambió el duelo entre mi lectura y mi escritura, Cloud Save rechaza con 409 y `DuelFunctions.ApplyAsync` vuelve a leer y a aplicar (hasta 4 intentos). Es seguro repetir porque toda acción es idempotente por `requestId`.
- **Versión del protocolo:** `DuelOnlineProtocol.Version` (ahora **2**, por las salas privadas) viaja en cada `DuelView` (vale 0 si el módulo no envía el campo, así que un módulo antiguo también se detecta). Si no coincide con la del cliente, el cliente se niega a jugar y pide actualizar.
- **Entrada no confiable:** el código se valida contra el alfabeto antes de construir el id del documento (`duel-CODE`) y los nombres se limpian (sin caracteres de control, máximo 24).
- **Datos en Cloud Save:** el duelo va en *custom data* (solo servidor). **Confirmar en el Dashboard que su clase de acceso no es pública**, porque contiene las jugadas ocultas.

## 5. Estructura

```
CloudCode~/                      (el ~ hace que Unity ignore la carpeta)
  DuelModule/
    DuelModule.csproj / .sln     net9.0; incluye Assets/Scripts/Core/**/*.cs por <Compile Include>
    ModuleConfig.cs              ICloudCodeSetup: registra IGameApiClient (IPushClient lo inyecta Cloud Code)
    DuelFunctions.cs             las 5 funciones [CloudCodeFunction] + push al rival
    DuelStore.cs                 lectura/escritura en Cloud Save con write lock
    Properties/PublishProfiles/FolderProfile.pubxml   exigido por la ventana de Deployment
  DuelModule.Tests/              pruebas con dotnet (mismos fuentes que Unity)
Assets/Scripts/Core/Duel/Online/
  DuelOnlineContract.cs          constantes, mensajes y vistas (compartido cliente ↔ servidor)
  DuelOnlineEngine.cs            máquina de estados pura del duelo online (sin E/S, sin reloj, sin Unity)
Assets/Scripts/Game/Duel/Online/
  IDuelOnlineService.cs          lo que necesitan las pantallas
  UgsDuelOnlineService.cs        llamadas + suscripción push + sondeo + custodia del requestId
Assets/CloudCode/DuelModule.ccmr referencia del módulo para la ventana de Deployment
```

El registro que guarda el módulo (`DuelRecord`) es un objeto de propiedades planas a propósito: `System.Text.Json` ignora los campos públicos que usa `DuelStateDto`. El motor lo convierte a `DuelStateDto` para correr las reglas del equipo y copia el resultado de vuelta.

## 6. Compilar y probar

```
cd CloudCode~/DuelModule.Tests
dotnet test
```

Corre en segundos y sin Unity las pruebas de `Assets/Scripts/Tests/Core/DuelOnlineEngineTests.cs` y `DuelOnlineInviteTests.cs` (los mismos archivos que ejecuta el Test Runner de Unity), junto con las del resolutor y las reglas de RPS. Incluyen las trampas típicas: enviar dos veces, repetir una petición, leer la secuencia del rival, reclamar una victoria antes de tiempo o sin haber jugado, secuencias inválidas, jugar fuera de los 10 segundos, elegir dos veces en la misma ronda, y que la vista de la ronda abierta no contenga la jugada del rival.

`DuelViewPrivacyTests.cs` (solo en este proyecto, porque usa `System.Text.Json`) comprueba sobre el **JSON real** la regla de ceguera: con la ronda abierta, la vista serializada no contiene la jugada pendiente del rival ni el ganador de la ronda, y un documento guardado antes de existir las salas privadas sigue leyéndose como modo `duel`.

Para comprobar que el módulo compila y se publica como lo hace la ventana de Deployment:

```
cd CloudCode~/DuelModule
dotnet publish DuelModule.csproj -c Release -p:PublishProfile=FolderProfile
```

## 7. Despliegue

1. Vincular el proyecto de Unity a un proyecto de UGS (*Edit → Project Settings → Services*) y elegir el entorno. Cada integrante usa el suyo.
2. En el Dashboard de UGS, habilitar **Authentication**, **Cloud Code** y **Cloud Save** del entorno.
3. `Window → Deployment`: tildar `Assets/CloudCode/DuelModule.ccmr` (apunta a `DuelModule.sln` con una ruta relativa) y *Deploy Selected*, o con el UGS CLI: `ugs deploy Assets/CloudCode/DuelModule.ccmr`. **No se pudo comprobar aquí que la ventana lo liste** (hace falta el proyecto de UGS vinculado); si no aparece, instalar el paquete `com.unity.services.deployment`.

> **Estado:** el módulo compila con las reglas del equipo, se publica con el perfil de Deployment y su lógica pasa las pruebas. **No está desplegado ni probado contra el servicio real de UGS**, y **las pantallas `DuelHub`/`DuelCombat` todavía no lo usan** (siguen jugando contra el bot local).

## 8. La UI del modo online 1v1 (ya conectada)

El cliente ya usa `IDuelOnlineService` (`UgsDuelOnlineService`) para el modo **2 jugadores online**:

- **Crear / unirse:** `Elige un modo` → tarjeta *2 jugadores online* → `OnlineLobbyScreenController`. "Crear sala" llama a `CreateInviteDuelAsync` y muestra el código de 6 caracteres (con botón de copiar); "Unirse" valida y llama a `JoinDuelAsync`. La sala de espera reacciona al push y además sondea `RefreshAsync` cada segundo.
- **Elegir:** cuando el rival entra, `RpsSeries` arranca en `OnlineTwoPlayer` y `RpsCharacterSelectScreenController` muestra la cuenta atrás del reloj del servidor. Al elegir, bloquea las tarjetas, envía `SubmitPickAsync` y espera sin revelar nada.
- **Revelar:** cuando `LastRound` trae una ronda cerrada nueva, `RpsSeries.ApplyOnlineRound` la aplica tal cual la decidió el servidor y el VS Screen la anima. Si alguien se quedó sin tiempo, el VS muestra "Sin jugada" en ese lado en vez de inventar un luchador.
- **Terminar:** la serie se cierra a 3 rondas; en online el VS solo ofrece volver al menú (un revancha necesita sala y código nuevos).
- **Degradar:** sin proyecto UGS vinculado, sin red o con el módulo sin desplegar, el lobby muestra un aviso y no bloquea la app.

> **Estado:** el módulo compila con las reglas del equipo, se publica con el perfil de Deployment y su lógica pasa las pruebas. **No está desplegado ni probado contra el servicio real de UGS**: para probar dos PCs hay que desplegar el módulo y vincular el proyecto (ver §7). El Hub asíncrono (`DuelHub`/`DuelCombat`) sigue jugando contra el bot local; este modo online es el de las salas privadas.

## 9. Límites y trabajo pendiente

- **Módulo sin desplegar ni probado con dos cuentas reales** (el código de la UI ya está conectado, ver §8).
- **Limpieza:** los duelos terminados quedan en Cloud Save (no hay TTL). Falta un *trigger* programado que borre los viejos.
- **Sin reconexión automática** al abrir la app: el código del duelo debería guardarse en el dispositivo (por ejemplo en `PlayerPrefs`).
- **Abandonar una sala privada:** salir de la pantalla de selección abandona el duelo en local; el servidor sigue abierto hasta que la serie se cierra por timeouts. Falta una intención explícita `LeaveDuel`.
- **Revancha online:** hoy exige crear otra sala (el VS solo ofrece volver al menú).
- **Ventana de "reclamar victoria":** el servidor usa 10 minutos (`DuelTimeout.Default`). El modo demo de 2 minutos que tiene el cliente en Settings no cambia al servidor; si se quiere en online, debe ser una configuración del servidor (Remote Config), nunca una decisión del cliente.
- **Límites de Cloud Code a vigilar:** 600 peticiones/min por jugador y 15 s de ejecución por función. La sala de espera sondea cada 1 s; una ronda dura ~12 s como máximo, así que un jugador no llega ni de lejos al límite.
- **Textos:** las tablas de localización ya incluyen las claves nuevas (menú `TTTXO/Setup/Create Localization Assets`); si se añaden más, hay que regenerarlas.
