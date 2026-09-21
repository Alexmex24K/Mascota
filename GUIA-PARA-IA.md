# DesktopPet — Contexto y guía de lectura para un especialista IA

> **Para quién es este documento.** Para alguien (o algo) que va a trabajar en este
> repositorio sin haberlo escrito. No repite lo que el código ya explica: los ficheros
> están comentados con densidad y en inglés, y ahí está el *qué*. Esto es el *por qué*,
> el orden en que conviene leerlo, y la lista de cosas que ya se rompieron una vez para
> que no se rompan otra.
>
> `README.md` sigue siendo la referencia funcional del pulpo y de la burbuja de música.
> Este documento lo complementa y señala al final dónde se ha quedado desfasado.

---

## 1. Qué es este proyecto

Una mascota de escritorio para Windows: un pulpo morado de pixel art que vive sobre el
escritorio, se mueve solo, reacciona al cursor, anuncia la música que suena y responde
preguntas a través de un modelo de lenguaje.

| | |
|---|---|
| **Lenguaje / runtime** | C# sobre .NET 8, TFM `net8.0-windows10.0.19041.0` |
| **UI** | Avalonia 11.1.3 (no WPF, no WinForms) |
| **Tamaño** | ~9.000 líneas de C# repartidas en ~95 ficheros |
| **Plataforma** | Solo Windows. Hay P/Invoke a `user32.dll` y WinRT (`Windows.Media.Control`) por todas partes |
| **Estado** | Funcional y en uso diario. No hay tests automatizados |

El TFM lleva versión de SDK de Windows **a propósito**: es lo que permite llamar a
`Windows.Media.Control` para leer la sesión multimedia del sistema. No lo cambies a
`net8.0-windows` a secas o la burbuja de música deja de compilar.

---

## 2. Guía de lectura

Si solo vas a leer seis ficheros, que sean estos y en este orden. Con ellos entiendes
la estructura completa; todo lo demás son hojas del árbol que puedes leer cuando te
toque tocarlas.

| # | Fichero | Por qué |
|---|---|---|
| 1 | `DesktopPet/App.axaml.cs` | **Empieza aquí siempre.** Es la raíz de composición: el contenedor de DI, qué ventanas se crean, y cómo se conectan entre sí por eventos. Leer esto es leer el índice del programa |
| 2 | `DesktopPet/Services/PetEngineService.cs` | El tick. 140 líneas que definen el orden exacto en que se actualiza todo, una vez por fotograma |
| 3 | `DesktopPet/Core/StateMachine/PetStateId.cs` | Los diez estados, cada uno con un comentario que dice cómo se entra y cómo se sale. Es el mejor resumen del comportamiento que hay en el repo |
| 4 | `DesktopPet/Core/Behaviour/BehaviourEngine.cs` | El cerebro autónomo (562 líneas, el fichero más grande). Decide qué hacer cuando nadie más manda |
| 5 | `DesktopPet/UI/MainWindow.axaml.cs` | La ventana del pulpo: el temporizador que llama al tick, el click-through por píxel, y la lógica de "irse a casa" |
| 6 | `DesktopPet/Config/settings.json` | Todo lo ajustable. Si un número te parece mágico en el código, probablemente venga de aquí |

Después, según lo que vayas a tocar:

- **Animación** → `Core/Animation/AnimationController.cs` + `Config/animations.json`
- **Dibujo del pulpo** → `UI/PetCanvas.cs`
- **Música y portadas** → `Core/Media/SystemMediaWatcher.cs`, luego `AlbumArtLookup.cs`
- **Asistente IA** → `Core/Assistant/AssistantService.cs`, luego `OpenAiCompatibleProvider.cs`
- **Cajón superior / casa** → `UI/FunctionsDrawerWindow.axaml.cs`
- **Win32** → `Services/Win32WindowInterop.cs`, `Core/Input/Win32TopEdgeGestureWatcher.cs`

---

## 3. El modelo mental

### 3.1 Todo cuelga de un único tick

`MainWindow` arranca un `DispatcherTimer` a `targetFrameRate` (30 fps) y en cada
disparo llama a `PetEngineService.Tick(dt)`. Ese método hace **siempre el mismo
recorrido y en este orden**:

