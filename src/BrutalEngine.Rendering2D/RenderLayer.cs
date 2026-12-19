using System;
using System.Globalization;

namespace BrutalEngine.Rendering2D;

/// <summary>
/// One of the 64 2D render layers, by <see cref="Value"/> from 0 (the back-most) to 63 (the front-most).
/// </summary>
/// <remarks>
/// <para>
/// Stored in one byte, so a sprite can hold its layer in one byte. <c>default(RenderLayer)</c> is layer 0, the
/// back-most. A layer is an id only: any name for it is the game's own.
/// </para>
/// <para>
/// An immutable value: every member is safe to call from any thread, and none allocates except
/// <see cref="ToString"/>.
/// </para>
/// </remarks>
public readonly struct RenderLayer : IEquatable<RenderLayer>
{
    /// <summary>The number of layers: values run from 0 to <see cref="Count"/> - 1.</summary>
    internal const int Count = 64;

    private readonly byte _value;

    /// <summary>Creates the layer with the given value.</summary>
    /// <param name="value">The layer, from 0 (back-most) to 63 (front-most).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is below 0 or above 63.</exception>
    public RenderLayer(int value)
    {
        // The unsigned comparison rejects negative values too.
        if ((uint)value >= Count)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A render layer must be from 0 to 63.");
        }

        _value = (byte)value;
    }

    /// <summary>Gets the layer's value.</summary>
    /// <value>From 0 (back-most, the default) to 63 (front-most).</value>
    public int Value => _value;

    /// <summary>Compares two layers by value.</summary>
    /// <param name="other">The layer to compare with.</param>
    /// <returns><see langword="true"/> when both have the same <see cref="Value"/>.</returns>
    public bool Equals(RenderLayer other) => _value == other._value;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is RenderLayer other && Equals(other);

    /// <summary>Returns a hash code that agrees with <see cref="Equals(RenderLayer)"/>.</summary>
    /// <returns>The layer's <see cref="Value"/>.</returns>
    public override int GetHashCode() => _value;

    /// <summary>Returns <c>RenderLayer(value)</c>, for example <c>RenderLayer(3)</c>, in the invariant culture.</summary>
    /// <returns>A diagnostic string. Allocates.</returns>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"RenderLayer({_value})");

    /// <summary>Compares two layers for equality.</summary>
    /// <param name="left">The first layer.</param>
    /// <param name="right">The second layer.</param>
    /// <returns><see langword="true"/> when both have the same <see cref="Value"/>.</returns>
    public static bool operator ==(RenderLayer left, RenderLayer right) => left.Equals(right);

    /// <summary>Compares two layers for inequality.</summary>
    /// <param name="left">The first layer.</param>
    /// <param name="right">The second layer.</param>
    /// <returns><see langword="true"/> when their <see cref="Value"/>s differ.</returns>
    public static bool operator !=(RenderLayer left, RenderLayer right) => !left.Equals(right);
}
