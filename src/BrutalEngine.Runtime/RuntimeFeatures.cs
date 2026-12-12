using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;

namespace BrutalEngine.Runtime;

/// <summary>Build-time feature switches of the runtime (docs/design/runtime.md section 9).</summary>
/// <remarks>
/// The switches are <see cref="AppContext"/> switches, each read once, when the class is first used, and kept in a
/// <see langword="static"/> <see langword="readonly"/> field. The runtime config sets them before any managed code
/// runs, so that read sees them; a later <see cref="AppContext.SetSwitch"/> call, made after the class was first used,
/// isn't seen. Reading a switch takes a process-wide lock in <see cref="AppContext"/>, whose first contended entry
/// allocates, so every later read returns the stored value instead. Thread-safe; a read allocates nothing and takes no
/// lock.
/// </remarks>
public static class RuntimeFeatures
{
    /// <summary>The <see cref="AppContext"/> switch behind <see cref="IsDevelopmentBuild"/>.</summary>
    internal const string DevelopmentBuildSwitch = "BrutalEngine.Runtime.DevelopmentBuild";

    /// <summary>
    /// Whether this is a development build: <see langword="true"/> unless the
    /// <c>BrutalEngine.Runtime.DevelopmentBuild</c> switch is set to <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The package's MSBuild props file turns the switch off in a game's Release builds (when its
    /// <c>Configuration</c> is <c>Release</c>), through a <c>RuntimeHostConfigurationOption</c> with
    /// <c>Trim="true"</c>. The trimmer and NativeAOT then treat this property as the constant
    /// <see langword="false"/>, so code reached only when it is <see langword="true"/> is removed from the executable.
    /// A game can replace that item to build a Release build with development features, or a Debug build without them.
    /// </para>
    /// <para>
    /// It decides the defaults of <see cref="EngineOptions.LeakCheck"/> and <see cref="GraphicsSettings.Validation"/>
    /// (and of the debug overlay, when it lands).
    /// </para>
    /// </remarks>
    [FeatureSwitchDefinition(DevelopmentBuildSwitch)]
    public static bool IsDevelopmentBuild => _isDevelopmentBuild;

    // Read once. The host reads IsDevelopmentBuild in every frame, and AppContext.TryGetSwitch takes a process-wide
    // monitor: frame threads of parallel hosts contending on it made a steady frame allocate the 40-byte lock the runtime
    // creates when it inflates a monitor. A bool is primitive, so the static-state rule allows the field.
    private static readonly bool _isDevelopmentBuild = IsEnabled(DevelopmentBuildSwitch);

    /// <summary>Reads an <see cref="AppContext"/> switch that is on unless it is set to <see langword="false"/>.</summary>
    /// <param name="switchName">The switch's name.</param>
    /// <returns><see langword="false"/> if the switch is set to <see langword="false"/>; otherwise <see langword="true"/>.</returns>
    internal static bool IsEnabled(string switchName)
    {
        _ = Interlocked.Increment(ref _switchReads);
        return !AppContext.TryGetSwitch(switchName, out bool enabled) || enabled;
    }

    /// <summary>The number of switch reads (<see cref="IsEnabled"/> calls) in this process so far; for tests.</summary>
    internal static int SwitchReads => Volatile.Read(ref _switchReads);

    // Counts IsEnabled calls: a primitive, so the static-state rule allows it.
    private static int _switchReads;
}
