using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>What <see cref="SpritePlanner.Plan"/> decided for one view: which entries to draw, in which order and batches.</summary>
/// <param name="sprites">The packet's sprites, which <see cref="WriteInstances"/> reads.</param>
/// <param name="order">The packet indices of the kept sprites, in draw order.</param>
/// <param name="batches">The batches that cover <paramref name="order"/>, and the kept retained draws among them.</param>
/// <param name="pixelsPerUnit">The virtual pixels per world unit the instances snap to, or 0 for no snapping.</param>
/// <remarks>
/// A view of the packet's entries and of the memory that holds the plan. <see cref="SpritePlanner.Plan"/> gives one over its
/// scratch, valid until the scratch plans again, grows or is disposed, and <see cref="FramePlan.GetPlan"/> one over the
/// frame's storage, valid until that plan changes. Either is valid only until the packet changes. No member allocates,
/// except the exception when one throws.
/// </remarks>
internal readonly ref struct SpritePlan(
    ReadOnlySpan<Sprite2D> sprites, ReadOnlySpan<uint> order, ReadOnlySpan<SpriteBatch> batches, double pixelsPerUnit)
{
    private readonly ReadOnlySpan<Sprite2D> _sprites = sprites;
    private readonly double _pixelsPerUnit = pixelsPerUnit;

    /// <summary>
    /// The packet indices of the sprites the view keeps, in draw order: one instance each. Retained draws are in
    /// <see cref="Batches"/> only.
    /// </summary>
    public ReadOnlySpan<uint> Order { get; } = order;

    /// <summary>
    /// The batches in draw order. Those of <see cref="BatchKind.Sprites"/> each start where the one before them ends, and
    /// together they cover <see cref="Order"/>; two in a row differ in texture or material. Each kept retained draw has one of
    /// <see cref="BatchKind.Retained"/>. Empty when the view keeps nothing.
    /// </summary>
    public ReadOnlySpan<SpriteBatch> Batches { get; } = batches;

    /// <summary>
    /// Writes one <see cref="SpriteInstance"/> per entry of <see cref="Order"/>, in that order and without gaps, so a batch's
    /// <see cref="SpriteBatch.FirstInstance"/> counts instances from the start of <paramref name="destination"/>. In
    /// <see cref="CameraScaling.PixelPerfect"/> the instances are snapped to the virtual pixels.
    /// </summary>
    /// <param name="destination">
    /// Room for at least <see cref="SpriteInstance.Size"/> bytes per entry; bytes past the instances stay as they are. It can
    /// be mapped GPU memory: it is only written, never read, and needs no alignment.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is too short. Nothing is written.</exception>
    public void WriteInstances(Span<byte> destination)
    {
        long needed = (long)Order.Length * SpriteInstance.Size;
        if (destination.Length < needed)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"The plan needs {needed} bytes, not {destination.Length}."), nameof(destination));
        }

        for (int i = 0; i < Order.Length; i++)
        {
            MemoryMarshal.Write(destination[(i * SpriteInstance.Size)..], SpriteInstance.Create(_sprites[(int)Order[i]], _pixelsPerUnit));
        }
    }
}
