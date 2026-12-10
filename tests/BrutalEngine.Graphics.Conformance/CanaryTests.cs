using Xunit;

namespace BrutalEngine.Graphics.Conformance;

/// <summary>
/// The negative canary (docs/design/graphics.md section 15): a deliberate validation error through the front end's
/// internal seam must reach the device's counters, which proves the validation layer is loaded wherever the suite runs.
/// In a nested fixture, which then fails as the rules require.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class CanaryTests
{
    [Fact]
    public void InjectValidationError_CountGrows()
    {
        long before = -1;
        long after = -1;

        _ = Assert.Throws<ConformanceViolationException>(() => ConformanceFixture.Run(fixture =>
        {
            GraphicsDevice device = fixture.Device;
            before = device.Statistics.ValidationErrors;
            Inject(device);
            after = device.Statistics.ValidationErrors;
        }));

        Assert.Equal(0, before);
        Assert.True(after > before, $"ValidationErrors stayed at {after}: the validation layer isn't loaded.");
    }

    /// <summary>
    /// Injects the canary and submits the frame the backend records it in, then waits for the GPU: the layer reports the
    /// violation by then.
    /// </summary>
    /// <param name="device">A validated device with no frame open.</param>
    internal static void Inject(GraphicsDevice device)
    {
        device.InjectValidationError();
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.True(device.WaitIdle().IsSuccess);
    }
}
