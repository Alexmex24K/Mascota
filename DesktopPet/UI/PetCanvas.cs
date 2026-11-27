using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DesktopPet.Core.Animation;
using DesktopPet.Core.Configuration;
using DesktopPet.Core.Particles;
using DesktopPet.Core.Rendering;
using DesktopPet.Core.StateMachine;
using DesktopPet.Services;

namespace DesktopPet.UI;

/// <summary>
/// Draws one frame of the pet: a soft procedural drop shadow, the current
/// (cross-fading) sprite frame with breathing/sway/facing transforms
/// applied, and any active particles. Pure presentation — every value it
/// reads comes from <see cref="PetEngineService"/>, computed elsewhere.
/// </summary>
public sealed class PetCanvas : Control
{
    private static readonly IBrush ShadowBrush = new SolidColorBrush(Color.FromArgb(140, 20, 10, 30));
    private static readonly IBrush SparkleBrush = new SolidColorBrush(Color.FromArgb(230, 255, 245, 200));
    private static readonly IBrush GlowBrush = new SolidColorBrush(Color.FromArgb(90, 190, 140, 255));
    private static readonly IBrush BubbleFillBrush = new SolidColorBrush(Color.FromArgb(85, 165, 225, 255));
    private static readonly IPen BubbleRimPen = new Pen(new SolidColorBrush(Color.FromArgb(200, 230, 248, 255)), 1.0);
    private static readonly IBrush SplashBrush = new SolidColorBrush(Color.FromArgb(215, 140, 215, 255));

    public PetEngineService? Engine { get; set; }
    public SpriteAtlas? Atlas { get; set; }
    public PetSettings? Settings { get; set; }

    /// <summary>True while the pet is sent to the house — draws nothing at all rather than a frozen frame.</summary>
    public bool IsHidden { get; set; }

    /// <summary>
    /// Whole-pet opacity, 1 normally. <see cref="MainWindow"/> ramps it to 0 as the pet reaches
    /// the house and back to 1 when it's let out, so it dissolves at the door instead of
    /// blinking out of existence. Fading the shadow and particles along with the sprite is the
    /// point — dimming the sprite alone would leave a shadow cast by nothing.
    /// </summary>
    public double FadeAlpha { get; set; } = 1.0;

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (IsHidden || Engine is null || Atlas is null || Settings is null || FadeAlpha <= 0.001)
        {
            return;
        }

        // Only pay for an opacity layer while a fade is actually running — every other frame,
        // which is nearly all of them, draws straight to the context as before.
        if (FadeAlpha < 0.999)
        {
            using (context.PushOpacity(FadeAlpha))
            {
                DrawScene(context, Engine);
            }

            return;
        }