```
1. Resolver los límites del monitor actual   (el pulpo vive en un monitor concreto)
2. Leer el cursor y calcular proximidad      (círculo para huir, rectángulo para esconderse)
3. Acumular el tiempo que el cursor lleva quieto
4. Física          → posición, velocidad, choque con bordes
5. Máquina de estados → ¿sigo en este estado o cambio?
6. Motor de conducta  → si nadie manda, ¿qué hago ahora?
7. Animación       → avanzar el fotograma del clip actual
8. Partículas
9. Movimiento vivo → respiración y balanceo procedurales
```

**La capa de UI no simula nada.** Llama a `Tick` y luego lee el resultado para
dibujar. Si te encuentras metiendo lógica de comportamiento en una ventana, casi
seguro va en `Core/`.

### 3.2 Tres capas deciden qué hace el pulpo, y se pisan en este orden

```
  MainWindow  ──►  "está en casa"      (congela el tick entero, gana sobre todo)
       │
  BehaviourEngine ──►  reacciones al cursor   (huir, esconderse, acorralarse, escapar)
       │                dormir por inactividad
       │                tabla ponderada       (Idle / IdleAlt / Walk)
       │
  PetStateMachine ──►  ejecuta el estado elegido y su clip
```

La distinción importante es **`RequestTransition` frente a `ForceTransition`**:

- `RequestTransition` respeta la prioridad. Un estado de prioridad baja no puede
  interrumpir a uno alto que aún no ha terminado.
- `ForceTransition` se la salta. Se usa para todo lo que *tiene* que ganar siempre:
  dormirse, despertar, huir, acorralarse, saltar/bucear para escapar, emerger, irse a
  casa, y devolver el control a la tabla cuando termina una reacción.

Ese último caso no es opcional: los estados de reacción se entran con
`Duration = double.MaxValue` para que no caduquen a mitad de una persecución, así que
**nunca satisfacen la comprobación de "el estado actual ha terminado"** y solo se puede
salir de ellos a la fuerza.

### 3.3 Siete ventanas, ninguna se oculta jamás

| Ventana | Papel |
|---|---|
| `MainWindow` | El pulpo. Pequeña, sigue al personaje por la pantalla |
| `MusicBubbleWindow` | Burbuja de "sonando ahora" |
| `FunctionsDrawerWindow` | El cajón que baja del borde superior (casa, preguntar, historial) |
| `AssistantInputWindow` | El campo donde se escribe la pregunta |
| `AssistantBubbleWindow` | La respuesta del modelo |
| `AssistantSetupWindow` | Alta de la clave de Groq |
| `AssistantHistoryWindow` | Respuestas anteriores |

Las cuatro primeras se muestran al arrancar y **se quedan abiertas toda la sesión**,
aparcadas fuera de pantalla en `(-10000, -10000)` cuando no se ven. No se usan
`Show()`/`Hide()` del sistema operativo. Esto es deliberado y está explicado en la
sección de minas.

Todas se registran como singleton en DI, se quitan de Alt+Tab y de la barra de tareas,
y por eso **el icono de la bandeja es la única forma de cerrar la aplicación**.

---

## 4. Mapa de subsistemas

```
DesktopPet/
  App.axaml.cs          ← raíz de composición: DI + cableado de ventanas por eventos
  Program.cs            ← entrada, mínimo

  Core/
    Animation/          Carga y troceado del atlas, reproducción de clips, respiración procedural
    Behaviour/          Tabla ponderada + cooldowns + todas las reacciones al cursor
    StateMachine/       Contrato de la FSM, PetContext, y States/ con los diez estados
    Physics/            Gravedad, salto, aceleración, choque con bordes
    Input/              Cursor global y el gesto de doble toque en el techo
    Media/              Sesión multimedia del sistema + búsqueda de portadas en internet
    Assistant/          Proveedores IA, claves, historial de conversación, enlaces
    Configuration/      POCOs y cargador de los tres JSON
    Particles/ Audio/   Infraestructura genérica, hoy sin usar
    Rendering/          Constantes compartidas

  Services/             PetEngineService (el tick), límites de pantalla, interop Win32
  UI/                   Las siete ventanas y sus lienzos de dibujo
  Config/               settings.json, behaviour.json, animations.json, ai-keys.json
  Assets/Sprites/       Atlas del pulpo, marco de la burbuja, iconos
```

### Dos subsistemas que merecen aviso

