namespace DesktopPet.Core.Configuration;

/// <summary>
/// Tunable, non-hardcoded values for movement, physics and rendering.
/// Bound directly from Config/settings.json.
/// </summary>
public sealed class PetSettings
{
    public double SpriteScale { get; set; } = 2.0;
    public int WindowSize { get; set; } = 240;
    /// <summary>Ticks/redraws per second. 30 is plenty for this scene — every animation clip already plays at 4-12 fps, so the only thing a higher rate buys is smoother breathing sway, at roughly double the CPU cost.</summary>
    public int TargetFrameRate { get; set; } = 30;
    public bool DebugMode { get; set; } = false;

    public double WalkSpeed { get; set; } = 60.0;
    public double RunSpeed { get; set; } = 130.0;
    public double Acceleration { get; set; } = 320.0;
    public double Deceleration { get; set; } = 420.0;

    public double Gravity { get; set; } = 1800.0;
    public double JumpVelocity { get; set; } = 650.0;
    public double BounceRestitution { get; set; } = 0.0;
    public double GroundOffset { get; set; } = 6.0;

    /// <summary>Distance in pixels at which the pet notices the cursor and starts walking away. Deliberately tight — this is "the cursor is nearby", not "anywhere on screen".</summary>
    public double FleeDistance { get; set; } = 90.0;

    /// <summary>How far above the feet (in pixels) proximity is measured from, so flee/hide react to the cursor nearing the body in general rather than only its very bottom edge/tentacles.</summary>
    public double ProximityAnchorLift { get; set; } = 6.0;

    /// <summary>Seconds the real mouse cursor must sit still before the pet falls asleep.</summary>
    public double InactivitySleepSeconds { get; set; } = 300.0;

    public ParticleSettings Particles { get; set; } = new();
    public BreathingSettings Breathing { get; set; } = new();
    public MusicBubbleSettings MusicBubble { get; set; } = new();
    public HouseSettings House { get; set; } = new();
    public AssistantSettings Assistant { get; set; } = new();
}

public sealed class AssistantSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>Seconds a single provider gets to answer before the chain moves on. Generous compared to the art lookup: a model composing a paragraph legitimately takes seconds, and there is nothing waiting on it but a bubble.</summary>
    public double TimeoutSeconds { get; set; } = 25.0;

    /// <summary>How many past messages to replay so the model follows a conversation instead of answering each question cold.</summary>
    public int ContextTurns { get; set; } = 8;

    /// <summary>Hard ceiling on the characters those messages may add up to. Turn count alone is no protection — one pasted stack trace outweighs a dozen short exchanges.</summary>
    public int ContextCharBudget { get; set; } = 6000;

    /// <summary>How many messages the on-disk transcript keeps before the oldest start falling off.</summary>
    public int HistoryLimit { get; set; } = 200;

    /// <summary>
    /// Silent reading rate used to decide how long an answer stays up. 238 is the figure from a
    /// meta-analysis of 190 studies for adult non-fiction prose — noticeably slower than the 300
    /// that gets quoted out of habit, and erring slow is the right direction when the cost of
    /// being wrong is a bubble that vanishes mid-sentence.
    /// </summary>
    public double ReadingWordsPerMinute { get; set; } = 238.0;

    /// <summary>
    /// Added on top of the reading time. The bubble appears beside whatever the user was already
    /// doing, so a moment passes before they even look at it — without this, short answers are
    /// gone before they have been noticed.
    /// </summary>
    public double ReadingNoticeSeconds { get; set; } = 1.5;

    /// <summary>Floor, so a three-word answer is still readable.</summary>
    public double ReadingMinSeconds { get; set; } = 4.0;

    /// <summary>
    /// Ceiling, so one very long answer cannot camp on the desktop. Reaching it is not a loss:
    /// hovering the bubble pauses the countdown, and the answer stays in the history either way.
    /// </summary>
    public double ReadingMaxSeconds { get; set; } = 60.0;

    /// <summary>
    /// Seconds added to the reading time whenever the bubble carries a link, so there is actually
    /// time to aim at it. A link that disappears before it can be clicked is not a link.
    /// </summary>
    public double ReadingLinkBonusSeconds { get; set; } = 3.0;

    /// <summary>
    /// Where "buscar en el navegador" goes when an answer had to be cut and cited no source of its
    /// own. <c>{0}</c> is replaced with the escaped question. Swap in any engine that takes its
    /// query in the URL — DuckDuckGo would be <c>https://duckduckgo.com/?q={0}</c>.
    /// </summary>
    public string SearchUrlTemplate { get; set; } = "https://www.google.com/search?q={0}";

    /// <summary>Tried strictly in this order, each one skipped when it has no key.</summary>
    /// <summary>
    /// Tried strictly in this order, each one skipped when it has no key. Only Groq ships
    /// configured: it is the one of the three that asks for nothing but an email and does not
    /// train on what is sent to it. The chain still supports more — adding one is an entry here.
    /// </summary>
    public AssistantProviderSettings[] Providers { get; set; } =
    {
        new()
        {
            Name = "groq",
            BaseUrl = "https://api.groq.com/openai/v1",
            Model = "openai/gpt-oss-120b",
            ReasoningEffort = "low",
            SignupUrl = "https://console.groq.com/keys",
            SignupNote = "Solo pide un correo. No entrena con lo que le envies.",
        },
    };
}

