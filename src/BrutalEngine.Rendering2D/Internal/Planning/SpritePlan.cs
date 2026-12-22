using System;

namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>What <see cref="SpritePlanner.Plan"/> decided for one view: which entries to draw, in which order and batches.</summary>
/// <param name="order">The packet indices of the kept entries, in draw order.</param>
/// <param name="batches">The batches that cover <paramref name="order"/>.</param>
/// <remarks>
/// A view of the scratch's memory: valid until the scratch plans again, grows or is disposed. Reading it allocates nothing.
/// </remarks>
internal readonly ref struct SpritePlan(ReadOnlySpan<uint> order, ReadOnlySpan<SpriteBatch> batches)
{
    /// <summary>The packet indices of the entries the view keeps, in draw order: one instance each.</summary>
    public ReadOnlySpan<uint> Order { get; } = order;

    /// <summary>
    /// The batches in draw order. Each starts where the one before it ends, and together they cover <see cref="Order"/>;
    /// neighbours differ in texture or material. Empty when the view keeps nothing.
    /// </summary>
    public ReadOnlySpan<SpriteBatch> Batches { get; } = batches;
}
