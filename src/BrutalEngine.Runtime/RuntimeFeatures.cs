using System;
using System.Diagnostics.CodeAnalysis;

namespace BrutalEngine.Runtime;

/// <summary>Build-time feature switches of the runtime (docs/design/runtime.md section 9).</summary>
/// <remarks>
/// The switches are <see cref="AppContext"/> switches, read on each call; nothing is cached, so the class holds no
/// state. Thread-safe, and reading a switch allocates nothing.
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
    public static bool IsDevelopmentBuild => IsEnabled(DevelopmentBuildSwitch);

    /// <summary>Reads an <see cref="AppContext"/> switch that is on unless it is set to <see langword="false"/>.</summary>
    /// <param name="switchName">The switch's name.</param>
    /// <returns><see langword="false"/> if the switch is set to <see langword="false"/>; otherwise <see langword="true"/>.</returns>
    internal static bool IsEnabled(string switchName) => !AppContext.TryGetSwitch(switchName, out bool enabled) || enabled;
}
