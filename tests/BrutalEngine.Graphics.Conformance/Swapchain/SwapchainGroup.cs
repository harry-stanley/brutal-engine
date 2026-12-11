using Xunit;

namespace BrutalEngine.Graphics.Conformance.Swapchain;

/// <summary>
/// The tests that open an <c>SdlPlatform</c>, run alone after the parallel ones: SDL's video subsystem is process-wide,
/// so two platforms at once would share one driver.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SwapchainGroup
{
    /// <summary>The collection's name.</summary>
    public const string Name = "Swapchain";
}
