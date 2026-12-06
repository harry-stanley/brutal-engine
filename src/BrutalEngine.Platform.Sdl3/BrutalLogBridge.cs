using System;
using System.Threading;
using Brutal.Logging;
using Microsoft.Extensions.Logging;
using Logger = BrutalEngine.Core.Logging.Logger;

namespace BrutalEngine.Platform.Sdl3;

/// <summary>
/// Installs <see cref="BrutalLoggerProvider"/> into BRUTAL's process-global <c>LogSystem</c> and points it at the live
/// platform's engine logger (docs/design/platform.md section 10).
/// </summary>
/// <remarks>
/// <para>
/// BRUTAL's <c>LogSystem.Initialize</c> creates a logger factory on every call and none can be disposed from outside,
/// so the bridge initialises <c>LogSystem</c> once per process, at the first <see cref="Attach"/>, and later attaches
/// only re-point the same provider and enable <c>LogSystem</c> again. <see cref="Detach"/> disables it
/// (<c>LogSystem.IsEnabled = false</c>, so BRUTAL drops messages before formatting them) and unbinds the provider, so
/// no engine logger is held while no platform is live.
/// </para>
/// <para>
/// Called by <see cref="SdlPlatform"/> on its main thread; one platform is live per process, so attaches and detaches
/// never overlap. Allocates on the first attach.
/// </para>
/// </remarks>
internal static class BrutalLogBridge
{
    // The one provider BRUTAL's factory holds. Readonly; it holds an engine logger only between Attach and Detach.
    private static readonly BrutalLoggerProvider _sharedProvider = new();

    // 1 once LogSystem.Initialize has run with _sharedProvider. A primitive, so it holds no game type across a reload.
    private static int _installed;

    /// <summary>Whether <c>LogSystem.Initialize</c> has run with the bridge's provider in this process.</summary>
    internal static bool IsInstalled => Volatile.Read(ref _installed) != 0;

    /// <summary>Forwards BRUTAL's log categories to <paramref name="logger"/> and enables BRUTAL's logging.</summary>
    /// <param name="logger">The live platform's engine logger.</param>
    /// <exception cref="ArgumentNullException"><paramref name="logger"/> is <see langword="null"/>.</exception>
    internal static void Attach(Logger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        // Bound before BRUTAL's logging is enabled, so the first message after it finds the target.
        _sharedProvider.SetTarget(logger);
        if (Interlocked.CompareExchange(ref _installed, 1, 0) == 0)
        {
            // Debug, because the factory's default minimum is Information; the provider itself never enables Trace.
            LogSystem.Initialize(static builder => builder.AddProvider(_sharedProvider).SetMinimumLevel(LogLevel.Debug));
        }
        else
        {
            LogSystem.IsEnabled = true;
        }
    }

    /// <summary>Disables BRUTAL's logging and unbinds the provider from the engine logger.</summary>
    internal static void Detach()
    {
        LogSystem.IsEnabled = false;
        _sharedProvider.SetTarget(null);
    }
}
