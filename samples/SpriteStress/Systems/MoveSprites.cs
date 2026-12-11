using System;
using BrutalEngine.World;
using BrutalEngine.World.Transforms;
using SpriteStress.Components;

namespace SpriteStress.Systems;

/// <summary>
/// Moves every sprite by its velocity and bounces it off the edges of <see cref="Bounds"/>. The game adds it to
/// <see cref="ScheduleLabel.FixedUpdate"/>; its <see cref="ISystem"/> implementation, the query over
/// <see cref="LocalTransform2D"/> and <see cref="Velocity2D"/> (both written) and the loop that calls
/// <see cref="Execute"/> for each entity, is generated from <see cref="EcsSystemAttribute"/>.
/// </summary>
/// <remarks>
/// Each run moves a sprite by <c>velocity * DeltaSeconds</c>. On each axis, a position that ends past an edge is mirrored
/// back across that edge and clamped into the bounds (a step longer than the bounds stops at the far edge), and the
/// velocity on that axis turns to point inside; a position exactly on an edge stays. The world's
/// <see cref="TransformSystem"/> then writes each <see cref="WorldTransform2D"/> in <see cref="ScheduleLabel.PostUpdate"/>.
/// The schedule runs it on the world's owner thread. Allocates nothing.
/// </remarks>
/// <param name="bounds">The rectangle the sprites stay in.</param>
[EcsSystem]
internal sealed partial class MoveSprites(SceneBounds bounds)
{
    /// <summary>The system's name in its schedule.</summary>
    public const string SystemName = "SpriteStress.MoveSprites";

    /// <summary>The rectangle the sprites stay in.</summary>
    public SceneBounds Bounds { get; } = bounds;

    private void Execute(in SystemContext context, ref LocalTransform2D transform, ref Velocity2D velocity)
    {
        float x = transform.Position.X + (velocity.Value.X * context.DeltaSeconds);
        float y = transform.Position.Y + (velocity.Value.Y * context.DeltaSeconds);
        Reflect(ref x, ref velocity.Value.X, Bounds.Width);
        Reflect(ref y, ref velocity.Value.Y, Bounds.Height);
        transform.Position = new(x, y);
    }

    // One axis: a coordinate past 0 or size is mirrored back across that edge, clamped into [0, size], and its velocity
    // turned towards the inside.
    private static void Reflect(ref float position, ref float velocity, float size)
    {
        if (position < 0f)
        {
            position = MathF.Min(-position, size);
            velocity = MathF.Abs(velocity);
        }
        else if (position > size)
        {
            position = MathF.Max((2f * size) - position, 0f);
            velocity = -MathF.Abs(velocity);
        }
    }
}
