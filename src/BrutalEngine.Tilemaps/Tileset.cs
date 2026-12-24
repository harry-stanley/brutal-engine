using System;
using System.Globalization;
using System.Numerics;
using BrutalEngine.Assets;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Rendering2D;
using BrutalEngine.Tilemaps.Internal;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// A texture cut into tiles by a grid (docs/design/tilemaps.md section 2).
/// </summary>
/// <remarks>
/// <para>
/// A tile is named by its id in the tileset, 0 to <see cref="TileCount"/> - 1, counted row by row from the texture's
/// top-left corner. A lookup takes the same time however many tiles there are.
/// </para>
/// <para>
/// A tileset never changes, so any number of threads may read it at once. Only <see cref="Create"/> allocates, and the
/// exception for a tile that the tileset doesn't have.
/// </para>
/// </remarks>
public sealed class Tileset
{
    // The options have passed every check.
    private Tileset(TilesetOptions options, TilesetGrid grid)
    {
        Name = options.Name;
        TextureHandle = options.TextureHandle;
        Texture = options.TextureHandle.IsNull ? options.Texture : null;
        TextureWidth = options.Texture.Width;
        TextureHeight = options.Texture.Height;
        TileWidth = options.TileWidth;
        TileHeight = options.TileHeight;
        Columns = grid.Columns;
        TileCount = grid.TileCount;
        Margin = options.Margin;
        Spacing = options.Spacing;
        OffsetX = options.OffsetX;
        OffsetY = options.OffsetY;
    }

    /// <summary>Gets the tileset's name, for lookups and messages.</summary>
    /// <value>1 to 256 characters.</value>
    public string Name { get; }

    /// <summary>Gets the asset database's handle of the texture.</summary>
    /// <value>
    /// The handle from the options; the null handle when they had none, and <see cref="Texture"/> is the texture. The tileset
    /// doesn't keep the asset loaded.
    /// </value>
    public AssetHandle<TextureAsset> TextureHandle { get; }

    /// <summary>Gets the texture, when the game made it itself.</summary>
    /// <value>
    /// The texture from the options; <see langword="null"/> when they had a <see cref="TextureHandle"/>, because a reload
    /// replaces the object but not the handle. The tileset doesn't own it: the game keeps it alive while the tileset is
    /// used, and destroys it. Any thread may read the asset, but the graphics device takes its handles only on the device's
    /// owner thread.
    /// </value>
    public TextureAsset? Texture { get; }

    /// <summary>Gets the texture's width in texels, as it was when the tileset was made.</summary>
    /// <value>1 or more. The grid was checked against it, and <see cref="GetUv"/> divides by it.</value>
    public int TextureWidth { get; }

    /// <summary>Gets the texture's height in texels, as it was when the tileset was made.</summary>
    /// <value>1 or more. The grid was checked against it, and <see cref="GetUv"/> divides by it.</value>
    public int TextureHeight { get; }

    /// <summary>Gets how wide a tile is, in texels.</summary>
    /// <value>1 to 4,096.</value>
    public int TileWidth { get; }

    /// <summary>Gets how high a tile is, in texels.</summary>
    /// <value>1 to 4,096.</value>
    public int TileHeight { get; }

    /// <summary>Gets how many tiles a row has.</summary>
    /// <value>1 or more: the number from the options, or as many as fit the texture if they left it out.</value>
    public int Columns { get; }

    /// <summary>Gets how many tiles there are.</summary>
    /// <value>
    /// 1 to 65,536: the number from the options, or every tile of the rows that fit the texture if they left it out. The
    /// last row can have fewer than <see cref="Columns"/>.
    /// </value>
    public int TileCount { get; }

    /// <summary>Gets how far the first tile is from the texture's left and top edge, in texels.</summary>
    /// <value>0 to 4,096.</value>
    public int Margin { get; }

    /// <summary>Gets the gap between two neighbouring tiles, in texels, on both axes.</summary>
    /// <value>0 to 4,096.</value>
    public int Spacing { get; }

    /// <summary>Gets how far right of its cell a tile is drawn, in texels.</summary>
    /// <value>-65,536 to 65,536. A negative one is to the left.</value>
    public int OffsetX { get; }

