using System;
using System.Globalization;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Rendering2D;

/// <summary>
/// The settings of a 2D frame packet: where its memory comes from, how many entries it starts with and may grow to, and
/// its name for messages (docs/design/rendering2d.md, section 7).
/// </summary>
/// <remarks>
/// An immutable record, safe to share between threads. Setting a property checks nothing: the ranges in the property
/// docs are the ones the frame packet is to check when it's created from these options.
/// </remarks>
public sealed record FramePacket2DOptions
{
    /// <summary>The largest <see cref="MaxCapacity"/> allowed: 16,777,216 entries.</summary>
    internal const int MaxCapacityLimit = 1 << 24;

    /// <summary>The longest <see cref="Name"/> allowed, in characters.</summary>
    internal const int MaxNameLength = 64;

    /// <summary>The allocator the packet's entries come from. Not owned: it must outlive the packet.</summary>
    /// <value><see langword="null"/> by default, meaning the packet is to use a <see cref="HeapAllocator"/>.</value>
    public INativeAllocator? Allocator { get; init; }

    /// <summary>
    /// The number of sprites the packet has room for when it's created. Retained draws have no room of their own yet: it is
    /// made for the first one.
    /// </summary>
    /// <value>1,024 by default; from 1 to <see cref="MaxCapacity"/>.</value>
    public int InitialCapacity { get; init; } = 1024;

    /// <summary>The number of entries the packet may hold, sprites and retained draws together.</summary>
    /// <value>1,048,576 by default; from 1 to 16,777,216.</value>
    public int MaxCapacity { get; init; } = 1 << 20;

    /// <summary>The packet's name, used in messages.</summary>
    /// <value>
    /// <c>Packet</c> by default; from 1 to 64 characters (UTF-16 code units, as <see cref="string.Length"/> counts
    /// them). Must not be <see langword="null"/>.
    /// </value>
    public string Name { get; init; } = "Packet";

    /// <summary>
    /// Throws if an option is outside its documented range; returns normally otherwise. The checks run in the order
    /// <see cref="MaxCapacity"/>, <see cref="InitialCapacity"/>, <see cref="Name"/>, so the first one broken is named.
    /// </summary>
    /// <remarks>Allocates only when it throws. Safe to call from any thread.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="MaxCapacity"/> is outside 1 to 16,777,216, or <see cref="InitialCapacity"/> is outside 1 to
    /// <see cref="MaxCapacity"/>. The message names the option and <see cref="ArgumentOutOfRangeException.ActualValue"/>
    /// is its value.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <see cref="Name"/> is <see langword="null"/>, empty or longer than 64 characters. The message names the option.
    /// </exception>
    internal void Validate()
    {
        const string Parameter = "options";
        if (MaxCapacity is < 1 or > MaxCapacityLimit)
        {
            throw new ArgumentOutOfRangeException(
                Parameter, MaxCapacity, "FramePacket2DOptions.MaxCapacity must be from 1 to 16,777,216.");
        }

        if (InitialCapacity < 1 || InitialCapacity > MaxCapacity)
        {
            throw new ArgumentOutOfRangeException(
                Parameter,
                InitialCapacity,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"FramePacket2DOptions.InitialCapacity must be from 1 to MaxCapacity ({MaxCapacity})."));
        }

        if (string.IsNullOrEmpty(Name) || Name.Length > MaxNameLength)
        {
            throw new ArgumentException(
                "FramePacket2DOptions.Name must not be null and must be from 1 to 64 characters long.", Parameter);
        }
    }
}
