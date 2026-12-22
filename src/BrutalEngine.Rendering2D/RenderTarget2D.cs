using System;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D;

/// <summary>What a <see cref="RenderView2D"/> draws into: the image a swapchain shows in its window.</summary>
/// <remarks>
/// <para>
/// Make one with <see cref="Swapchain"/>. <c>default(RenderTarget2D)</c> is no target. The value names the swapchain and
/// doesn't keep it alive; nothing here asks a device whether it still exists.
/// </para>
/// <para>
/// An immutable value: every member is safe to call from any thread, and none allocates, except <see cref="ToString"/> and
/// the exception when one throws.
/// </para>
/// </remarks>
public readonly struct RenderTarget2D : IEquatable<RenderTarget2D>
{
    private readonly SwapchainHandle _swapchain;

    private RenderTarget2D(SwapchainHandle swapchain) => _swapchain = swapchain;

    /// <summary>Gets a value indicating whether the target is a swapchain.</summary>
    /// <value><see langword="false"/> only for <c>default(RenderTarget2D)</c>.</value>
    public bool IsSwapchain => !_swapchain.IsNull;

    /// <summary>Gets the swapchain to draw into.</summary>
    /// <value>Never the null handle.</value>
    /// <exception cref="InvalidOperationException"><see cref="IsSwapchain"/> is <see langword="false"/>.</exception>
    public SwapchainHandle SwapchainHandle =>
        IsSwapchain ? _swapchain : throw new InvalidOperationException("The render target isn't a swapchain. Make one with RenderTarget2D.Swapchain.");

    /// <summary>Makes a target of a swapchain: a view with it draws into the image acquired for the frame.</summary>
    /// <param name="swapchain">The swapchain.</param>
    /// <returns>The target.</returns>
    /// <exception cref="ArgumentException"><paramref name="swapchain"/> is the null handle.</exception>
    public static RenderTarget2D Swapchain(SwapchainHandle swapchain) =>
        swapchain.IsNull ? throw new ArgumentException("A render target needs a swapchain, not the null handle.", nameof(swapchain)) : new(swapchain);

    /// <summary>Compares two targets.</summary>
    /// <param name="other">The target to compare with.</param>
    /// <returns><see langword="true"/> when both name the same swapchain, or both are no target.</returns>
    public bool Equals(RenderTarget2D other) => _swapchain == other._swapchain;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is RenderTarget2D other && Equals(other);

    /// <summary>Returns a hash code that agrees with <see cref="Equals(RenderTarget2D)"/>.</summary>
    /// <returns>The hash code of the swapchain's handle.</returns>
    public override int GetHashCode() => _swapchain.GetHashCode();

    /// <summary>Returns the target's swapchain, as <c>RenderTarget2D(Swapchain(2:1))</c>, or <c>RenderTarget2D(none)</c>.</summary>
    /// <returns>A diagnostic string. Allocates.</returns>
    public override string ToString() => IsSwapchain ? $"RenderTarget2D({_swapchain})" : "RenderTarget2D(none)";

    /// <summary>Compares two targets for equality.</summary>
    /// <param name="left">The first target.</param>
    /// <param name="right">The second target.</param>
    /// <returns><see langword="true"/> when <see cref="Equals(RenderTarget2D)"/> is.</returns>
    public static bool operator ==(RenderTarget2D left, RenderTarget2D right) => left.Equals(right);

    /// <summary>Compares two targets for inequality.</summary>
    /// <param name="left">The first target.</param>
    /// <param name="right">The second target.</param>
    /// <returns><see langword="true"/> when <see cref="Equals(RenderTarget2D)"/> is <see langword="false"/>.</returns>
    public static bool operator !=(RenderTarget2D left, RenderTarget2D right) => !left.Equals(right);
}
