using System;
using System.Globalization;
using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <summary>
/// A typed, generational handle to a loaded or loading asset: <typeparamref name="T"/> is the type of the object the
/// asset loads as, so a handle to a texture can't be used as a handle to an input map.
/// </summary>
/// <typeparam name="T">The type of the loaded object.</typeparam>
/// <remarks>
/// <para>
/// Only the asset database creates handles (<see cref="AssetDatabase.Load{T}(AssetId, AssetPriority)"/>). Code outside this
/// library can only make the null handle, <c>default(AssetHandle&lt;T&gt;)</c> (<see cref="IsNull"/>), which the database
/// never hands out. A handle is a non-owning value: copying one doesn't keep the asset loaded, and it isn't disposable
/// (docs/design/assets.md section 2).
/// </para>
/// <para>
/// 8 bytes with no managed reference in it, whatever <typeparamref name="T"/> is, so it satisfies the
/// <c>unmanaged</c> constraint and an ECS component can hold it.
/// </para>
/// <para>
/// This type is immutable and safe to use from any thread. No member allocates, except <see cref="ToString"/>.
/// </para>
/// </remarks>
public readonly struct AssetHandle<T> : IEquatable<AssetHandle<T>>
    where T : class
{
    /// <summary>Wraps the handle the database's allocator issued.</summary>
    /// <param name="value">The Core handle; <see cref="Handle.Null"/> makes the null handle.</param>
    internal AssetHandle(Handle value) => Value = value;

    /// <summary><see langword="true"/> for the null handle, <c>default(AssetHandle&lt;T&gt;)</c>, which names no asset.</summary>
    public bool IsNull => Value.IsNull;

    /// <summary>The Core handle this one wraps.</summary>
    internal Handle Value { get; }

    /// <summary>Compares two handles of the same asset type by slot index and generation.</summary>
    /// <param name="other">The handle to compare with.</param>
    /// <returns><see langword="true"/> if both have the same index and generation.</returns>
    public bool Equals(AssetHandle<T> other) => Value == other.Value;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is AssetHandle<T> other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => Value.GetHashCode();

    /// <summary>
    /// Returns <c>Asset&lt;TextureAsset&gt;(index:generation)</c> for a handle whose <typeparamref name="T"/> is
    /// <c>TextureAsset</c>, for example <c>Asset&lt;TextureAsset&gt;(3:1)</c>, or <c>Asset&lt;TextureAsset&gt;(null)</c>
    /// for the null handle. The type is written as its short name, <c>typeof(T).Name</c>, which has no namespace and
    /// is <c>List`1</c> for a generic type such as <c>List&lt;int&gt;</c>.
    /// </summary>
    /// <returns>A diagnostic string. Allocates.</returns>
    public override string ToString() => IsNull
        ? $"Asset<{typeof(T).Name}>(null)"
        : string.Create(CultureInfo.InvariantCulture, $"Asset<{typeof(T).Name}>({Value.Index}:{Value.Generation})");

    /// <summary>Compares two handles for equality (same index and generation).</summary>
    /// <param name="left">First handle.</param>
    /// <param name="right">Second handle.</param>
    /// <returns><see langword="true"/> if both are equal.</returns>
    public static bool operator ==(AssetHandle<T> left, AssetHandle<T> right) => left.Equals(right);

    /// <summary>Compares two handles for inequality.</summary>
    /// <param name="left">First handle.</param>
    /// <param name="right">Second handle.</param>
    /// <returns><see langword="true"/> if they differ.</returns>
    public static bool operator !=(AssetHandle<T> left, AssetHandle<T> right) => !left.Equals(right);
}
