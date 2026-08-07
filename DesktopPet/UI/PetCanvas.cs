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

    public PetEngineService? Engine { get; set; }
    public SpriteAtlas? Atlas { get; set; }
    public PetSettings? Settings { get; set; }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (Engine is null || Atlas is null || Settings is null)
        {
            return;
        }

        var centerX = Bounds.Width / 2.0;
        var groundLocalY = Bounds.Height * RenderConstants.GroundAnchorRatio;

        // MainWindow itself follows the pet's physics elevation (see its OnTick), so the
        // window is never too small to contain a jump — it moves instead. The shadow has to
        // counter-shift by the same amount to stay pinned to the true ground line rather than
        // rising with the window; the sprite's own local anchor only needs the tiny cosmetic
        // breathing offset on top of that.
        var physicsHeight = Math.Max(0, Engine.CurrentBounds.GroundY - Engine.Body.Y);
        var cosmeticLift = Engine.LivingMotion.OffsetY;

        var (destWidth, _) = GetDestSize();

        DrawShadow(context, centerX, groundLocalY + physicsHeight, physicsHeight, destWidth);

        var feetY = groundLocalY - cosmeticLift;
        var destRect = GetDestRect(centerX, feetY);

        // Hard either/or — never both at once, so it never reads as two sprites showing
        // at the same time. Outside hideDistance: the normal, state-driven sprite (which
        // is what's playing while the pet flees, since fleeing is just the Walk clip).
        // Inside hideDistance, or mid-dive past a cursor it's cornered against: only the
        // submerge overlay, at full opacity.
        if (Engine.StateMachine.CurrentStateId == PetStateId.Diving)
        {
            DrawSubmergeOverlay(context, centerX, groundLocalY, depth: 1.0);
        }
        else if (IsHiding(out var hideDepth))
        {
            if (Engine.Behaviour.IsHidePeeking)
            {
                DrawHidePeekOverlay(context, centerX, groundLocalY);
            }
            else
            {
                DrawSubmergeOverlay(context, centerX, groundLocalY, hideDepth);
            }
        }
        else
        {
            DrawSprite(context, destRect);
        }

        DrawParticles(context, centerX, feetY - destRect.Height * 0.6);
    }

    /// <summary>
    /// True once the cursor is within <see cref="PetSettings.HideDistance"/>.
    /// <paramref name="depth"/> is 0 right at that boundary and 1 when the
    /// cursor is exactly on top of the pet, so it still sinks progressively
    /// deeper within that small zone rather than snapping straight to fully hidden.
    /// Never true while <see cref="PetStateId.Jumping"/> is active — it's only ever entered
    /// because the cursor was already within hideDistance (that's what triggered it), so this
    /// raw distance check would otherwise fight the jump's own visual for as long as the cursor
    /// stays close, which is exactly the first stretch of the jump.
    /// <see cref="PetStateId.Emerging"/> is deliberately NOT excluded here, unlike Jumping: it's
    /// only entered once the cursor has already left hideDistance, so at the moment it starts
    /// this is already false on its own — and keeping it live means a fast flick back toward the
    /// pet while the emerge clip is still mid-playback correctly snaps straight back to hiding
    /// instead of finishing an emerge animation the cursor has already invalidated.
    /// </summary>
    private bool IsHiding(out double depth)
    {
        var settings = Settings!;
        var currentState = Engine!.StateMachine.CurrentStateId;
        var cursor = Engine.StateMachine.Context.Cursor;

        if (currentState == PetStateId.Jumping || !cursor.IsWithinHideRange || settings.HideDistance <= 0)
        {
            depth = 0;
            return false;
        }

        depth = Math.Clamp(1.0 - cursor.DistanceToPet / settings.HideDistance, 0, 1);
        return true;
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
    /// Draws the water-line overlay at full opacity — never blended with the
    /// normal sprite. <paramref name="depth"/> (0..1) picks the frame: 0 is
    /// head just barely surfaced, 1 is nothing left but ripples.
    /// </summary>
    private void DrawSubmergeOverlay(DrawingContext context, double centerX, double groundLocalY, double depth)
    {
        var atlas = Atlas!;
        var settings = Settings!;
        var clip = atlas.GetClip("Submerge");

        var index = Math.Clamp((int)Math.Round(depth * (clip.FrameRects.Count - 1)), 0, clip.FrameRects.Count - 1);
        var frameRect = clip.FrameRects[index];

        var scale = settings.SpriteScale * clip.RenderScale;
        var destWidth = frameRect.Width * scale;
        var destHeight = frameRect.Height * scale;
        var paddingShift = clip.BottomPadding * scale;
        var destRect = new Rect(centerX - destWidth / 2, groundLocalY - destHeight + paddingShift, destWidth, destHeight);

        var facingFlip = Engine!.Body.FacingDirection < 0 ? -1 : 1;
        var pivot = destRect.Center;
        var transform =
            Matrix.CreateTranslation(-pivot.X, -pivot.Y) *
            Matrix.CreateScale(facingFlip, 1.0) *
            Matrix.CreateTranslation(pivot.X, pivot.Y);

        using (context.PushTransform(transform))
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
        {
            context.DrawImage(atlas.Bitmap, frameRect, destRect);
        }
    }

    /// <summary>
    /// Drawn instead of <see cref="DrawSubmergeOverlay"/> — never both — while
    /// <see cref="Behaviour.IBehaviourEngine.IsHidePeeking"/> is true: a slow, looping
    /// "still there, watching" pose shown occasionally during a long hide, indexed purely
    /// off real time since it isn't driven by the state machine's animation controller.
    /// </summary>
    private void DrawHidePeekOverlay(DrawingContext context, double centerX, double groundLocalY)
    {
        var atlas = Atlas!;
        var settings = Settings!;
        var clip = atlas.GetClip("HidePeek");

        var index = (int)(Environment.TickCount64 / 1000.0 * clip.Fps) % clip.FrameRects.Count;
        var frameRect = clip.FrameRects[index];

        var scale = settings.SpriteScale * clip.RenderScale;
        var destWidth = frameRect.Width * scale;
        var destHeight = frameRect.Height * scale;
        var paddingShift = clip.BottomPadding * scale;
        var destRect = new Rect(centerX - destWidth / 2, groundLocalY - destHeight + paddingShift, destWidth, destHeight);

        var facingFlip = Engine!.Body.FacingDirection < 0 ? -1 : 1;
        var pivot = destRect.Center;
        var transform =
            Matrix.CreateTranslation(-pivot.X, -pivot.Y) *
            Matrix.CreateScale(facingFlip, 1.0) *
            Matrix.CreateTranslation(pivot.X, pivot.Y);

        using (context.PushTransform(transform))
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
        {
            context.DrawImage(atlas.Bitmap, frameRect, destRect);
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

        if (Engine.StateMachine.CurrentStateId == PetStateId.Diving || IsHiding(out _))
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
            var brush = particle.Kind == ParticleKind.Sparkle ? SparkleBrush : GlowBrush;
            var size = particle.Kind == ParticleKind.Glow ? particle.Size * (1 + particle.LifeRatio) : particle.Size;

            using (context.PushOpacity(opacity))
            {
                var rect = new Rect(anchorX + particle.X - size / 2, anchorY + particle.Y - size / 2, size, size);
                context.DrawGeometry(brush, null, new EllipseGeometry(rect));
            }
        }
    }
}
