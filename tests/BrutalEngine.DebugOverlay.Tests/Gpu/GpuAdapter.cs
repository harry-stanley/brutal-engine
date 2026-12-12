using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;

namespace BrutalEngine.DebugOverlay.Tests.Gpu;

/// <summary>An adapter the Vulkan backend accepted, and the validated device <see cref="OverlayGpuFixture"/> opened on
/// it.</summary>
internal sealed record GpuAdapter(GraphicsAdapterInfo Info, GraphicsDevice Device)
{
    /// <summary>
    /// Gets the golden-image tolerance for this adapter: <see cref="ImageDiff.Default"/> on a CPU adapter (lavapipe,
    /// which produced the references), <see cref="ImageDiff.RealGpu"/> on any other.
    /// </summary>
    public ImageDiff Tolerance => Info.Type == AdapterType.Cpu ? ImageDiff.Default : ImageDiff.RealGpu;

    public override string ToString() => $"adapter {Info.Index} '{Info.Name}' ({Info.Type})";
}
