using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Runtime.Splash;

namespace BrutalEngine.Runtime.Internal;

/// <summary>
/// Checks <see cref="EngineOptions"/> against the rules it documents, before anything starts (docs/design/runtime.md
/// section 1). The host calls it when it is configured.
/// </summary>
/// <remarks>
/// Stateless and thread-safe. Each call allocates one short-lived <see cref="FixedStepClock"/>, whose constructor checks
/// <see cref="EngineOptions.Loop"/>, and more only when it throws.
/// </remarks>
internal static class OptionsValidator
{
    private const int MaxNameLength = 64;
    private const int MinFramesInFlight = 1;
    private const int MaxFramesInFlight = 3;
    private const int MinTailEntries = 1;
    private const int MinTailBytes = 64;
    private const int MinCrashReports = 1;
    private const int MaxCrashReports = 1000;

    // Every GraphicsFeatures member, as GraphicsDeviceOptions' own mask (private to Graphics): a member added there needs
    // adding here (OptionsValidatorTests' "every member" row fails until it is).
    private const GraphicsFeatures AllFeatures = GraphicsFeatures.SamplerAnisotropy | GraphicsFeatures.TimestampQueries
        | GraphicsFeatures.TextureCompressionBC | GraphicsFeatures.TextureCompressionAstc;

    // PresentMode's members run from Fifo (0) to this one without gaps. A range check rather than Enum.IsDefined, which
    // rebuilds a weakly held runtime cache after a collection: a member added past it needs this updating
    // (OptionsValidatorTests' row per member fails until it is).
    private const PresentMode LastPresentMode = PresentMode.Immediate;

    // The BRUTAL logo's shortest duration, its legibility floor (SplashTimeline.MinimumSeconds).
    private static TimeSpan MinBrutalLogoDuration => TimeSpan.FromSeconds(SplashTimeline.MinimumSeconds);

    /// <summary>Throws if an option breaks its rule; returns normally otherwise.</summary>
    /// <param name="options">The options to check.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <see cref="EngineOptions.Organization"/> or <see cref="EngineOptions.Application"/> is <see langword="null"/> or
    /// doesn't match <c>[A-Za-z0-9 ._-]{1,64}</c>; <see cref="EngineOptions.CommandLine"/> or one of its entries is
    /// <see langword="null"/>; <see cref="EngineOptions.UserDataDirectory"/>, <see cref="EngineOptions.ContentDirectory"/>
    /// or <see cref="GraphicsSettings.VulkanLoaderPath"/> is set and isn't fully qualified
    /// (<see cref="Path.IsPathFullyQualified(string)"/>); or <see cref="EngineOptions.Window"/>,
    /// <see cref="EngineOptions.Graphics"/>, <see cref="EngineOptions.Loop"/>, <see cref="EngineOptions.World"/>,
    /// <see cref="EngineOptions.Backends"/>, <see cref="EngineOptions.Logging"/>, <see cref="LoggingOptions.AdditionalSinks"/>
    /// or one of its entries, <see cref="EngineOptions.Splash"/>, <see cref="SplashOptions.GameLogos"/> or one of its
    /// entries, or <see cref="EngineOptions.CrashReports"/> is <see langword="null"/>. The message names the property.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="EngineOptions.FrameLimit"/> is set and below 1; <see cref="GraphicsSettings.FramesInFlight"/> is
    /// outside 1 to 3; <see cref="GraphicsSettings.PresentMode"/> isn't a defined <see cref="PresentMode"/>;
    /// <see cref="GraphicsSettings.OptionalFeatures"/> has a flag that isn't a
    /// <see cref="GraphicsFeatures"/> member; <see cref="LoggingOptions.MinimumLevel"/> isn't a defined <see cref="LogLevel"/>,
    /// <see cref="LoggingOptions.MemoryTailEntries"/> is below 1 or <see cref="LoggingOptions.MemoryTailBytes"/> below 64;
    /// or <see cref="EngineOptions.Loop"/> breaks a rule of the <see cref="FixedStepClock"/>
    /// constructor, checked at a timestamp frequency of <see cref="TimeSpan.TicksPerSecond"/> (the clock's exception,
    /// whose message names the <see cref="FrameLoopOptions"/> property); <see cref="SplashOptions.BrutalLogoDuration"/>
    /// is below 2 s, or <see cref="SplashOptions.GameLogoDuration"/> isn't more than zero and at most
    /// <see cref="SplashOptions.BrutalLogoDuration"/>, whether or not <see cref="SplashOptions.Enabled"/> is set; or
    /// <see cref="CrashReportOptions.MaxReports"/> is outside 1 to 1000.
    /// </exception>
    public static void Validate(EngineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        const string parameter = nameof(options);
        ValidateName(options.Organization, "EngineOptions.Organization", parameter);
        ValidateName(options.Application, "EngineOptions.Application", parameter);
        ValidateCommandLine(options.CommandLine, parameter);
        if (options.FrameLimit is < 1)
        {
            throw new ArgumentOutOfRangeException(parameter, options.FrameLimit, "EngineOptions.FrameLimit must be at least 1 when set.");
        }

        ValidateFullPath(options.UserDataDirectory, "EngineOptions.UserDataDirectory", parameter);
        ValidateFullPath(options.ContentDirectory, "EngineOptions.ContentDirectory", parameter);
        _ = NotNull(options.Window, "EngineOptions.Window", parameter);

        GraphicsSettings graphics = NotNull(options.Graphics, "EngineOptions.Graphics", parameter);
        if (graphics.FramesInFlight is < MinFramesInFlight or > MaxFramesInFlight)
        {
            throw new ArgumentOutOfRangeException(parameter, graphics.FramesInFlight, "EngineOptions.Graphics.FramesInFlight must be from 1 to 3.");
        }

        if (graphics.PresentMode is < PresentMode.Fifo or > LastPresentMode)
        {
            throw new ArgumentOutOfRangeException(parameter, graphics.PresentMode, "EngineOptions.Graphics.PresentMode must be a defined PresentMode.");
        }

        ValidateFullPath(graphics.VulkanLoaderPath, "EngineOptions.Graphics.VulkanLoaderPath", parameter);
        if ((graphics.OptionalFeatures & ~AllFeatures) != GraphicsFeatures.None)
        {
            throw new ArgumentOutOfRangeException(
                parameter, (long)graphics.OptionalFeatures, "EngineOptions.Graphics.OptionalFeatures has flags that aren't GraphicsFeatures members.");
        }

        // The clock's own rules, so the two can't drift apart. At 100 ns per timestamp tick its "at least one fixed step"
        // rule is exact; the host's clock checks again at the platform's frequency. The clock's parameter is named
        // "options" too, so its exception names this method's parameter.
        _ = new FixedStepClock(NotNull(options.Loop, "EngineOptions.Loop", parameter), TimeSpan.TicksPerSecond, 0);
        _ = NotNull(options.World, "EngineOptions.World", parameter);
        _ = NotNull(options.Backends, "EngineOptions.Backends", parameter);
        ValidateLogging(NotNull(options.Logging, "EngineOptions.Logging", parameter), parameter);
        ValidateSplash(NotNull(options.Splash, "EngineOptions.Splash", parameter), parameter);
        CrashReportOptions crashReports = NotNull(options.CrashReports, "EngineOptions.CrashReports", parameter);
        if (crashReports.MaxReports is < MinCrashReports or > MaxCrashReports)
        {
            throw new ArgumentOutOfRangeException(parameter, crashReports.MaxReports, "EngineOptions.CrashReports.MaxReports must be from 1 to 1000.");
        }
    }

