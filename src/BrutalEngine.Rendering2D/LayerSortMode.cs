namespace BrutalEngine.Rendering2D;

/// <summary>How the sprites of one render layer are ordered among those with the same order value.</summary>
/// <remarks>
/// <para>
/// A layer's mode only decides the order inside that layer, after each sprite's order value: the order of the layers
/// themselves comes from their <see cref="RenderLayer"/> values. <see cref="Batched"/> is
/// <c>default(LayerSortMode)</c>. <see cref="Renderer2D.SetLayerSort"/> sets it, and the renderer's sort reads it.
/// </para>
/// <para>The values are fixed: new members are only ever added, never renumbered.</para>
/// </remarks>
public enum LayerSortMode
{
    /// <summary>
    /// The default (value 0): sprites are grouped by material and texture, so they draw in as few batches as
    /// possible.
    /// </summary>
    Batched = 0,

    /// <summary>Sprites draw in the order they were submitted: the painter's order.</summary>
    Submission = 1,

    /// <summary>Sprites draw by their pivot's world y, larger y (lower on the screen, y-down) later and so in front.</summary>
    YSort = 2,
}
