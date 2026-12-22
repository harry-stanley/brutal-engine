using System.Numerics;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class MouseSnapshotTests
{
    [Fact]
    public void DefaultsAndEquality()
    {
        MouseSnapshot mouse = new(new Vector2(1, 2), MouseButtons.Left, true);

        Assert.Equal(new MouseSnapshot(Vector2.Zero, MouseButtons.None, false), default);
        Assert.Equal(mouse, new MouseSnapshot(new Vector2(1, 2), MouseButtons.Left, true));
        Assert.NotEqual(mouse, mouse with { Position = new Vector2(1, 3) });
        Assert.NotEqual(mouse, mouse with { Buttons = MouseButtons.Right });
        Assert.NotEqual(mouse, mouse with { IsInWindow = false });
    }
}
