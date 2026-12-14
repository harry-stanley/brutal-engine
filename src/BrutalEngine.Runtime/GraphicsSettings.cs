using BrutalEngine.Graphics;

namespace BrutalEngine.Runtime;

/// <summary>The graphics device's settings for a run, held by <see cref="EngineOptions.Graphics"/>.</summary>
/// <remarks>
/// The record only describes the settings; the host validates them with the rest of <see cref="EngineOptions"/>
/// (<see cref="FramesInFlight"/> outside 1 to 3 throws <see cref="System.ArgumentOutOfRangeException"/>, a
/// <see cref="PresentMode"/> that isn't a defined <see cref="BrutalEngine.Graphics.PresentMode"/> member throws
/// <see cref="System.ArgumentOutOfRangeException"/>, a <see cref="VulkanLoaderPath"/> that isn't fully qualified throws
/// <see cref="System.ArgumentException"/>, and <see cref="OptionalFeatures"/> with a flag that isn't a
/// <see cref="GraphicsFeatures"/> member throws <see cref="System.ArgumentOutOfRangeException"/>). Equality
/// compares every property. An immutable record, safe to share between threads. Creating one allocates; reading it
/// doesn't.
/// </remarks>
public sealed record GraphicsSettings
{
    /// <summary>
    /// The GPU to use. Default <see cref="AdapterSelection.Auto"/>. An override that matches no suitable adapter fails
    /// start-up; it never falls back to another GPU.
    /// </summary>
    public AdapterSelection Adapter { get; init; } = AdapterSelection.Auto;

    /// <summary>
    /// Whether the graphics API's validation runs. Default <see langword="null"/>: on in development builds only
    /// (<see cref="RuntimeFeatures.IsDevelopmentBuild"/>).
    /// </summary>
    public bool? Validation { get; init; }

    /// <summary>How the swapchain presents. Default <see cref="PresentMode.Fifo"/> (vertical sync, always available).</summary>
    public PresentMode PresentMode { get; init; } = PresentMode.Fifo;

    /// <summary>The number of frames the CPU may record ahead of the GPU. Default 2; valid from 1 to 3.</summary>
    public int FramesInFlight { get; init; } = 2;

    /// <summary>
    /// A fully qualified path to the Vulkan loader to load instead of the default one. Default
    /// <see langword="null"/>: the system loader on Windows and Linux.
    /// </summary>
    /// <remarks>The host loads it once for the process and passes the same library to the platform.</remarks>
    public string? VulkanLoaderPath { get; init; }

    /// <summary>
    /// The optional GPU features the game asks for. Default <see cref="GraphicsFeatures.None"/>. The host requests them
    /// as the device's <see cref="GraphicsDeviceOptions.OptionalFeatures"/>, together with
    /// <see cref="GraphicsFeatures.TimestampQueries"/> when it installs the debug overlay.
    /// </summary>
    /// <remarks>
    /// A requested feature the adapter lacks is not enabled, and never fails the run: read
    /// <see cref="GraphicsDevice.Capabilities"/> (<see cref="EngineContext.Graphics"/>) for the features the device has.
    /// A flag that isn't a <see cref="GraphicsFeatures"/> member is rejected with the rest of the options, before
    /// anything starts (<see cref="System.ArgumentOutOfRangeException"/>).
    /// </remarks>
    public GraphicsFeatures OptionalFeatures { get; init; }
}