    // Checked whether or not the splash is enabled. No game logo may last longer than the BRUTAL logo (LICENSE 2.2).
    private static void ValidateSplash(SplashOptions splash, string parameter)
    {
        if (splash.BrutalLogoDuration < MinBrutalLogoDuration)
        {
            throw new ArgumentOutOfRangeException(parameter, splash.BrutalLogoDuration, "EngineOptions.Splash.BrutalLogoDuration must be at least 2 s.");
        }

        if (splash.GameLogoDuration <= TimeSpan.Zero || splash.GameLogoDuration > splash.BrutalLogoDuration)
        {
            throw new ArgumentOutOfRangeException(
                parameter, splash.GameLogoDuration, "EngineOptions.Splash.GameLogoDuration must be more than zero and at most EngineOptions.Splash.BrutalLogoDuration.");
        }

        IReadOnlyList<SplashLogo> logos = NotNull(splash.GameLogos, "EngineOptions.Splash.GameLogos", parameter);
        for (int i = 0; i < logos.Count; i++)
        {
            if (logos[i] is null)
            {
                throw new ArgumentException($"EngineOptions.Splash.GameLogos[{i}] must not be null.", parameter);
            }
        }
    }

    private static void ValidateName(string? name, string property, string parameter)
    {
        if (name is null || name.Length is 0 or > MaxNameLength || !HasOnlyNameCharacters(name))
        {
            throw new ArgumentException(
                $"{property} must be 1 to 64 characters, each an ASCII letter or digit, a space, '.', '_' or '-'.", parameter);
        }
    }

    private static bool HasOnlyNameCharacters(string name)
    {
        foreach (char c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not (' ' or '.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidateCommandLine(IReadOnlyList<string>? commandLine, string parameter)
    {
        IReadOnlyList<string> arguments = NotNull(commandLine, "EngineOptions.CommandLine", parameter);
        for (int i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] is null)
            {
                throw new ArgumentException($"EngineOptions.CommandLine[{i}] must not be null.", parameter);
            }
        }
    }

    // The memory tail's floors are MemoryLogSink's, so the host's sinks can always be created.
    private static void ValidateLogging(LoggingOptions logging, string parameter)
    {
        if (!Enum.IsDefined(logging.MinimumLevel))
        {
            throw new ArgumentOutOfRangeException(parameter, logging.MinimumLevel, "EngineOptions.Logging.MinimumLevel must be a defined LogLevel.");
        }

        if (logging.MemoryTailEntries < MinTailEntries)
        {
            throw new ArgumentOutOfRangeException(parameter, logging.MemoryTailEntries, "EngineOptions.Logging.MemoryTailEntries must be at least 1.");
        }

        if (logging.MemoryTailBytes < MinTailBytes)
        {
            throw new ArgumentOutOfRangeException(parameter, logging.MemoryTailBytes, "EngineOptions.Logging.MemoryTailBytes must be at least 64.");
        }

        IReadOnlyList<ILogSink> sinks = NotNull(logging.AdditionalSinks, "EngineOptions.Logging.AdditionalSinks", parameter);
        for (int i = 0; i < sinks.Count; i++)
        {
            if (sinks[i] is null)
            {
                throw new ArgumentException($"EngineOptions.Logging.AdditionalSinks[{i}] must not be null.", parameter);
            }
        }
    }

    private static void ValidateFullPath(string? path, string property, string parameter)
    {
        if (path is not null && !Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException($"{property} must be a fully qualified path when set.", parameter);
        }
    }

    private static T NotNull<T>(T? value, string property, string parameter)
        where T : class
    {
        return value ?? throw new ArgumentException($"{property} must not be null.", parameter);
    }
}