**`Core/Media` — portadas de álbum.** Cuando el reproductor no da carátula, se consulta
Deezer y, si falla, iTunes. Lleva cortacircuitos (3 fallos en 60 s abren el circuito),
caché positiva y negativa, y una puerta de coincidencia para no mostrar el disco
equivocado. También detecta y rechaza el icono del navegador cuando Windows lo
entrega haciéndolo pasar por carátula. Nada de esto es opcional: cada pieza está ahí
porque su ausencia produjo un fallo concreto.

**`Core/Assistant` — el asistente.** Una sola clase (`OpenAiCompatibleProvider`) sirve a
todos los proveedores, porque todos hablan el protocolo con forma de OpenAI; la lista y
el orden de respaldo salen de `settings.json`, no de subclases. Hoy solo hay Groq
configurado. La clave nunca se escribe en un log, y se valida con una petición real
antes de guardarla.

---

## 5. Invariantes que no debes romper

1. **La lógica de simulación vive en `Core/`, nunca en `UI/`.** Las ventanas llaman al
   tick y dibujan el resultado.
2. **Los valores ajustables van a `Config/*.json`, no al código.** Si necesitas un número
   nuevo, añádelo a `PetSettings.cs` con su comentario y a los *dos* `settings.json`
   (ver §7).
3. **Todo estado nuevo necesita su `IPetState` registrado en DI.** `PetStateMachine`
   hace `_states[id]`; un `PetStateId` sin implementación registrada revienta con
   `KeyNotFoundException` en tiempo de ejecución, no de compilación.
4. **P/Invoke se declara con `[LibraryImport]` en una `sealed partial class`**, no con
   el `[DllImport]` clásico. Es la convención en todo el repo.
5. **`ai-keys.json` no se sube nunca.** Está en `.gitignore` sin barra inicial para que
   coincida a cualquier profundidad. Tampoco `conversation.json` ni `/Installer/`.
6. **Los estados ambientales no limpian `DesiredVelocityX`.** Si tu estado deja
   velocidad puesta al salir, el siguiente la hereda. Ponla a cero explícitamente.

---

## 6. Minas terrestres

Cada una de estas costó una sesión de depuración. Están ordenadas por lo caro que sale
tropezar con ellas.

### 6.1 Nunca ocultes una ventana con `Hide()`

Las ventanas se aparcan fuera de pantalla y se anima su posición o su escala. Llamar a
`Hide()` **desde el propio `Opened` de una ventana la deja invisible para siempre** en
este backend de Avalonia — no vuelve con ningún `Show()` posterior. Hay una cicatriz
documentada en `MusicBubbleWindow.OnOpened`. El patrón establecido es: abrir todo al
arrancar, mover a `(-10000, -10000)` lo que no se vea, y volver a colocarlo cuando toque.

### 6.2 El hook de ratón global necesita su propio hilo

`Win32TopEdgeGestureWatcher` instala un `WH_MOUSE_LL`. Ese hook **no puede vivir en el
hilo de UI de Avalonia**: si el hilo tarda más de `LowLevelHooksTimeout` (300 ms por
defecto) en responder, Windows deja de entregarle eventos **en silencio y para siempre**.
No hay error, no hay excepción, el gesto simplemente deja de funcionar al rato.

Por eso el watcher levanta su propio hilo con su propio bombeo de mensajes. Sus eventos
llegan en ese hilo, así que en `App.axaml.cs` se reenvían con `Dispatcher.UIThread.Post`.

### 6.3 Para probar el gesto, `SetCursorPos` no sirve

`SetCursorPos` mueve el cursor pero **no genera eventos que un `WH_MOUSE_LL` pueda ver**.
`GetCursorPos` confirma la posición nueva mientras el hook no recibe nada. Una batería
de pruebas basada en `SetCursorPos` dio un falso negativo total y mandó la investigación
detrás de un bug inexistente. Usa `SendInput`.

### 6.4 `SendInput` y el tamaño de `INPUT`

En x64 `MOUSEINPUT` se alinea a 8 bytes porque contiene un `IntPtr`, así que
`struct INPUT { uint type; MOUSEINPUT mi; }` ya marshalea a los **40 bytes** que
`SendInput` exige. Añadirle relleno a mano lo sube a 48 y **`SendInput` rechaza todas
las llamadas sin error visible**: el cursor no se mueve y parece que la función está rota.

Comprueba siempre el valor de retorno (`!= 1` es rechazo) e imprime
`Marshal.SizeOf(typeof(INPUT))` antes de fiarte de una prueba.

