using System.Numerics;
using BrutalEngine.World;

namespace SpriteStress.Components;

/// <summary>A sprite's velocity. Its <c>IComponent</c> implementation is generated from <see cref="ComponentAttribute"/>.</summary>
[Component]
internal partial struct Velocity2D
{
    /// <summary>The velocity in view units per second, on the view's axes (<see cref="SceneBounds"/>).</summary>
    public Vector2 Value;
}
