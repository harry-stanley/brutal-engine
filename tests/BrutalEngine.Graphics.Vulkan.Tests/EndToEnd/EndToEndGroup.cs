using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.EndToEnd;

/// <summary>
/// The end-to-end tests, run alone after every parallel collection. Each windowed or headless row starts an
/// <c>SdlPlatform</c>, and SDL's video subsystem is process-wide: run beside the raw-surface classes, the platform would
/// share their <c>offscreen</c> driver, or hand them its desktop driver (two classes presenting under <c>wayland</c> at
/// once crashed the NVIDIA host, see <c>SharedRawSurface</c>).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class EndToEndGroup
{
    /// <summary>The collection's name.</summary>
    public const string Name = "EndToEnd";
}