public sealed class AssistantProviderSettings
{
    /// <summary>Also the key's name in Config/ai-keys.json and in {NAME}_API_KEY.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Root of the OpenAI-compatible API; "/chat/completions" is appended.</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>Model identifier. Kept in settings because providers retire and rename these often.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Where the setup window sends the user to create the key.</summary>
    public string SignupUrl { get; set; } = string.Empty;

    /// <summary>What signing up actually costs the user, shown next to the provider so the choice is informed rather than a name they have to go and research.</summary>
    public string SignupNote { get; set; } = string.Empty;

    /// <summary>
    /// Sent as "reasoning_effort" when set, and omitted entirely when blank so providers that do
    /// not know the parameter are not handed it. Groq's current models think before answering,
    /// and left unchecked that thinking eats the whole token budget before a single word of the
    /// reply is written — the answer comes back empty rather than wrong, which is worse.
    /// </summary>
    public string ReasoningEffort { get; set; } = string.Empty;

    public int MaxTokens { get; set; } = 700;

    public double Temperature { get; set; } = 0.7;

    /// <summary>
    /// Steers length and tone. The answer has to fit in a speech bubble over the desktop, so
    /// brevity is a requirement rather than a preference — and the instruction about sources is
    /// worded to forbid guessing at one, because a model with no way to browse will otherwise cite
    /// an address that reads perfectly and leads nowhere.
    /// </summary>
    public string SystemPrompt { get; set; } =
        "Eres el asistente de una mascota de escritorio con forma de pulpo. " +
        "Respondes en el idioma en que te escriban. " +
        "Se breve y directo: tu respuesta se muestra en un bocadillo pequeno sobre el escritorio, " +
        "asi que evita listas largas y parrafos extensos salvo que te los pidan expresamente. " +
        "Por defecto no pases de 90 palabras y resume lo esencial en vez de extenderte, " +
        "pero si te piden expresamente mas detalle o una extension concreta, dasela sin objetar. " +
        "Solo si estas seguro de la direccion exacta de una fuente real, anadela al final en una linea aparte. " +
        "Nunca te inventes ni aproximes una URL: si no la recuerdas con certeza, no pongas ninguna.";
}

public sealed class HouseSettings
{
    /// <summary>Quick preset durations offered in the house menu, in minutes.</summary>
    public int[] PresetMinutes { get; set; } = { 30, 120 };
}

public sealed class MusicBubbleSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>Seconds for the bubble to grow out of the pet to full size.</summary>
    public double EmergeSeconds { get; set; } = 0.25;

    /// <summary>Seconds the bubble stays fully shown before retracting.</summary>
    public double HoldSeconds { get; set; } = 10.0;

    /// <summary>Seconds for the bubble to shrink back down into the pet.</summary>
    public double RetractSeconds { get; set; } = 0.25;

    /// <summary>Pixels above the ground line the bubble's tail anchors to, roughly the pet's head height.</summary>
    public double AnchorHeightAboveGround { get; set; } = 55.0;

    /// <summary>Album art side length in pixels, drawn at the source thumbnail's own resolution (not pixelated).</summary>
    public double ArtSize { get; set; } = 80.0;

    /// <summary>Fixed bubble width; height grows to fit however much text a track needs so nothing is ever cut off.</summary>
    public double Width { get; set; } = 300.0;

    /// <summary>
    /// Which online catalogues to ask for cover art when the player itself provides none, tried
    /// in the order listed. An empty array switches the whole thing off and keeps the app from
    /// making any outbound connection at all. Known names: "deezer", "itunes".
    ///
    /// Deezer leads because in a sequential chain the first source's accuracy, not its speed,
    /// sets the typical wait — a wrong answer costs a whole extra round trip before the right one
    /// arrives, and iTunes ranks cover versions above originals often enough to matter.
    /// </summary>
    public string[] ArtLookup { get; set; } = { "deezer", "itunes" };
}

public sealed class ParticleSettings
{
    /// <summary>Reserved: no code reads this yet. Kept for the day a state emits particles — see Core/Particles, which is wired up and unused on purpose. Editing it changes nothing today.</summary>
    public double MagicFrequencySeconds { get; set; } = 25.0;

    public double SparkleLifetimeSeconds { get; set; } = 1.2;
    public int MaxParticles { get; set; } = 60;

    /// <summary>Reserved: no code reads this yet. Same story as MagicFrequencySeconds.</summary>
    public double AmbientGlowChance { get; set; } = 0.05;
}

public sealed class BreathingSettings
{
    public double BreathPeriodSeconds { get; set; } = 2.6;
    public double BreathScaleAmplitude { get; set; } = 0.02;
    public double SwayAmplitudeDegrees { get; set; } = 1.5;

    /// <summary>Reserved: no code reads this yet. There is no blink in the procedural motion — the atlas has no blink frames — so this pair is a placeholder, not a broken feature.</summary>
    public double BlinkMinIntervalSeconds { get; set; } = 2.5;

    /// <summary>Reserved: no code reads this yet. See BlinkMinIntervalSeconds.</summary>
    public double BlinkMaxIntervalSeconds { get; set; } = 7.0;
}
