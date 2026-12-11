using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.DeviceLoss;

/// <summary>
/// The SDL global-command stress test, run alone after every parallel collection: SDL's video subsystem is
/// process-wide, and the test makes SDL's Vulkan calls outside the backend's gate on purpose, so no other class may
/// start SDL or make global commands beside it except the devices it creates itself.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SdlStressGroup
{
    /// <summary>The collection's name.</summary>
    public const string Name = "SdlGlobalCommandStress";
}
