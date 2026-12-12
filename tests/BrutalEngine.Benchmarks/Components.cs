using BrutalEngine.World;

namespace BrutalEngine.Benchmarks;

/// <summary>A generated component: a 2D position (8 bytes), as in the S5 prototype's benchmarks.</summary>
[Component]
internal partial struct Position
{
    /// <summary>The x coordinate.</summary>
    public float X;

    /// <summary>The y coordinate.</summary>
    public float Y;
}

/// <summary>A generated component: a 2D velocity in units per second (8 bytes).</summary>
[Component]
internal partial struct Velocity
{
    /// <summary>The x component.</summary>
    public float X;

    /// <summary>The y component.</summary>
    public float Y;
}

/// <summary>A generated component that structural benchmarks add and remove (4 bytes).</summary>
[Component]
internal partial struct Health
{
    /// <summary>The value.</summary>
    public int Value;
}
