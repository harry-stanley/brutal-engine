using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>
/// One draw of a view: a run of sprites that share a texture and a material, or a retained draw (docs/design/rendering2d.md,
/// section 4, "What breaks a batch").
/// </summary>
/// <param name="FirstInstance">
/// For sprites, the place in the view's draw order of the first one. For a retained draw, its index among the packet's
/// retained draws.
/// </param>
/// <param name="Count">
/// The number of sprites, at least 1. 0 for a retained draw, which draws none of the view's instances: its batch holds its own.
/// </param>
/// <param name="Texture">The texture view of every instance. The null handle is kept as it is.</param>
/// <param name="Material">The material of every instance.</param>
/// <param name="Kind">What the batch draws.</param>
/// <remarks>Unmanaged plain data, so batches live in the planner's scratch.</remarks>
internal readonly record struct SpriteBatch(
    int FirstInstance, int Count, TextureViewHandle Texture, MaterialHandle Material, BatchKind Kind);
