using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;

namespace BrutalEngine.Runtime;

/// <summary>
/// The backends a run uses, held by <see cref="EngineOptions.Backends"/>. Backends are chosen here, in the host
/// (docs/03-architecture.md section 3.1).
/// </summary>
/// <remarks>
/// A game never sets these: with the defaults the host uses the SDL 3 platform and the Vulkan backend. They exist for
/// the headless test host and for servers. Equality compares the delegates with <see cref="Delegate.Equals(object?)"/>,
/// which compares their targets and methods, so two delegates made from the same method on the same target are equal;
/// it compares the backend by reference. An immutable record, safe to share between threads. Creating one allocates;
/// reading it doesn't.
/// </remarks>
public sealed record HostBackends
{
    /// <summary>
    /// Creates the platform from the options the host builds. Default <see langword="null"/>: the SDL 3 platform.
    /// </summary>
    /// <remarks>
    /// Called once, on the main thread. A failure result fails start-up; the host owns and disposes the platform it
    /// returns. A custom platform gets no Vulkan loader path.
    /// </remarks>
    public Func<PlatformOptions, Result<IPlatform>>? CreatePlatform { get; init; }

    /// <summary>The graphics backend. Default <see langword="null"/>: the Vulkan backend.</summary>
    /// <remarks>Not owned: the host never disposes it.</remarks>
    public IGraphicsBackend? Graphics { get; init; }

    /// <summary>
    /// Shows a fatal error when there is no live platform (it never started, or is already disposed): called with the
    /// title and the message, it returns <see langword="false"/> if no box could be shown. Default
    /// <see langword="null"/>: the SDL 3 platform's fatal-error box when the default platform was requested, and no box
    /// with a custom platform.
    /// </summary>
    /// <remarks>A live platform always shows the error through its own message box instead.</remarks>
    public Func<string, string, bool>? ShowFatalError { get; init; }
}