        DrawScene(context, Engine);
    }

    private void DrawScene(DrawingContext context, PetEngineService engine)
    {
        var centerX = Bounds.Width / 2.0;
        var groundLocalY = Bounds.Height * RenderConstants.GroundAnchorRatio;

        // MainWindow itself follows the pet's physics elevation (see its OnTick), so the
        // window is never too small to contain a jump — it moves instead. The shadow has to
        // counter-shift by the same amount to stay pinned to the true ground line rather than
        // rising with the window; the sprite's own local anchor only needs the tiny cosmetic
        // breathing offset on top of that.
        var physicsHeight = Math.Max(0, engine.CurrentBounds.GroundY - engine.Body.Y);
        var cosmeticLift = engine.LivingMotion.OffsetY;

        var (destWidth, _) = GetDestSize();

        DrawShadow(context, centerX, groundLocalY + physicsHeight, physicsHeight, destWidth);

        var feetY = groundLocalY - cosmeticLift;
        var destRect = GetDestRect(centerX, feetY);

        // Whichever clip is actually active — Idle/Walk/etc., or Submerge/HidePeek while
        // Hiding/Diving — is drawn the same uniform way. Hiding and Diving are real,
        // time-driven animation states now (see HidingState/DivingState), not a live
        // cursor-distance frame pick, so there's nothing state-specific left to branch on here.
        DrawSprite(context, destRect);

        DrawParticles(context, centerX, feetY - destRect.Height * 0.6);
    }

    /// <summary>
    /// The current clip's frame size (which varies per source sprite) times
    /// the global sprite scale and the clip's own compensating render scale.
    /// </summary>
    private (double Width, double Height) GetDestSize()
    {
        var frameRect = Engine!.Animation.CurrentFrameRect;
        var scale = Settings!.SpriteScale * Engine.Animation.CurrentRenderScale;
        return (frameRect.Width * scale, frameRect.Height * scale);
    }

    /// <summary>
    /// The sprite's full destination rect, shifted down by the clip's own
    /// bottom padding so the character's actual feet land on <paramref name="feetY"/>
    /// instead of the frame's (often padded) bottom edge. Every draw call and
    /// the click hit-test derive from this single place so mixing sprite
    /// sources of different native resolutions and padding never causes a
    /// visible gap or a jump in on-screen character size between states.
    /// </summary>
    private Rect GetDestRect(double centerX, double feetY)
    {
        var (destWidth, destHeight) = GetDestSize();
        var scale = Settings!.SpriteScale * Engine!.Animation.CurrentRenderScale;
        var paddingShift = Engine.Animation.CurrentBottomPadding * scale;

        return new Rect(centerX - destWidth / 2, feetY - destHeight + paddingShift, destWidth, destHeight);
    }

    private void DrawShadow(DrawingContext context, double centerX, double groundLocalY, double physicsHeight, double destWidth)
    {
        var settings = Settings!;
        var maxJumpHeight = settings.Gravity > 0 ? (settings.JumpVelocity * settings.JumpVelocity) / (2 * settings.Gravity) : 1;
        var ratio = Math.Clamp(physicsHeight / Math.Max(1, maxJumpHeight), 0, 1);

        var baseWidth = destWidth * 0.55;
        var width = baseWidth * (1 - ratio * 0.5);
        var height = width * 0.32;

        var opacity = 0.55 * (1 - ratio * 0.6);
        using (context.PushOpacity(opacity))
        {
            var rect = new Rect(centerX - width / 2, groundLocalY - height / 2, width, height);
            context.DrawGeometry(ShadowBrush, null, new EllipseGeometry(rect));
        }
    }

    private void DrawSprite(DrawingContext context, Rect destRect)
    {
        var atlas = Atlas!;
        var engine = Engine!;

        var facingFlip = engine.Body.FacingDirection < 0 ? -1 : 1;
        var living = engine.LivingMotion;
        var pivot = destRect.Center;

        var transform =
            Matrix.CreateTranslation(-pivot.X, -pivot.Y) *
            Matrix.CreateScale(facingFlip, living.ScaleY) *
            Matrix.CreateRotation(living.RotationDegrees * Math.PI / 180.0) *
            Matrix.CreateTranslation(pivot.X, pivot.Y);

        using (context.PushTransform(transform))
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
        {
            // Hard cut only — never two frames drawn on top of each other, even briefly.
            context.DrawImage(atlas.Bitmap, engine.Animation.CurrentFrameRect, destRect);
        }
    }

    /// <summary>
    /// Per-pixel alpha hit test: maps the local click point back into atlas
    /// space (undoing the facing-direction mirror) and checks whether that
    /// exact source pixel is opaque. This keeps the clickable area tight to
    /// the character's silhouette instead of its whole padded frame, so
    /// clicks just next to the pet reach whatever is underneath it.
    /// </summary>
    public bool HitTestSprite(Point localPoint)
    {
        if (Engine is null || Atlas is null || Settings is null)
        {
            return false;
        }

        if (Engine.StateMachine.CurrentStateId is PetStateId.Diving or PetStateId.Hiding)
        {
            // Hidden underwater — nothing meaningful left to click.
            return false;
        }

        var centerX = Bounds.Width / 2.0;
        var groundLocalY = Bounds.Height * RenderConstants.GroundAnchorRatio;

        // Physics elevation is carried by the window's own position (see MainWindow.OnTick),
        // so the sprite's local anchor here only needs the cosmetic breathing offset — matching Render().
        var feetY = groundLocalY - Engine.LivingMotion.OffsetY;

        var destRect = GetDestRect(centerX, feetY);
        if (!destRect.Contains(localPoint))
        {
            return false;
        }

        var nx = (localPoint.X - destRect.X) / destRect.Width;
        var ny = (localPoint.Y - destRect.Y) / destRect.Height;
        if (Engine.Body.FacingDirection < 0)
        {
            nx = 1.0 - nx;
        }

        var frameRect = Engine.Animation.CurrentFrameRect;
        var srcX = (int)(frameRect.X + nx * frameRect.Width);
        var srcY = (int)(frameRect.Y + ny * frameRect.Height);

        return Atlas.GetAlphaAt(srcX, srcY) > 20;
    }

    private void DrawParticles(DrawingContext context, double anchorX, double anchorY)
    {
        foreach (var particle in Engine!.Particles.ActiveParticles)
        {
            var opacity = Math.Clamp(1.0 - particle.LifeRatio, 0, 1);
            var (brush, pen, size) = particle.Kind switch
            {
                ParticleKind.Bubble => (BubbleFillBrush, BubbleRimPen, particle.Size),
                ParticleKind.Splash => (SplashBrush, (IPen?)null, particle.Size * (1 - particle.LifeRatio * 0.4)),
                ParticleKind.Glow => (GlowBrush, (IPen?)null, particle.Size * (1 + particle.LifeRatio)),
                _ => (SparkleBrush, (IPen?)null, particle.Size),
            };

            using (context.PushOpacity(opacity))
            {
                var rect = new Rect(anchorX + particle.X - size / 2, anchorY + particle.Y - size / 2, size, size);
                context.DrawGeometry(brush, pen, new EllipseGeometry(rect));
            }
        }
    }
}
