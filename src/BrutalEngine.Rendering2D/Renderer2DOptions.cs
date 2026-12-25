using System;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D;

/// <summary>
/// The settings of a <see cref="Renderer2D"/>: the device it draws with, its logger and allocator, and how much one frame may
/// draw (docs/design/rendering2d.md, section 1).
/// </summary>
/// <remarks>
/// An immutable record that any thread may read; the device it names stays bound to its own thread. Setting a property
/// checks nothing: <see cref="Renderer2D.Create"/> checks the ranges in the property docs before it allocates anything.
/// </remarks>
public sealed record Renderer2DOptions
{
    /// <summary>The graphics device to draw with. Not owned: it must outlive the renderer.</summary>
    /// <value>Required; must not be <see langword="null"/>. Its owner thread becomes the renderer's.</value>
    public required GraphicsDevice Device { get; init; }

    /// <summary>
    /// The logger of the renderer's messages, which go to its <c>Rendering2D</c> category. Not owned: it must outlive
    /// the renderer.
    /// </summary>
    /// <value>Required; must not be <see langword="null"/>.</value>
    /// <remarks>
    /// The category is made with the renderer. So far one message goes to it: the warning that a
    /// <see cref="Materials.MaterialSet2D"/> without a logger of its own was disposed with its renderer.
    /// </remarks>
    public required Logger Logger { get; init; }

    /// <summary>The allocator the renderer's unmanaged memory comes from. Not owned: it must outlive the renderer.</summary>
    /// <value><see langword="null"/> by default, meaning a <see cref="HeapAllocator"/> of the renderer's own.</value>
    public INativeAllocator? Allocator { get; init; }

    /// <summary>The number of sprites one frame has room to draw, counted over all of its views together.</summary>
    /// <value>262,144 by default; from 1 to 16,777,216.</value>
    /// <remarks>
    /// Each one costs 28 bytes of unmanaged memory for as long as the renderer lives, drawn or not: 7 MiB at the default
    /// and 448 MiB at the largest value.
    /// </remarks>
    public int MaxInstancesPerFrame { get; init; } = 262_144;

    /// <summary>The number of views one frame has room to draw.</summary>
    /// <value>32 by default; from 1 to 256.</value>
    /// <remarks>
    /// Each one costs about 300 bytes of managed memory for as long as the renderer lives, drawn or not.
    /// </remarks>
    public int MaxViews { get; init; } = 32;

    /// <summary>How the built-in sprite material samples its textures.</summary>
    /// <value><see cref="Filter.Nearest"/> by default; must be a defined value.</value>
    public Filter SpriteFilter { get; init; } = Filter.Nearest;

    /// <summary>Throws if an option is missing or outside its documented range; returns normally otherwise.</summary>
    /// <remarks>Reads no member of the device, so any thread may call it.</remarks>
    /// <exception cref="ArgumentNullException">
    /// <see cref="Device"/> or <see cref="Logger"/> is <see langword="null"/>. The message names the option.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="MaxInstancesPerFrame"/> or <see cref="MaxViews"/> is outside its range, or <see cref="SpriteFilter"/>
    /// isn't a defined value. The message names the option and
    /// <see cref="ArgumentOutOfRangeException.ActualValue"/> is its value.
    /// </exception>
    internal void Validate()
    {
        const string Parameter = "options";
        if (Device is null)
        {
            throw new ArgumentNullException(Parameter, "Renderer2DOptions.Device must not be null.");
        }

        if (Logger is null)
        {
            throw new ArgumentNullException(Parameter, "Renderer2DOptions.Logger must not be null.");
        }

        if (MaxInstancesPerFrame is < 1 or > 16_777_216)
        {
            throw new ArgumentOutOfRangeException(
                Parameter, MaxInstancesPerFrame, "Renderer2DOptions.MaxInstancesPerFrame must be from 1 to 16,777,216.");
        }

        if (MaxViews is < 1 or > 256)
        {
            throw new ArgumentOutOfRangeException(Parameter, MaxViews, "Renderer2DOptions.MaxViews must be from 1 to 256.");
        }

        if (SpriteFilter is not (Filter.Nearest or Filter.Linear))
        {
            throw new ArgumentOutOfRangeException(
                Parameter, SpriteFilter, "Renderer2DOptions.SpriteFilter must be Filter.Nearest or Filter.Linear.");
        }
    }
}
