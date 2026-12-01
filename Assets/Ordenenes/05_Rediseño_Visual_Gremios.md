# Especificación: Rediseño Visual Medieval (Duelo de Gremios) e Integración de Fondos y Cartas

## Contexto y Reglas del Proyecto
Lee `CLAUDE.md` antes de modificar archivos y respeta todas las restricciones:
- **Escena única y UI Toolkit:** Todo vive en `Assets/Scenes/Rps.unity` bajo un único `UIDocument` y `ScreenRouter`.
- **Estilos USS (Unity 6.3):** Realiza los cambios visuales en `Assets/UI/Styles/theme.uss` (cargado después de `main.uss`). **Prohibido** usar `gap`, `line-height` o `@keyframes` en USS; usa márgenes y `transition`. No dejes warnings de importación en consola.
- **Texto y localización:** Todo texto visible al jugador debe pasar por `UiText` (no hardcodear strings nuevos en controladores). Código, clases, métodos y logs en inglés.
- **No romper la lógica existente:** Mantén intactos `RpsSeries`, `DuelHub`, `DuelCombat`, el flujo online con código de invitación y la reproducción de animaciones en el VS Screen.

## Assets Ya Importados en el Proyecto
Los siguientes archivos ya existen en Unity (verifica su `TextureImporter` vía Editor/script si alguno está en `Sprite Mode: Multiple` para asegurarte de que cargue correctamente su `Sprite` o `Texture2D` completo sin recortes):
1. **Fondos (`Assets/Art/Sprites/Backgrounds/`):**
   - `Menu_Principal` → Pantalla de Menú Principal (`RpsMenu`).
   - `Elige_Modo` → Pantalla de Selección de Modo (`Elige un modo`) y Subpantalla de Sala Online (`Duelo online 1v1`).
   - `Elige_Luchador` → Pantalla de Selección de Personaje (`Elige a tu luchador`).
   - `Background_Rondas` → Pantalla de Enfrentamiento / VS Screen (`VS`).
2. **Sprites de Selección (`Assets/Art/Sprites/Baraja/`):**
   - `Sprite_Elegir_Guerrero`
   - `Sprite_Elegir_Maga`
   - `Sprite_Elegir_Asesino`

## Tareas a Implementar

### 1. Reemplazo Completo del Estilo Neón por Estética de Gremio Medieval (`theme.uss`)
Eliminar la paleta neón/cyberpunk actual (rejilla oscura, cian `#13e8b8`/`#00f5c4` y contenedores negros planos) y reemplazarla por una interfaz de fantasía medieval coherente con las ilustraciones de **Duelo de Gremios**:
- **Paleta de colores y superficies:**
  - Paneles y tarjetas: piedra/madera oscura semitransparente (`rgba(20, 15, 34, 0.84)`) con bordes dorados/bronce (`#c8963e` en reposo, `#ffd166` en hover/selección) para que los fondos ilustrados sigan siendo visibles y legibles.
  - Botón primario (`Jugar`, `Crear sala`): degradado/acabado esmeralda real o dorado cálido (`#1f7a5c` o `#d99b38`) con borde dorado biselado, texto con alto contraste y sombra de texto sutil (`text-shadow`).
  - Botones secundarios (`Duelos`, `Tienda`, `Ajustes`, `Unirse`, tarjetas de modo): fondo púrpura/pizarra oscuro (`rgba(28, 22, 48, 0.88)`) con marco dorado/púrpura real (`#6b4c9a` / `#c8963e`) y feedback táctil al pasar el cursor o presionar.
  - Encabezados, separadores y temporizador: líneas divisorias en tono bronce/dorado tenue (`rgba(200, 150, 62, 0.45)`) y tipografía clara en blanco marfil (`#f8f4e8`) o dorado suave (`#f5c869`).

### 2. Menú Principal (`RpsMenu`)
- Asignar `Assets/Art/Sprites/Backgrounds/Menu_Principal` como fondo a pantalla completa (`-unity-background-scale-mode: scale-and-crop`) del menú principal.
- **Ocultar el encabezado de texto redundante** (el icono de espadas, el título `"Guerrero, Maga y Asesino"` y el subtítulo `"Piedra, papel o tijeras"`), ya que la ilustración `Menu_Principal` incluye el logotipo oficial **Duelo de Gremios** y los tres personajes en la mitad superior.
- Posicionar el botón **Jugar** y la fila inferior de botones (**Duelos**, **Tienda**, **Ajustes**) en el tercio inferior de la pantalla (donde estaban diseñados originalmente), sin tapar el logotipo ni los personajes.

### 3. Pantallas `Elige un modo` y `Duelo online 1v1`
- Asignar `Assets/Art/Sprites/Backgrounds/Elige_Modo` como fondo de pantalla completa en ambas vistas.
- Estilizar las tarjetas (`Un jugador`, `2 jugadores local`, `2 jugadores online`) y el panel de código de invitación (`Crear sala` / campo `CÓDIGO` / `Unirse`) con paneles oscuros translúcidos, iconos cálidos/dorados (sin verde neón) y marcos medievales de gremio.

### 4. Pantalla `Elige a tu luchador` con Sprites de `Baraja`
- Asignar `Assets/Art/Sprites/Backgrounds/Elige_Luchador` (el cuartel con armas y estandartes) como fondo de pantalla completa.
- Reemplazar las miniaturas circulares actuales de las 3 tarjetas de selección por los sprites dedicados de `Assets/Art/Sprites/Baraja/`:
  - Tarjeta Guerrero → `Sprite_Elegir_Guerrero`
  - Tarjeta Maga → `Sprite_Elegir_Maga`
  - Tarjeta Asesino → `Sprite_Elegir_Asesino`
- Configurar `-unity-background-scale-mode: scale-to-fit` en el contenedor de retrato de cada carta para que los 3 personajes se muestren nítidos, centrados y sin recortes, con marco dorado iluminado al hacer hover o seleccionar (y compatibilidad tanto con el modo local/IA como con el temporizador de 10s del modo online).

### 5. Pantalla de Enfrentamiento / Rondas (`VS Screen`)
- Asignar `Assets/Art/Sprites/Backgrounds/Background_Rondas` (salón del gremio con fuego a la izquierda y cristales arcanos a la derecha) como fondo de pantalla completa durante las rondas de combate.
- Adaptar los contenedores de ambos combatientes (izquierda Jugador / derecha Rival), la insignia central `VS` y los textos de marcador (`Ronda X`, `Tú / IA` o `Jugador 1 / Jugador 2`, `EMPATE` / resultado) al estilo dorado/púrpura medieval, dejando el centro y los laterales despejados para que las animaciones de `Attack` y `Hurt` de los luchadores luzcan sobre el escenario del gremio.

## Criterios de Aceptación
1. Todas las pantallas (`Menu`, `Elige un modo`, `Duelo online 1v1`, `Elige a tu luchador`, `VS`) muestran sus respectivos fondos de `Assets/Art/Sprites/Backgrounds/` a pantalla completa sin deformación.
2. En `Elige a tu luchador` se renderizan exactamente `Sprite_Elegir_Guerrero`, `Sprite_Elegir_Maga` y `Sprite_Elegir_Asesino` desde `Assets/Art/Sprites/Baraja/`.
3. El menú principal no duplica el título en texto encima del logo ilustrado de `Menu_Principal` y mantiene los 4 botones accesibles en la zona inferior.
4. No quedan colores neón cian heredados en botones, bordes ni insignias `VS`.
5. Sin errores de compilación ni warnings en `theme.uss`.