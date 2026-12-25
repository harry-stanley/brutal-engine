using System;
using System.Globalization;
using System.Numerics;
using BrutalEngine.Rendering2D;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// How a tile layer is drawn: whether it's visible, its offset, parallax, opacity and tint, and where it sorts among the
/// other things drawn (docs/design/tilemaps.md section 3).
/// </summary>
/// <remarks>
/// <para>
/// Start from <see cref="Default"/>, as in <c>TileLayerStyle.Default with { Opacity = 0.5f }</c>. <c>default</c> and
/// <c>new TileLayerStyle()</c> are an invisible layer with opacity 0, parallax 0 and a transparent tint, because a struct
/// can't have other defaults.
/// </para>
/// <para>
/// The style holds any value: setting a member checks nothing. <see cref="Tilemap.AddLayer"/> and the setter of
/// <see cref="TileLayer.Style"/> hold it to the limits given with the members, and throw an
/// <see cref="System.ArgumentOutOfRangeException"/> that names the member and the layer. An immutable value, safe to use from
/// any thread. No member allocates, except the generated <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct TileLayerStyle
{
    /// <summary>Gets the style a layer has when nothing else is asked for.</summary>
    /// <value>
    /// Visible, opacity 1, tint <c>0xFFFFFFFF</c> (white) and parallax (1, 1); no offset, the draw's render layer and order,
    /// and not y-sorted.
    /// </value>
    public static TileLayerStyle Default => new() { Visible = true, Parallax = Vector2.One, Opacity = 1, Tint = 0xFFFF_FFFF };

    /// <summary>Gets whether the layer is drawn.</summary>
    public bool Visible { get; init; }

    /// <summary>Gets how far the layer is moved from the map's origin, in texels; y points down.</summary>
    /// <value>Both components finite, with no other limit.</value>
    public Vector2 Offset { get; init; }

    /// <summary>Gets how far the layer moves with the map when the view scrolls, on each axis.</summary>
    /// <value>
    /// Factors: 1 moves with the map and 0 stays with the view. Negative ones and ones above 1 are allowed; both components
    /// are finite.
    /// </value>
    public Vector2 Parallax { get; init; }

    /// <summary>Gets how opaque the layer is.</summary>
    /// <value>0 (invisible) to 1. It multiplies the alpha of <see cref="Tint"/>.</value>
    public float Opacity { get; init; }

    /// <summary>Gets the colour the layer's tiles are multiplied by.</summary>
    /// <value><c>0xRRGGBBAA</c>, in sRGB with straight alpha.</value>
    public uint Tint { get; init; }

    /// <summary>Gets the render layer the tile layer is drawn in.</summary>
    /// <value>A render layer, or <see langword="null"/> for the one the map is drawn in.</value>
    public RenderLayer? Layer { get; init; }

    /// <summary>Gets the layer's place among what is drawn in the same render layer; higher is in front.</summary>
    /// <value>An order, or <see langword="null"/> for the order the map is drawn at plus the layer's index.</value>
    public short? Order { get; init; }

    /// <summary>Gets whether the layer's cells are sorted by their y one by one, together with sprites.</summary>
    public bool YSort { get; init; }

    /// <summary>Checks the offset, the parallax and the opacity; the other members can't be wrong.</summary>
    /// <param name="layer">The layer's name; a message shows at most 64 characters of it.</param>
    /// <param name="parameter">What the public method that takes the style calls its parameter.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A member is outside what its documentation allows. The message names it and the layer.
    /// </exception>
    internal void Validate(string layer, string parameter)
    {
        CheckFinite(Offset, nameof(Offset), layer, parameter);
        CheckFinite(Parallax, nameof(Parallax), layer, parameter);

        // Asks for what is allowed, so that NaN, which is neither below 0 nor above 1, is refused too.
        if (Opacity is not (>= 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(
                parameter,
                string.Create(CultureInfo.InvariantCulture, $"layer '{TileLayerOptions.Shown(layer)}': TileLayerStyle.{nameof(Opacity)} is {Opacity}, expected 0 to 1"));
        }
    }

    private static void CheckFinite(Vector2 value, string member, string layer, string parameter)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y))
        {
            throw new ArgumentOutOfRangeException(
                parameter,
                string.Create(CultureInfo.InvariantCulture, $"layer '{TileLayerOptions.Shown(layer)}': TileLayerStyle.{member} is ({value.X}, {value.Y}), expected finite numbers"));
        }
    }
}
