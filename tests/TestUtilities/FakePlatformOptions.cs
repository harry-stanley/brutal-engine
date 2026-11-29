using System.Collections.Generic;
using BrutalEngine.Platform;

namespace BrutalEngine.TestUtilities;

/// <summary>What a <see cref="FakePlatform"/> reports and where it puts its directories.</summary>
/// <remarks>
/// <para>
/// Every property has a default, so <c>new FakePlatformOptions()</c> gives a <see cref="HeadlessMode.NoSurface"/>
/// platform with <see cref="DefaultDisplay"/> and its directories under <see cref="System.IO.Path.GetTempPath"/>. The
/// platform validates the values when it is created.
/// </para>
/// <para>Immutable; equality compares every property, <see cref="Displays"/> by reference.</para>
/// </remarks>
public sealed record FakePlatformOptions
{
    /// <summary>
    /// The one display of a new options record: id 1, "Fake Display", 1920 by 1080 at (0, 0) with the same usable
    /// bounds, content scale 1, a 60 Hz mode at pixel density 1, and primary.
    /// </summary>
    public static DisplayInfo DefaultDisplay { get; } = new()
    {
        Id = new DisplayId(1),
        Name = "Fake Display",
        Bounds = new DisplayRect(0, 0, 1920, 1080),
        UsableBounds = new DisplayRect(0, 0, 1920, 1080),
        ContentScale = 1,
        CurrentMode = new DisplayMode { Display = new DisplayId(1), Width = 1920, Height = 1080, PixelDensity = 1, RefreshRate = 60 },
        IsPrimary = true,
    };

    /// <summary>
    /// The mode <see cref="FakePlatform.Headless"/> reports; <see cref="HeadlessMode.NoSurface"/> by default. Under any
    /// headless mode, <see cref="FakePlatform.ShowMessageBox"/> returns <see cref="BrutalEngine.Core.ErrorKind.Unavailable"/>
    /// as the platform contract requires.
    /// </summary>
    /// <remarks>The platform rejects a value outside <see cref="HeadlessMode"/>.</remarks>
    public HeadlessMode Headless { get; init; } = HeadlessMode.NoSurface;

    /// <summary>
    /// The existing or creatable absolute directory under which the platform creates its fresh folder, normally the
    /// test's own temporary directory; <see langword="null"/> (the default) for <see cref="System.IO.Path.GetTempPath"/>.
    /// </summary>
    /// <remarks>The platform rejects an empty or relative path. Only the fresh folder is deleted at dispose, never this one.</remarks>
    public string? TemporaryRoot { get; init; }

    /// <summary>
    /// The displays <see cref="FakePlatform.Displays"/> lists, in order; one <see cref="DefaultDisplay"/> by default. May
    /// be empty. The platform copies the list when it is created and rejects a <see langword="null"/> list or entry.
    /// </summary>
    public IReadOnlyList<DisplayInfo> Displays { get; init; } = [DefaultDisplay];
}