    /// <summary>Gets how far below its cell a tile is drawn, in texels.</summary>
    /// <value>-65,536 to 65,536. A negative one is above.</value>
    public int OffsetY { get; }

    /// <summary>Makes a tileset.</summary>
    /// <param name="options">What to make it from. The limits are documented with the members.</param>
    /// <returns>The tileset. It doesn't keep the options or their list of definitions.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A number in the options is outside its range.</exception>
    /// <exception cref="ArgumentException">
    /// The name is <see langword="null"/>, empty or too long; the texture is <see langword="null"/> or has another format;
    /// the grid doesn't fit the texture, or has more than 65,536 tiles and no count is given; the list of definitions, one
    /// of them, its class or its list of frames is <see langword="null"/>; or two definitions describe the same tile.
    /// </exception>
    /// <remarks>
    /// <para>
    /// The options are checked member by member in the order in which <see cref="TilesetOptions"/> and
    /// <see cref="TileDefinition"/> declare them, one definition after the other. The first mistake is thrown, with a message
    /// that names the tileset, the member, and which definition it is. The collision shapes and the properties aren't
    /// checked. An exception that a list throws comes out as it is.
    /// </para>
    /// <para>
    /// Any thread, while no other one changes the lists. Allocates.
    /// </para>
    /// </remarks>
    public static Tileset Create(TilesetOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Tileset(options, TilesetGrid.Resolve(options));
    }

    /// <summary>Gets where a tile lies in its texture, in texels.</summary>
    /// <param name="tile">The tile's id, 0 to <see cref="TileCount"/> - 1.</param>
    /// <returns>The tile's rectangle, without margin and spacing. It lies inside the texture.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The tileset doesn't have the tile. The message names both.</exception>
    public TexelRect GetTexels(int tile)
    {
        CheckTile(tile);
        return new TexelRect(
            Margin + (tile % Columns * (TileWidth + Spacing)),
            Margin + (tile / Columns * (TileHeight + Spacing)),
            TileWidth,
            TileHeight);
    }

    /// <summary>Gets where a tile lies in its texture, in texture coordinates: 0 to 1 on both axes, y-down.</summary>
    /// <param name="tile">The tile's id, 0 to <see cref="TileCount"/> - 1.</param>
    /// <returns>
    /// The rectangle of <see cref="GetTexels"/>, divided by <see cref="TextureWidth"/> and <see cref="TextureHeight"/>.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">The tileset doesn't have the tile. The message names both.</exception>
    /// <remarks>
    /// <para>
    /// Each of the four edges is the exact quotient, rounded once to the nearest <see cref="float"/>, so two tiles that touch
    /// have the same edge between them. The rectangle keeps the differences of these edges, its width and height, and
    /// <see cref="Rect2D.MaxX"/> and <see cref="Rect2D.MaxY"/> add them again. That sum can be one step of
    /// <see cref="float"/> beside the next tile's <see cref="Rect2D.X"/> or <see cref="Rect2D.Y"/>. It's equal in a texture
    /// whose size is a power of two, and exactly 1 for a tile that ends at the texture's edge.
    /// </para>
    /// <para>This is so for sizes up to 16,777,216 texels, which is far more than graphics devices allow.</para>
    /// </remarks>
    public Rect2D GetUv(int tile)
    {
        TexelRect texels = GetTexels(tile);
        return Rect2D.FromMinMax(
            new Vector2(Edge(texels.X, TextureWidth), Edge(texels.Y, TextureHeight)),
            new Vector2(Edge(texels.X + texels.Width, TextureWidth), Edge(texels.Y + texels.Height, TextureHeight)));
    }

    private static float Edge(int texel, int size) => (float)((double)texel / size);

    private void CheckTile(int tile)
    {
        // The cast sends a negative tile above the count.
        if ((uint)tile >= (uint)TileCount)
        {
            throw OutOfRange(tile);
        }
    }

    private ArgumentOutOfRangeException OutOfRange(int tile) => new(
        nameof(tile),
        string.Create(
            CultureInfo.InvariantCulture,
            $"tileset '{TileLayerOptions.Shown(Name)}': tile is {tile}, expected 0 to {TileCount - 1} (the tileset has {TileCount} tiles)"));
}
