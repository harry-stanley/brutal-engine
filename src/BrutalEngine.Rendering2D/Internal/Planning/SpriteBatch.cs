using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>
/// One draw of a view: a run of instances that share a texture and a material (docs/design/rendering2d.md, section 4,
/// "What breaks a batch").
/// </summary>
/// <param name="FirstInstance">The place in the view's draw order of the batch's first instance.</param>
/// <param name="Count">The number of instances, at least 1.</param>
/// <param name="Texture">The texture view of every instance. The null handle is kept as it is.</param>
/// <param name="Material">The material of every instance.</param>
/// <param name="Kind">What the batch draws.</param>
/// <remarks>Unmanaged plain data, so batches live in the planner's scratch.</remarks>
internal readonly record struct SpriteBatch(
    int FirstInstance, int Count, TextureViewHandle Texture, MaterialHandle Material, BatchKind Kind);
