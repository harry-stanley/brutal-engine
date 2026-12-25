using System;

namespace BrutalEngine.Assets;

/// <summary>
/// Names an asset by its id, for a component's field, a material or a scene that refers to one (docs/design/assets.md
/// section 1, "References from scenes and code"). <typeparamref name="T"/> is the type of the object the asset loads as.
/// </summary>
/// <typeparam name="T">The type of the loaded object.</typeparam>
/// <remarks>
/// <para>
/// A reference means the same asset in every run, which an <see cref="AssetHandle{T}"/> doesn't. It is only a name: making
/// or copying one loads nothing, and it doesn't keep the asset loaded. Nothing checks here that there is such an asset, or
/// that it loads as a <typeparamref name="T"/>.
/// </para>
/// <para>
/// 16 bytes with no managed reference in it, whatever <typeparamref name="T"/> is, so it satisfies the <c>unmanaged</c>
/// constraint and an ECS component can hold it.
/// </para>
/// <para>
/// This type is immutable and safe to use from any thread. No member allocates, except <see cref="ToString"/>.
/// </para>
/// </remarks>
public readonly struct AssetRef<T> : IEquatable<AssetRef<T>>
    where T : class
{
    /// <summary>Creates a reference to the asset with an id.</summary>
    /// <param name="id">The id; <c>default(AssetId)</c> makes the none reference.</param>
    public AssetRef(AssetId id) => Id = id;

    /// <summary>The asset's id; <c>default(AssetId)</c> for the none reference.</summary>
    public AssetId Id { get; }

    /// <summary><see langword="true"/> for the none reference, <c>default(AssetRef&lt;T&gt;)</c>, which names no asset.</summary>
    public bool IsNone => Id.IsNone;

    /// <summary>Compares two references of the same asset type by their ids.</summary>
    /// <param name="other">The reference to compare with.</param>
    /// <returns><see langword="true"/> if both have the same id.</returns>
    public bool Equals(AssetRef<T> other) => Id == other.Id;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is AssetRef<T> other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => Id.GetHashCode();

    /// <summary>
    /// Returns <c>AssetRef&lt;TextureAsset&gt;(0f8fad5b-d9cb-469f-a165-70867728950e)</c> for a reference whose
    /// <typeparamref name="T"/> is <c>TextureAsset</c>, or <c>AssetRef&lt;TextureAsset&gt;(none)</c> for the none reference.
    /// The type is written as its short name, <c>typeof(T).Name</c>, as <see cref="AssetHandle{T}.ToString"/> does.
    /// </summary>
    /// <returns>A diagnostic string. Allocates.</returns>
    public override string ToString() => $"AssetRef<{typeof(T).Name}>({(IsNone ? "none" : Id.ToString())})";

    /// <summary>Compares two references for equality (same id).</summary>
    /// <param name="left">First reference.</param>
    /// <param name="right">Second reference.</param>
    /// <returns><see langword="true"/> if both are equal.</returns>
    public static bool operator ==(AssetRef<T> left, AssetRef<T> right) => left.Equals(right);

    /// <summary>Compares two references for inequality.</summary>
    /// <param name="left">First reference.</param>
    /// <param name="right">Second reference.</param>
    /// <returns><see langword="true"/> if they differ.</returns>
    public static bool operator !=(AssetRef<T> left, AssetRef<T> right) => !left.Equals(right);
}