### 6.5 El gesto del techo es un interruptor

Dos toques **alternan** el cajón. Nunca asumas que dos toques lo abren: si quedó abierto
de una prueba anterior, lo cierran, y todos los clics siguientes caen en el escritorio.
Eso produjo dos "bugs" fantasma. Lee primero el rectángulo de la ventana
`DesktopPet Functions` (`top >= 0` significa abierto).

### 6.6 Llamadas asíncronas reentrantes y el cortacircuitos

Las fuentes multimedia disparan `MediaPropertiesChanged` varias veces por canción.
Cuando cada notificación arrancaba su propia búsqueda de portada, las búsquedas
competían por las mismas conexiones frías, todas agotaban su plazo, y el cortacircuitos
lo interpretaba como red caída y apagaba las carátulas cinco minutos. La defensa es
`_inFlightKey`, que reclama la canción antes del primer `await`. Si añades trabajo
asíncrono ahí, respeta ese guardia.

### 6.7 Los sprites no son recursos de Avalonia

`Source="/Assets/..."` en XAML revienta en tiempo de ejecución: los sprites se copian
como ficheros junto al ejecutable, no se empotran. Cárgalos desde
`AppContext.BaseDirectory`.

### 6.8 Colisiones de nombres con `Window`

Una propiedad tuya llamada `Margin`, `Width` o un método `Close` oculta al miembro base
y produce comportamientos desconcertantes. En este repo se renombraron a `Inset`,
`BubbleWidth` y `Collapse`. Elige nombres que no choquen.

### 6.9 `animations.json` admite comentarios

Los tres JSON se cargan con comentarios permitidos, y `animations.json` los usa para
documentar de qué fila del sprite sale cada clip. No lo "limpies" pasándolo por un
serializador estricto.

---

## 7. Configuración

Todo lo ajustable es datos. Hay **dos copias de cada fichero de configuración** y esto
es una trampa habitual:

| Ruta | Qué es |
|---|---|
| `DesktopPet/Config/*.json` | **La fuente.** Es la que está en git y la que se edita |
| `Config/*.json` (en la raíz) | La copia desplegada junto al `.exe` portable. La sobreescribe cada publicación |

Si cambias un ajuste, cámbialo en `DesktopPet/Config/`. La copia de la raíz se regenera
al publicar — **excepto `ai-keys.json`, que se salta a propósito** para no borrar la
clave del usuario.

- **`settings.json`** — velocidades, física, `fleeDistance`, `inactivitySleepSeconds`,
  `debugMode`, y los bloques `musicBubble`, `house` y `assistant`.
- **`behaviour.json`** — la tabla ponderada. Cada fila tiene `weight`, `cooldownSeconds`
  y un rango de duración. Añadir una fila no requiere tocar código **siempre que el
  `name` tenga su correspondencia en `BehaviourEngine.NameToState`**. Dormir no está en
  la tabla a propósito: solo se entra por el temporizador de inactividad.
- **`animations.json`** — la rejilla del atlas y cada clip: fila, número de fotogramas,
  fps, si repite, prioridad y `bottomPadding` (el margen transparente bajo los pies, sin
  el cual el personaje flota sobre el suelo).

`"debugMode": true` hace dos cosas: dibuja un recuadro de diagnóstico sobre la pantalla
y **sube el nivel de log a Debug**. Casi toda la información útil de este proyecto está
en trazas de nivel Debug, así que para diagnosticar algo casi siempre hay que activarlo.
Los logs van a `Logs/` junto al ejecutable (Serilog, diarios, 7 días).

---

## 8. Compilar, ejecutar, publicar

```bash
# Compilar
dotnet build DesktopPet.sln -c Debug

# Ejecutar desde el código
dotnet run --project DesktopPet -c Debug
```

Avisos `AVLN3001` sobre constructores públicos: son **normales y esperados**. Todas las
ventanas se construyen por DI, no por el cargador de XAML en tiempo de ejecución.

### Publicar el ejecutable portable de la raíz

El `.exe` de la raíz del repositorio es lo que el usuario ejecuta de verdad. Se
regenera así:

```bash
dotnet publish DesktopPet/DesktopPet.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -o PublishRootRefresh
```

y después se copia el contenido de `PublishRootRefresh/` a la raíz **saltándose
`ai-keys.json`**, y se borra la carpeta temporal. Copiar esa clave encima destruiría la
del usuario.

