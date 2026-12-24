using System;
using System.Collections.Generic;
using System.Globalization;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Graphics;

namespace BrutalEngine.Tilemaps.Internal;

/// <summary>
/// The grid that cuts a tileset's texture into tiles, worked out from options that passed every check
/// (docs/design/tilemaps.md section 2).
/// </summary>
/// <param name="Columns">How many tiles a row has, at least 1. The last row can have fewer.</param>
/// <param name="TileCount">How many tiles there are, 1 to 65,536.</param>
/// <remarks>
/// The ranges are those of a grid from <see cref="Resolve"/>; <c>default</c> has no tiles. An immutable value, safe to use
/// from any thread.
/// </remarks>
internal readonly record struct TilesetGrid(int Columns, int TileCount)
{
    private const int MaxNameLength = 256;
    private const int MaxTexels = 4_096;
    private const int MaxTileCount = 65_536;
    private const int MaxOffset = 65_536;
    private const int MaxFrames = 1_024;
    private const int MaxDurationMs = 86_400_000;

    /// <summary>Checks a tileset's options and works out its grid.</summary>
    /// <param name="options">The options. Nothing of them is kept or changed.</param>
    /// <returns>The grid, with <see cref="TilesetOptions.Columns"/> and <see cref="TilesetOptions.TileCount"/> filled in.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A number is outside its range, whatever the texture's size is. For the tile of a definition or of a frame, the range
    /// is that of the tileset's tiles.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The name is <see langword="null"/>, empty or too long; the texture is <see langword="null"/> or has another format;
    /// the grid doesn't fit the texture, or has more than 65,536 tiles and no count is given; the list of definitions, one
    /// of them, its class or one of its lists is <see langword="null"/>; or two definitions describe the same tile.
    /// </exception>
    /// <remarks>
    /// <para>
    /// The members are checked in the order in which <see cref="TilesetOptions"/> declares them, the definitions one after
    /// the other and each in the order of <see cref="TileDefinition"/>, and the first mistake is thrown. That the grid has
    /// room for one tile is checked before <see cref="TilesetOptions.Columns"/>. The message names the tileset, the member
    /// and, in <see cref="TilesetOptions.Tiles"/>, its index.
    /// </para>
    /// <para>
    /// <see cref="TilesetOptions.TextureHandle"/>, <see cref="TileDefinition.Properties"/> and the shapes in
    /// <see cref="TileDefinition.Collision"/> aren't read. Each other list is read once: its count, then its items by index
    /// up to that count. What a list throws comes out as it is. A caller that keeps the definitions copies the lists first
    /// and has the copies checked, because a list can hold something else when it's read again.
    /// </para>
    /// <para>Any thread. Allocates to find tiles that are described twice, and for an exception.</para>
    /// </remarks>
    internal static TilesetGrid Resolve(TilesetOptions options)
    {
        if (string.IsNullOrEmpty(options.Name))
        {
            throw new ArgumentException("TilesetOptions.Name is null or empty, expected 1 to 256 characters", nameof(options));
        }

        if (options.Name.Length > MaxNameLength)
        {
            throw Invalid(options, $"Name has {options.Name.Length} characters, expected 1 to {MaxNameLength}");
        }

        if (options.Texture is null)
        {
            throw Invalid(options, $"Texture is null");
        }

        if (options.Texture.Format != TextureFormat.Rgba8UnormSrgb)
        {
            throw Invalid(options, $"Texture has the format {options.Texture.Format}, expected {TextureFormat.Rgba8UnormSrgb}");
        }

        CheckRange(options, nameof(options.TileWidth), options.TileWidth, 1, MaxTexels);
        CheckRange(options, nameof(options.TileHeight), options.TileHeight, 1, MaxTexels);
        CheckRange(options, nameof(options.Margin), options.Margin, 0, MaxTexels);
        CheckRange(options, nameof(options.Spacing), options.Spacing, 0, MaxTexels);
        TilesetGrid grid = Cut(options, options.Texture);
        CheckRange(options, nameof(options.OffsetX), options.OffsetX, -MaxOffset, MaxOffset);
        CheckRange(options, nameof(options.OffsetY), options.OffsetY, -MaxOffset, MaxOffset);
        CheckDefinitions(options, grid.TileCount);
        return grid;
    }

    // The columns and the count. In long throughout: a texture's size and the columns can be any int.
    private static TilesetGrid Cut(TilesetOptions options, TextureAsset texture)
    {
        long fittingColumns = CountFitting(options, texture.Width, options.TileWidth);
        long fittingRows = CountFitting(options, texture.Height, options.TileHeight);
        if (fittingColumns < 1 || fittingRows < 1)
        {
            throw Invalid(options, $"TileWidth and TileHeight are {options.TileWidth} x {options.TileHeight} texels, but no tile of that size fits the texture of {texture.Width} x {texture.Height} texels with a margin of {options.Margin}");
        }

        if (options.Columns < 0)
        {
            throw OutOfRange(options, $"Columns is {options.Columns}, expected 1 or more, or 0 for as many as fit");
        }

        long columns = options.Columns == 0 ? fittingColumns : options.Columns;
        if (columns > fittingColumns)
        {
            throw Invalid(options, $"Columns is {columns}, so the last column ends at texel {EndOf(options, columns, options.TileWidth)}, but the texture is {texture.Width} texels wide");
        }

        if (options.TileCount is < 0 or > MaxTileCount)
        {
            throw OutOfRange(options, $"TileCount is {options.TileCount}, expected 1 to {MaxTileCount}, or 0 for every tile that fits");
        }

        long count = options.TileCount == 0 ? columns * fittingRows : options.TileCount;
        if (count > MaxTileCount)
        {
            throw Invalid(options, $"TileCount is 0 for every tile that fits, but {count} fit; give a count of 1 to {MaxTileCount}");
        }

        long rows = (count + columns - 1) / columns;
        if (rows > fittingRows)
        {
            throw Invalid(options, $"TileCount is {count}, so the last of {rows} rows ends at texel {EndOf(options, rows, options.TileHeight)}, but the texture is {texture.Height} texels high");
        }

        return new TilesetGrid((int)columns, (int)count);
    }

    // How many tiles fit an axis; below 1 when none does. The last one needs no spacing behind it.
    private static long CountFitting(TilesetOptions options, long texels, long tile) =>
        (texels - options.Margin + options.Spacing) / (tile + options.Spacing);

    // The texel at which the last of a number of tiles ends on an axis.
    private static long EndOf(TilesetOptions options, long tiles, long tile) =>
        options.Margin + (tiles * (tile + options.Spacing)) - options.Spacing;

    private static void CheckDefinitions(TilesetOptions options, int tileCount)
    {
        if (options.Tiles is null)
        {
            throw Invalid(options, $"Tiles is null, expected a list, empty for no definitions");
        }

        // The index of the definition of each tile described so far. A tile named twice ends the loop, so it never has more
        // entries than the tileset has tiles, however long the list is.
        Dictionary<int, int> described = [];
        int count = options.Tiles.Count;
        for (int i = 0; i < count; i++)
        {
            TileDefinition definition = options.Tiles[i];
            if (definition is null)
            {
                throw Invalid(options, $"Tiles[{i}] is null");
            }

            if (definition.Tile < 0 || definition.Tile >= tileCount)
            {
                throw OutOfRange(options, $"Tiles[{i}].Tile is {definition.Tile}, expected 0 to {tileCount - 1}");
            }

            if (!described.TryAdd(definition.Tile, i))
            {
                throw Invalid(options, $"Tiles[{i}].Tile is {definition.Tile}, which Tiles[{described[definition.Tile]}] describes already");
            }

            if (definition.Class is null)
            {
                throw Invalid(options, $"Tiles[{i}].Class is null, expected a text, empty for no class");
            }

            CheckFrames(options, i, definition.Frames, tileCount);
            if (definition.Collision is null)
            {
                throw Invalid(options, $"Tiles[{i}].Collision is null, expected a list, empty for a tile without shapes");
            }
        }
    }

    private static void CheckFrames(TilesetOptions options, int definition, IReadOnlyList<TileFrame> frames, int tileCount)
    {
        if (frames is null)
        {
            throw Invalid(options, $"Tiles[{definition}].Frames is null, expected a list, empty for a tile that isn't animated");
        }

        int count = frames.Count;
        if (count > MaxFrames)
        {
            throw OutOfRange(options, $"Tiles[{definition}].Frames has {count} frames, expected at most {MaxFrames}");
        }

        for (int i = 0; i < count; i++)
        {
            TileFrame frame = frames[i];
            if (frame.Tile < 0 || frame.Tile >= tileCount)
            {
                throw OutOfRange(options, $"Tiles[{definition}].Frames[{i}].Tile is {frame.Tile}, expected 0 to {tileCount - 1}");
            }

            if (frame.DurationMs is < 1 or > MaxDurationMs)
            {
                throw OutOfRange(options, $"Tiles[{definition}].Frames[{i}].DurationMs is {frame.DurationMs}, expected 1 to {MaxDurationMs}");
            }
        }
    }

    private static void CheckRange(TilesetOptions options, string member, int value, int lowest, int highest)
    {
        if (value < lowest || value > highest)
        {
            throw OutOfRange(options, $"{member} is {value}, expected {lowest} to {highest}");
        }
    }

    private static ArgumentException Invalid(TilesetOptions options, FormattableString problem) =>
        new(Message(options, problem), nameof(options));

    private static ArgumentOutOfRangeException OutOfRange(TilesetOptions options, FormattableString problem) =>
        new(nameof(options), Message(options, problem));

    // The problem starts with the member's name and holds no text from outside. The tileset's name is such text.
    private static string Message(TilesetOptions options, FormattableString problem) =>
        $"tileset '{TileLayerOptions.Shown(options.Name)}': TilesetOptions.{problem.ToString(CultureInfo.InvariantCulture)}";
}
