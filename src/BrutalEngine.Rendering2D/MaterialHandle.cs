using System;
using System.Globalization;

namespace BrutalEngine.Rendering2D;

/// <summary>An opaque reference to a 2D material, the value that says which material draws something.</summary>
/// <remarks>
/// <para>
/// One 32-bit value: bits 0-15 hold a slot index and bits 16-31 the slot's generation. Index 0 with generation 0,
/// <c>default(MaterialHandle)</c>, is the built-in sprite material (<see cref="IsDefault"/>). Any other value,
/// index 0 with a non-zero generation included, is not the default. Code outside this library can only make
/// <c>default(MaterialHandle)</c>; every other handle comes from a <see cref="Materials.MaterialSet2D"/>, which gives each
/// of its materials one.
/// </para>
/// <para>
/// Equality compares the whole value. An immutable value: every member is safe to call from any thread, and none
/// allocates except <see cref="ToString"/>.
/// </para>
/// </remarks>
public readonly struct MaterialHandle : IEquatable<MaterialHandle>
{
    private readonly uint _value;

    /// <summary>Creates a handle from a slot index and the slot's generation.</summary>
    /// <param name="index">The slot index, stored in bits 0-15.</param>
    /// <param name="generation">The slot's generation, stored in bits 16-31.</param>
    internal MaterialHandle(ushort index, ushort generation) => _value = ((uint)generation << 16) | index;

    /// <summary>
    /// Gets a value indicating whether this is <c>default(MaterialHandle)</c>, the built-in sprite material: index 0
    /// with generation 0.
    /// </summary>
    /// <value><see langword="true"/> only for the all-zero value.</value>
    public bool IsDefault => _value == 0;

    /// <summary>Gets the slot index, bits 0-15.</summary>
    internal ushort Index => (ushort)_value;

    /// <summary>Gets the slot's generation, bits 16-31.</summary>
    internal ushort Generation => (ushort)(_value >> 16);

    /// <summary>Compares two handles by their whole value.</summary>
    /// <param name="other">The handle to compare with.</param>
    /// <returns><see langword="true"/> when both have the same index and generation.</returns>
    public bool Equals(MaterialHandle other) => _value == other._value;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is MaterialHandle other && Equals(other);

    /// <summary>Returns a hash code that agrees with <see cref="Equals(MaterialHandle)"/>.</summary>
    /// <returns>The packed 32-bit value, reinterpreted as an <see cref="int"/>.</returns>
    public override int GetHashCode() => unchecked((int)_value);

    /// <summary>
    /// Returns <c>MaterialHandle(default)</c> for the default handle, otherwise <c>MaterialHandle(index:generation)</c>,
    /// for example <c>MaterialHandle(3:1)</c>, in the invariant culture.
    /// </summary>
    /// <returns>A diagnostic string. Allocates.</returns>
    public override string ToString() => IsDefault
        ? "MaterialHandle(default)"
        : string.Create(CultureInfo.InvariantCulture, $"MaterialHandle({Index}:{Generation})");

    /// <summary>Compares two handles for equality.</summary>
    /// <param name="left">The first handle.</param>
    /// <param name="right">The second handle.</param>
    /// <returns><see langword="true"/> when both have the same index and generation.</returns>
    public static bool operator ==(MaterialHandle left, MaterialHandle right) => left.Equals(right);

    /// <summary>Compares two handles for inequality.</summary>
    /// <param name="left">The first handle.</param>
    /// <param name="right">The second handle.</param>
    /// <returns><see langword="true"/> when their index or generation differs.</returns>
    public static bool operator !=(MaterialHandle left, MaterialHandle right) => !left.Equals(right);
}
