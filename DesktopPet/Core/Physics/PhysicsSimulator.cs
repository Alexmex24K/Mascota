using System;
using DesktopPet.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace DesktopPet.Core.Physics;

/// <inheritdoc cref="IPhysicsSimulator"/>
public sealed class PhysicsSimulator : IPhysicsSimulator
{
    private readonly IConfigurationService _config;
    private readonly ILogger<PhysicsSimulator> _logger;

    public PhysicsSimulator(IConfigurationService config, ILogger<PhysicsSimulator> logger)
    {
        _config = config;
        _logger = logger;
    }

    public void Jump(PhysicsBody body)
    {
        if (!body.IsGrounded)
        {
            return;
        }

        body.VelocityY = -_config.Settings.JumpVelocity;
        body.IsGrounded = false;
        _logger.LogDebug("Jump triggered with velocity {Velocity}", body.VelocityY);
    }

    public void Step(PhysicsBody body, PhysicsBounds bounds, double deltaSeconds)
    {
        if (body.IsWeightless)
        {
            // A state is driving the position directly this frame; integrating velocity or
            // resolving collisions on top of that would just fight it.
            return;
        }

        var settings = _config.Settings;

        // Horizontal: ease current velocity toward the desired velocity.
        var rate = Math.Abs(body.DesiredVelocityX) > 0.01 ? settings.Acceleration : settings.Deceleration;
        body.VelocityX = MoveToward(body.VelocityX, body.DesiredVelocityX, rate * deltaSeconds);

        // Vertical: gravity only applies while airborne.
        if (!body.IsGrounded)
        {
            body.VelocityY += settings.Gravity * deltaSeconds;
        }

        body.X += body.VelocityX * deltaSeconds;
        body.Y += body.VelocityY * deltaSeconds;

        ResolveGroundCollision(body, bounds, settings);
        ResolveWallCollision(body, bounds);
    }

    private static double MoveToward(double current, double target, double maxDelta)
    {
        if (Math.Abs(target - current) <= maxDelta)
        {
            return target;
        }

        return current + Math.Sign(target - current) * maxDelta;
    }

    private void ResolveGroundCollision(PhysicsBody body, PhysicsBounds bounds, PetSettings settings)
    {
        var groundY = bounds.GroundY - settings.GroundOffset;
        if (body.Y < groundY)
        {
            body.IsGrounded = false;
            return;
        }

        body.Y = groundY;

        if (settings.BounceRestitution > 0.001 && body.VelocityY > 40)
        {
            body.VelocityY = -body.VelocityY * settings.BounceRestitution;
            body.IsGrounded = false;
        }
        else
        {
            if (!body.IsGrounded)
            {
                _logger.LogDebug("Landed with impact velocity {Velocity}", body.VelocityY);
            }

            body.VelocityY = 0;
            body.IsGrounded = true;
        }
    }

    private static void ResolveWallCollision(PhysicsBody body, PhysicsBounds bounds)
    {
        if (bounds.HasLeftWall && body.X < bounds.Left)
        {
            body.X = bounds.Left;
            body.VelocityX = Math.Abs(body.VelocityX);
            body.DesiredVelocityX = Math.Abs(body.DesiredVelocityX);
            body.FacingDirection = 1;
        }
        else if (bounds.HasRightWall && body.X > bounds.Right)
        {
            body.X = bounds.Right;
            body.VelocityX = -Math.Abs(body.VelocityX);
            body.DesiredVelocityX = -Math.Abs(body.DesiredVelocityX);
            body.FacingDirection = -1;
        }
    }
}
