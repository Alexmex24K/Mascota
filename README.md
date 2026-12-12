# DesktopPet — Purple Octopus Desktop Companion

[![CI](https://github.com/Alexmex24K/Mascota/actions/workflows/ci.yml/badge.svg)](https://github.com/Alexmex24K/Mascota/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet)
![Avalonia UI 11](https://img.shields.io/badge/Avalonia%20UI-11.1-8B44AC)
![Tests](https://img.shields.io/badge/Tests-82%20xUnit-2ea44f)

```mermaid
flowchart LR
    UI["Avalonia UI 11 Overlay<br/>(Multi-Monitor + Pixel-Art)"] --> BE["Behaviour Engine<br/>(Physics + States + Sprites)"]
    UI --> AS["Assistant Service<br/>(SSE Streaming + Screen Vision)"]
    AS --> LLM["Gemini / OpenRouter APIs"]
    AS --> AG["Windows Desktop Agent<br/>(22 Tools · 3 Security Tiers)"]
    AG --> WIN["Win32 / Core Audio / SMTC / App Paths"]
```


A living, autonomous desktop pet for Windows built with **C# / .NET 8** and
**Avalonia UI 11**. A small purple octopus roams your screen: it idles (in
either of two resting poses, alternated at random), moves, and sleeps —
all driven by a weighted, cooldown-gated autonomous behaviour engine rather
than a single looping animation. It always notices you: get within
`fleeDistance` and it takes off in the opposite direction, live-adjusting
course if you keep moving; get closer still — inside the fixed hide box,
basically touching it — and it gives up running and hides, sinking into
the water instead, occasionally swapping in a "still watching" peek pose
the longer the cursor sits still on top of it. Back off, and it plays a
brief emerging-from-the-water animation before resuming normal behaviour.
It also reacts to clicks and dozes off after two minutes of mouse inactivity
(the value shipped in `settings.json`), waking the instant you move the mouse
again.

## Sprite credit

The runtime atlas (`DesktopPet/Assets/Sprites/octopus_atlas.png`) is built
entirely from **"Octopus Sprite Sheet.png"** (Elthen, itch.io), 7 rows of
32×32 frames — every clip is sliced from that one file.

`DesktopPet/Config/animations.json` is the source of truth for which row and
column range each clip is sliced from, how many frames it has and how fast it
plays — the atlas was rebuilt since this README was written, and the table that
used to sit here no longer matched. Read the JSON; it carries a comment per
clip explaining the choice.

`docs/assets/concept-sheet.png` was the very first concept sheet this project
started from; none of its pixels are used anywhere in the shipped app.

## Credits and licensing

The octopus art is **Elthen's 2D Pixel Art Octopus Sprites**:

- https://elthen.itch.io/2d-pixel-art-octopus-sprites
- https://www.patreon.com/posts/27430241

It is used here under Elthen's Common Sense License 1.0, which permits using
the art inside an application but not redistributing the asset itself, edited
or not. **The original sheet is therefore not included in this repository** —
only the processed runtime atlas the app loads. If you are building from a
clone and need the source sheet (to re-slice the atlas, say), download it from
the links above.

## Requirements

- Windows 10 or 11
- Visual Studio 2022 (17.8+) with the **.NET desktop development** workload,
  or the .NET 8 SDK + any editor
- .NET 8 SDK (`dotnet --version` → 8.x). The repo also builds fine from a
  9.x SDK targeting `net8.0-windows10.0.19041.0`.
- The project targets `net8.0-windows10.0.19041.0` (a Windows-SDK-versioned
  TFM, not the plain `net8.0-windows`) specifically so it can call the
  `Windows.Media.Control` WinRT API for the now-playing bubble below. This
  needs no extra install — the reference assemblies restore from NuGet like
  any other package — and doesn't change what OS the built exe requires.

## Build & Run

**Visual Studio 2022**
1. Open `DesktopPet.sln`.
2. Set the startup project to `DesktopPet` (it's the only project).
3. Press F5 (Debug) or Ctrl+F5 (Run without debugging).

**CLI**
```
dotnet restore DesktopPet.sln
dotnet build DesktopPet.sln -c Release
dotnet run --project DesktopPet -c Release
```

No manual asset setup is required — the sprite atlas and every `Config/*.json`
file are copied to the output directory automatically on build.

To quit, **right-click the pet** and choose **Exit**.

## What it does

- Transparent, borderless, always-on-top, per-pixel-alpha window with no
  taskbar entry. The window is small (`windowSize` in `settings.json`) and
  continuously repositions itself to follow the pet, rather than covering
  the whole screen. It re-asserts topmost ordering every tick (some
  full-screen apps or other always-on-top utilities can otherwise knock it
  out of the topmost band), and the only way to close it is the right-click
  **Exit** menu — Alt+F4, a stray WM_CLOSE, or Explorer restarting can't.
- **Per-pixel click-through**: the window only intercepts the mouse over an
  actually-opaque pixel of the current sprite frame (not just its bounding
  box), so you can click things immediately next to the pet without the
  window swallowing the click. Everywhere else, clicks fall through via a
  runtime `WS_EX_TRANSPARENT` toggle.
- A finite state machine with 10 states (Idle, IdleAlt, Walking, Cornered,
  Jumping, Diving, Emerging, Hiding, Sleeping, GoingHome), priority-ranked
  so, e.g., a click-triggered IdleAlt reaction breaks through Idle but never
  cuts off an in-progress Walk, and Sleeping (highest priority) always wins.
- An autonomous behaviour engine that rolls a weighted table
  (`Config/behaviour.json`) every time the current action naturally
  finishes, with per-behaviour cooldowns so nothing repeats back-to-back —
  this only runs while the cursor is outside `fleeDistance`; proximity always
  takes priority over it. `Idle` and `IdleAlt` are two separate weighted
  entries so resting varies between the two poses instead of holding one.
- **Two-tier proximity reaction, deliberately tight-range** (not "anywhere on
  screen" — only once the cursor is genuinely nearby). The outer tier is a
  radius from `settings.json`; the inner one is not configurable: hiding uses
  a fixed **rectangle** the size of the Idle sprite, computed once at startup
  in `PetEngineService`, so the box keeps its shape while the character sinks
  and shrinks. There is no `hideDistance` setting any more:
  - Inside **`fleeDistance`** (default 90px): the pet is forced into Walking,
    heading away from the cursor. Its facing is re-aimed from the cursor's
    live position every single tick, so it keeps fleeing FROM you even as
    you change direction mid-chase, rather than committing to wherever you
    were when it first noticed you. The instant the cursor backs back out of
    range, control is force-handed to whatever the behaviour table picks
    next — fleeing is entered with an unbounded duration so it never times
    out mid-chase, so handing back has to bypass the normal priority gate too,
    or a lower-priority pick (Idle/IdleAlt) would be silently blocked forever.
  - Inside the **hide box** — the cursor is basically on top of it — the pet
    gives up fleeing, freezes in place, and is forced into the `Hiding` state,
    which plays the `Submerge` clip once as an ordinary timed animation and
    then holds its last, fully-submerged frame for as long as the cursor stays
    inside the box. The descent is driven by the clip's own frame rate, not by
    how close the cursor is: it goes under at the same pace whether you stop at
    the edge of the box or land on top of it. If the cursor then sits still for
    a couple of seconds while it's still hiding, the drawn sprite occasionally
    swaps to `HidePeek` — never blended with the held frame, always one or the
    other — just an ambient variation so a long hide doesn't sit on one frame
    the whole time. The instant the cursor leaves the hide box, the behaviour
    engine forces `Emerging`, which plays `Emerge` once before normal behaviour
    resumes. Fully hidden isn't clickable — there's nothing left to click.
- **Cornered against a screen edge, fleeing has an escape valve.** If
  fleeing would run the pet straight into a wall it's already touching, it
  stops instead, faces the cursor, and waits (`Cornered`) rather than
  vibrating uselessly against the edge. From there:
  - If the cursor backs out of `fleeDistance`, it's handed back to normal
    behaviour, same as any other flee-ending.
  - If the cursor instead closes in to the hide box — there's nowhere
    left to retreat — it commits to one of two escape maneuvers, chosen at
    random: `Jumping` (a real jump-physics arc, using the gravity/jump
    system, past the cursor and back into open space) or `Diving` (a
    horizontal dash past the cursor while hard-switched to the submerged
    sprite, exactly like the passive hide, not clickable either) followed
    by an `Emerging` playthrough once it's past. Either way it lands facing
    away from the wall, free to resume normal behaviour.
- **Sleeps when you step away**: after `inactivitySleepSeconds` of the real
  mouse cursor not moving at all, the pet
  force-transitions to Sleeping — bypassing the normal priority gate,
  since "you're away" should always win — and wakes up, just as forcibly,
  the instant the cursor moves again. Two numbers are in play here: the
  fallback baked into `PetSettings.InactivitySleepSeconds` is **300** (5
  minutes), used only if the key is missing, while the `settings.json` that
  actually ships sets it to **120** (2 minutes). What you get out of the box
  is two minutes.
- Lightweight physics: walking acceleration/deceleration and screen-edge
  bounce, resolved per-monitor (via Avalonia's `Screens` API), so the pet
  stays within whichever monitor it's currently on. The gravity/jump system
  in `Core/Physics` powers the `Jumping` escape above; it sat fully wired
  up but unused by any state for most of this project's history.
- Procedural "still alive" motion — a subtle breathing scale pulse and body
  sway — layered on top of the discrete sprite animations during Idle and
  IdleAlt, so a held frame never reads as a static image.
- Pixel-art-correct rendering: the canvas forces nearest-neighbor bitmap
  scaling, so the sprite's magnified pixels stay crisp instead of blurring.
- **"Now playing" bubble**: whenever the OS reports a new track on the
  system media session (Spotify, a browser tab, Windows Media Player —
  anything wired into the standard `Windows.Media.Control` transport
  controls, the same source the volume flyout's media controls use), a
  pixel-art speech bubble grows up out of the pet's head showing the album
  art, track title, artist and album, holds for `musicBubble.holdSeconds`
  (default 10s), then shrinks back down into the pet. It's a second,
  independent always-on-top window — not part of the pet's own small
  follower window. Only the bubble's own frame
  (`Assets/Sprites/music_bubble.png`) is pixel art with nearest-neighbor
  scaling; the album art (`musicBubble.artSize`, default 64px) is drawn at
  the source thumbnail's own resolution with smooth scaling instead of
  being pixelated, since degrading a photo doesn't read as "pixel art,"
  just lower quality. Only the **width** is content-driven
  (`MusicBubbleCanvas.ComputeBubbleWidth`): it grows to whatever the longest
  of the three fields (title, album, artist) needs to fit on one single,
  never-wrapped line, floored at `musicBubble.width` so short metadata still
  gets a reasonably sized bubble — with no ceiling, so a long title always
  gets the room it needs instead of wrapping or being cut off. **Height** is
  deliberately *not* content-driven: it's just whichever is taller, the
  album art or the (at most) three fixed-height text lines
  (`MeasureContentHeight`), so the bubble only ever grows sideways as
  metadata gets longer, never taller — the three fields are always shown as
  title / album / artist, each on its own single line, never wrapped or
  reordered.
  The corner radius, tail size, and content margins
  (`ContentMargin`/`ArtTextGap`/`LineGap` in `MusicBubbleCanvas`) are all
  kept small and tight on purpose — an earlier, larger-radius/larger-margin
  version scaled its corner+tail chrome up along with the window width and
  ended up spending more of the bubble's height on structural padding than
  on the actual content.
  The frame itself is drawn as four bands (`MusicBubbleCanvas.DrawFrame`): a
  top band, a bottom-body band (the bottom corners, no tail), and a tail
  band, all scaled by the exact same factor in X and Y — derived from the
  window's own width — plus a plain, featureless middle band that's the
  only part stretched to absorb the variable height. The tail is its own
  band, separate from the bottom corners, specifically so it can be drawn
  at a horizontal offset (see below) instead of always sitting dead center.
  Every band boundary is snapped to a whole destination pixel, and each
  band's edge is computed from its already-snapped neighbor rather than
  independently from the window's height — two adjacent `DrawImage` calls
  with fractional, independently-rounded Y coordinates get edge-antialiased
  slightly differently by the renderer, which was showing up as a thin
  seam line exactly where the bottom-corner band met the tail band; a bug
  introduced when the tail was first split into its own band, not present
  in the original single-slice bottom band.
  Scaling the corners non-uniformly (stretched to fit
  whatever height the text needed, unstretched only vertically) was an
  earlier bug: it turned each square pixel of the corner's rounded-corner
  notch into a flattened rectangle. The corners themselves are a genuine
  pixelated quarter-circle (`BuildBubbleFrame`'s `RoundCorner`, generated
  once into the PNG, not drawn at runtime), applied identically to all four
  corners for exact symmetry. The frame has no outline around the whole
  shape (an earlier dark-purple border read as too heavy) — instead it's a
  flat fill with a 16-bit-style pixel-art emboss: a 1px lighter highlight
  along the top/left edge and a 1px darker shadow along the bottom/right
  edge, both stopping short of the curve, reading as a solid beveled panel
  rather than a flat single-tone rectangle. The bottom shadow line skips the
  span where the tail attaches (`BuildBubbleFrame`'s `tailHalfWidth` check)
  — drawing it straight across like the right-edge shadow put a dark line
  directly over the body/tail seam, which read as a hard break instead of
  the tail growing out of the body; leaving that span unshadowed lets the
  two fills meet directly, with nothing drawn between them. Detection is event-driven
  (`CurrentSessionChanged`/`MediaPropertiesChanged`), not polled, and only
  fires once per genuinely new title+artist — pause, resume, and seeking
  don't retrigger it (though see below for the one deliberate exception).
  If no app currently exposes a media session, the bubble simply never
  appears; nothing else about the pet depends on it. Set
  `musicBubble.enabled` to `false` in `settings.json` to turn it off
  entirely.
  `MusicBubbleWindow.Reposition` centers the bubble horizontally over the
  pet but clamps its X position to the current monitor's working area, so
  the box (and the text/art inside it) never runs off-screen when the pet
  is near a side wall. Clamping the window would normally leave the tail
  pointing at empty air instead of the pet — it fixes that by handing the
  gap between the window's clamped center and the pet's real X to
  `MusicBubbleCanvas.TailOffsetX`, which shifts just the tail band inside
  the bubble (clamped in turn so it can't slide over a corner) so the tail
  still visually emerges from the pet even when the pet is tucked in a
  corner and the box itself can't move any further that way.
- **The pet holds still while the bubble is up.** The instant it starts
  emerging, `IBehaviourEngine.PauseForBubble` freezes the pet in its
  resting pose facing whichever way it already happened to be facing —
  Idle, forced with an unbounded duration the same way Sleeping is, so the
  weighted table can't quietly reclaim it mid-bubble. The instant the
  bubble finishes retracting, `ResumeFromBubble` picks back up: if it was
  walking, it keeps walking the same direction; otherwise it just goes
  back to being autonomously idle. This only ever engages from the
  ordinary Idle/IdleAlt/Walking states — a bubble popping up never
  interrupts sleep, an escape maneuver, or an active flee/hide reaction,
  and if one of those takes over while the bubble happened to be up,
  `ResumeFromBubble` notices control has already moved on and leaves it
  alone rather than yanking it back.
- **Guards against showing the wrong artwork.** Two real failure modes,
  both most visible with browser tabs: (1) a page sometimes registers its
  media session (title, artist) before its own script has populated the
  artwork, so the very first properties-changed event has no thumbnail yet
  — the watcher tracks whether the *currently shown* track already got a
  real thumbnail, and if a later event for the same title+artist arrives
  with one where it previously had none, it updates the bubble instead of
  silently discarding it (title+artist alone no longer fully dedupes).
  (2) when a page hasn't set proper Media Session artwork at all, Windows
  can hand back the browser's own generic app icon as a fallback
  "thumbnail" instead of leaving it empty — since real cover art from every
  streaming source is always well over favicon-sized,
  `SystemMediaWatcher` rejects any decoded thumbnail smaller than
  `MinRealArtworkPixels` (100px) in either dimension and shows no art
  rather than a wrong logo. Both paths log at Debug level
  (`Media properties changed`, `Accepted/Rejected media thumbnail`) so a
  recurrence is easy to diagnose from `Logs/` with `debugMode` on.

## Not covered here

This README predates roughly half the application. The four features below are
real and shipping.

**The top drawer and the ceiling gesture.** Tapping the very top edge of the
screen twice pulls down a small drawer (`FunctionsDrawerWindow`) with the
pet's extra functions. The gesture is watched by a low-level Win32 mouse hook
living on its own thread; note it *toggles*, so two taps on an already-open
drawer close it.

**"Going home".** One of the drawer's buttons sends the pet home for a preset
number of minutes (`house.presetMinutes` in `settings.json`, 30 or 120). While
it is home the whole tick is frozen — this is the one thing that overrides
every other layer, including proximity reactions. `GoingHome` is the tenth FSM
state.

**The AI assistant.** The drawer also opens an input box where you can ask a
question; the answer comes back in a second bubble over the pet's head, with a
history window for previous ones. It talks to Groq
(`assistant.providers` in `settings.json`), and the API key lives in
`Config/ai-keys.json`, which is never committed and never published — copy
`ai-keys.example.json` and fill it in, or set the `{NAME}_API_KEY`
environment variable. **The environment variable wins**: `ApiKeyStore.For`
reads `{NAME}_API_KEY` (so `GROQ_API_KEY` for the Groq entry) first and only
falls back to the file, so an exported variable silently overrides whatever
`ai-keys.json` holds.

**Album art from the internet.** When the media session gives no artwork, the
now-playing bubble looks the cover up on Deezer and falls back to iTunes,
behind a circuit breaker, positive and negative caches and a match gate so it
cannot show the wrong record.

## Project layout

```
DesktopPet/
  Core/
    Animation/      Sprite atlas loading/slicing, clip playback, cross-fade blending, procedural breathing/sway
    Behaviour/       Weighted decision table + cooldown tracking (the autonomous AI)
    Physics/         Gravity, jump impulse, walking acceleration, ground/wall collision (jump currently unused)
    StateMachine/    The FSM contract + PetContext, and States/ for each of the 10 concrete states
    Input/           Global (system-wide) mouse cursor tracking
    Particles/       Sparkle/glow particle pool (currently unused — no state emits particles right now)
    Audio/           IAudioService seam (no sounds shipped yet)
    Media/           System media session watching (Windows.Media.Control) and track info
    Configuration/   POCOs + loader for the three JSON config documents
    Rendering/       Shared layout constants
  Services/          PetEngineService (the per-tick orchestrator), screen-bounds resolution, Win32 click-through interop
  UI/                MainWindow + PetCanvas (the pet's own window/drawing), MusicBubbleWindow + MusicBubbleCanvas (the now-playing bubble's window/drawing)
  Config/            animations.json, behaviour.json, settings.json — every tunable lives here, not in code
  Assets/Sprites/    The processed, transparent runtime atlas, plus the pixel-art music bubble frame
```

## Configuration

Every tunable value is data, not code:

- **`Config/settings.json`** — movement speed/acceleration, sprite scale,
  window size, `groundOffset` (fine-tune vertical distance from the
  taskbar), target frame rate, `fleeDistance` (the flee radius — there is no
  `hideDistance` setting, see the hide box above), `proximityAnchorLift`
  (how far above the feet proximity is measured from, so brushing near the
  body counts, not just the very bottom/tentacles), `inactivitySleepSeconds`,
  breathing/sway amplitude,
  `debugMode`, and a `musicBubble` block (`enabled`, `emergeSeconds`,
  `holdSeconds`, `retractSeconds`, `anchorHeightAboveGround`, `artSize`,
  `width`) for the now-playing bubble.
- **`Config/behaviour.json`** — the weighted probability table. Each entry
  has a `weight`, a `cooldownSeconds` (so it can't be picked again too
  soon), and a `minDurationSeconds`/`maxDurationSeconds` range. Add a new
  row here — no code changes needed — as long as the `name` also has a
  mapping in `BehaviourEngine.NameToState`. Sleeping is deliberately absent
  from this table — it's only ever entered via the inactivity timer, never
  picked at random.
- **`Config/animations.json`** — the sprite atlas grid (frame size,
  columns/rows) and every animation clip: which row/column range it
  occupies, its FPS, whether it loops, and its priority. Every clip also has
  a `bottomPadding`: the transparent margin (in source pixels) between the
  character's actual feet and its frame's bottom edge — without it, the
  character would appear to float above the ground/shadow by however much
  empty space the sheet happens to leave below it. A clip can additionally
  override `frameWidth`/`frameHeight`/`offsetY`/`renderScale` if it ever
  needs to pull from a differently-sized sheet again in the future; nothing
  currently uses that, since the whole atlas is one uniform 32×32 grid now.

Set `"debugMode": true` in `settings.json` to show an on-screen overlay
with the current state, active clip, position and particle count, and to
raise the log verbosity to Debug. Logs are written to `Logs/` next to the
executable (Serilog, rolling daily, 7-day retention).

## Notable design decisions

- **Two systems gate animation switching.** The state machine gates which
  *state* may interrupt another, by priority. Once a transition is
  approved, the state's `Enter()` calls `IAnimationController.PlayAuthoritative`,
  which always takes effect immediately — it does not re-apply a second,
  independent priority check. (`IAnimationController.Play` still exists
  with priority/queueing behaviour for ad-hoc/cosmetic requests; it's just
  not what the FSM uses to drive its own state clips, since a looping clip
  would otherwise never "finish" and release a queued lower-priority
  request.)
- **Ground/walls are resolved per-monitor**, not per-virtual-desktop: the
  pet bounces within whichever single monitor currently contains it. It
  does not currently walk across a monitor boundary mid-stride.
- **Walking is direction-agnostic art.** There's a single `Walk` clip;
  `PetCanvas` mirrors it horizontally based on facing direction, so a
  screen-edge bounce turns the pet around without swapping clips.
- **Two ways to force a transition.** `PetStateMachine.RequestTransition`
  respects the priority gate (a lower-priority state can't interrupt a
  higher one that hasn't finished). `ForceTransition` bypasses it entirely,
  for every edge that must always win regardless of whatever state is
  active: sleeping on inactivity, waking on mouse movement, fleeing the
  instant the cursor enters `fleeDistance`, cornering against a screen
  edge, jumping/diving out of a corner, playing `Emerging` the instant the
  cursor backs out of the hide box (or once a dive lands), and handing
  control back to the behaviour table once any reaction ends — that last
  one has to be forced too, since the fleeing `Walking` state is itself
  entered with an unbounded duration and never satisfies
  `RequestTransition`'s "current state finished" check on its own.
- **`SpriteAtlas` keeps a decoded pixel buffer** (via `Bitmap.CopyPixels`)
  purely so `PetCanvas.HitTestSprite` can check real alpha at the exact
  source pixel under the cursor — accounting for the facing-direction
  mirror — instead of testing against the sprite's whole (partially
  transparent) frame rectangle.
- **Hiding is a state, but it took three tries to get there.** It is now
  `Hiding` (priority 65), entered by a forced transition, playing `Submerge`
  as a timed clip and then holding its last frame with an unbounded duration,
  so only another forced transition ends it. Two earlier iterations did not
  work: one reused a discrete `Sitting` transition, which fought the priority
  gate (Sitting couldn't preempt an in-progress Walk) and couldn't react
  mid-reaction if the cursor kept moving; another skipped the state machine
  entirely and had `PetCanvas` cross-fade the submerge frame's opacity in
  proportion to live cursor distance, which read as the pet fading out rather
  than a clear pose change. What survived from those attempts is the rule that
  the submerged sprite is never blended with the normal one — it is always one
  or the other — and that entering has to be forced rather than requested.
- **A prior iteration** had 10 states (Idle, Walking, Sleeping, Thinking,
  Jumping, Excited, Surprised, LookingAround, MagicIdle, Sitting) built
  around `docs/assets/concept-sheet.png`, a different, custom concept sheet with dedicated art
  for each. That sheet was retired in favor of the Elthen sprite, which only
  covered 4 of those poses well; 6 states, their clips, and their behaviour
  entries were removed rather than faked with mismatched art. Sleeping was
  added back for the inactivity feature — briefly by pulling its one clip
  back in from `docs/assets/concept-sheet.png` since nothing else covered it, then replaced
  again with a substitute built from unused Elthen frames once it became
  clear `docs/assets/concept-sheet.png` shouldn't be used at all. The physics (jump/gravity)
  and particle systems were left in place, unused, since they're generic
  infrastructure a future state could pick back up.
