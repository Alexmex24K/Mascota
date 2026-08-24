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
    public double MagicFrequencySeconds { get; set; } = 25.0;
    public double SparkleLifetimeSeconds { get; set; } = 1.2;
    public int MaxParticles { get; set; } = 60;
    public double AmbientGlowChance { get; set; } = 0.05;
}

public sealed class BreathingSettings
{
    public double BreathPeriodSeconds { get; set; } = 2.6;
    public double BreathScaleAmplitude { get; set; } = 0.02;
    public double SwayAmplitudeDegrees { get; set; } = 1.5;
    public double BlinkMinIntervalSeconds { get; set; } = 2.5;
    public double BlinkMaxIntervalSeconds { get; set; } = 7.0;
}