La versión vive en `DesktopPet.csproj` (`Version`, `AssemblyVersion`, `FileVersion`) y
es lo que Windows enseña en las propiedades del fichero. **Si subes la versión, vuelve a
publicar**, o la etiqueta de git dirá una cosa y el binario otra.

---

## 9. Cómo se prueba esto

No hay tests automatizados y montarlos tiene un problema de fondo: casi todo lo
interesante de este programa es su comportamiento en pantalla frente al cursor real y a
ventanas siempre visibles. Lo que sí funciona, y es el método que ha ido encontrando
los fallos de verdad:

1. **Activar `debugMode`** y leer `Logs/`. Las trazas están escritas para ser
   diagnósticas; casi siempre dicen exactamente qué decidió el programa y por qué.
2. **Conducir la interfaz con `SendInput`** desde PowerShell, respetando §6.3 y §6.4.
   La ranura central del cajón coincide con el centro horizontal de la pantalla, lo que
   da un punto de clic fácil de calcular.
3. **Medir por la posición real de las ventanas**, no por lo que parezca. `FindWindow`
   por título más `GetWindowRect` dice si una burbuja está visible (dentro de la
   pantalla) u oculta (en `-10000`), y permite comprobar cosas como "no se movió durante
   diecinueve segundos" con números en vez de impresiones.

Títulos de ventana útiles para `FindWindow`: `DesktopPet`, `DesktopPet Answer`,
`DesktopPet Functions`, `DesktopPet Ask`, `DesktopPet Now Playing`.

Una advertencia de método: varias conclusiones equivocadas en la historia de este
proyecto vinieron de medir lo que no era. Si una medición contradice a otra, resuelve la
contradicción antes de seguir; no elijas la que te conviene.

---

## 10. Dónde está desfasado el README

`README.md` es excelente para el pulpo y la burbuja de música, pero es anterior a media
aplicación. No te fíes de él en estos puntos:

- **No menciona** el cajón de funciones, la casa, el asistente IA, la búsqueda de
  portadas en internet ni el gesto del techo. Todo eso llegó después.
- **Dice que hay 8 estados**; hay **10** (faltan `Hiding` y `GoingHome`).
- **Habla de `hideDistance`** como ajuste de `settings.json`. Ya no existe: esconderse
  usa un **rectángulo fijo** del tamaño del sprite Idle, calculado una vez al arrancar,
  para que la caja no cambie de forma mientras el personaje se hunde. Solo huir conserva
  su radio circular.
- **Su tabla de filas del atlas ya no coincide** con `animations.json`. El atlas se
  rehízo. `animations.json` manda.
- Dice que el salto está sin usar; hoy lo usa el escape desde una esquina.

---

## 11. Deuda conocida y huecos

- **Sin tests.** Ver §9.
- **`Core/Particles` y `Core/Audio` están cableados pero no los usa nadie.** Son
  infraestructura genérica que se dejó a propósito para un uso futuro, no código muerto
  por descuido.
- **El pulpo no cruza entre monitores** a mitad de paso; vive en el monitor que lo
  contiene.
- **Dos burbujas pueden solaparse.** La de música y la del asistente se anclan las dos
  sobre la cabeza del pulpo y comparten el mismo indicador de "quieto para la burbuja".
  Si coinciden, se dibujan una encima de otra y la primera en terminar reanuda el
  movimiento. No es frecuente y no rompe nada, pero está sin resolver.
- **Un modelo sin acceso a la web cita URLs de memoria.** El asistente pide
  expresamente que no se inventen direcciones y enseña el dominio antes de abrirlo, pero
  un enlace citado puede llevar a un 404. Los enlaces de búsqueda, que se construyen
  localmente, no tienen ese problema.

---

## 12. Convenciones de trabajo

- **Los comentarios explican el porqué, no el qué.** El repositorio está escrito con la
  idea de que dentro de seis meses nadie recuerde por qué una constante vale 7 y no 1.
  Si arreglas algo sutil, deja escrito qué se rompía antes.
- **Los mensajes de commit son explicativos**, en inglés, con el problema, la decisión y
  cómo se verificó. Mira `git log` para el tono.
- **Nada de secretos en git.** Antes de comitear, mira el diff.
- **Verifica antes de afirmar.** La regla de oro de este proyecto: si dices que algo
  funciona, que sea porque lo has medido, no porque debería.
