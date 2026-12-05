using System;
using System.Reflection;
using System.Runtime.InteropServices;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;

namespace BrutalEngine.Runtime.Crash;

/// <summary>
/// The crash report's system facts (docs/design/runtime.md section 6), each captured once when its source becomes
/// available, so writing a report reads only these values and never touches the platform, the window or the device.
/// </summary>
/// <remarks>
/// An immutable snapshot: <see cref="CaptureProcess"/> reads the process facts, and <see cref="WithPlatform"/>,
/// <see cref="WithWindow"/> and <see cref="WithAdapter"/> each return a copy with one more source's facts, read at that
/// call. Later changes to a source (a resized window) don't reach a snapshot. Thread-safe to read.
/// </remarks>
internal sealed record StartupFacts
{
    /// <summary>The engine's informational version (<c>BrutalEngine.Runtime</c>'s assembly attribute).</summary>
    public required string EngineVersion { get; init; }

    /// <summary>The operating system's description.</summary>
    public required string OSDescription { get; init; }

    /// <summary>The operating system's architecture.</summary>
    public required string OSArchitecture { get; init; }

    /// <summary>The .NET runtime's description.</summary>
    public required string FrameworkDescription { get; init; }

    /// <summary>The number of processors available to the process.</summary>
    public required int ProcessorCount { get; init; }

    /// <summary>The platform's video driver, or <see langword="null"/> before the platform exists.</summary>
    public string? VideoDriver { get; init; }

    /// <summary>The window's size in pixels when it was created, or <see langword="null"/> without a window.</summary>
    public WindowSize? WindowPixelSize { get; init; }

    /// <summary>The graphics device's adapter, or <see langword="null"/> without a device.</summary>
    public GraphicsAdapterInfo? Adapter { get; init; }

    /// <summary>Captures the process facts: the engine version, OS, architecture, .NET version and processor count.</summary>
    /// <returns>The facts, with no platform, window or adapter facts yet.</returns>
    /// <remarks>Allocates; call once at start-up.</remarks>
    public static StartupFacts CaptureProcess() => new()
    {
        EngineVersion = typeof(StartupFacts).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown",
        OSDescription = RuntimeInformation.OSDescription,
        OSArchitecture = RuntimeInformation.OSArchitecture.ToString(),
        FrameworkDescription = RuntimeInformation.FrameworkDescription,
        ProcessorCount = Environment.ProcessorCount,
    };

    /// <summary>Returns a copy holding the platform's video driver, read now.</summary>
    /// <param name="platform">The platform, just created.</param>
    /// <returns>The copy.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="platform"/> is <see langword="null"/>.</exception>
    public StartupFacts WithPlatform(IPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        return this with { VideoDriver = platform.VideoDriver };
    }

    /// <summary>Returns a copy holding the window's pixel size, read now.</summary>
    /// <param name="window">The window, just created.</param>
    /// <returns>The copy.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="window"/> is <see langword="null"/>.</exception>
    public StartupFacts WithWindow(IWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return this with { WindowPixelSize = window.PixelSize };
    }

    /// <summary>Returns a copy holding the graphics adapter's description.</summary>
    /// <param name="adapter">The device's adapter (<see cref="GraphicsDevice.Adapter"/>).</param>
    /// <returns>The copy.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="adapter"/> is <see langword="null"/>.</exception>
    public StartupFacts WithAdapter(GraphicsAdapterInfo adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        return this with { Adapter = adapter };
    }
}
