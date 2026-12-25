using System;
using System.Globalization;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Tilemaps.Internal;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// One layer of a <see cref="Tilemap"/>: its cells, each with a tile or a whole number, and how it is drawn
/// (docs/design/tilemaps.md section 3). <see cref="Tilemap.AddLayer"/> makes one.
/// </summary>
/// <remarks>
/// <para>
/// A layer belongs to its map, and with it to the map's thread. Every member throws <see cref="WrongThreadException"/> on any
/// other thread, and checks that first. After <see cref="Tilemap.Dispose"/> every member throws
/// <see cref="ObjectDisposedException"/> for the map, whatever its arguments are.
/// </para>
/// <para>
/// The cells are kept in square chunks of <see cref="Tilemap.ChunkSize"/> cells on each side. Only a chunk in which a cell
/// was ever filled takes memory: 4 bytes for each of its cells, and a little more to find it by, from
/// <see cref="TilemapStorage.Allocator"/>, until the map is disposed. No member allocates managed memory, except one that
/// throws.
/// </para>
/// </remarks>
public sealed class TileLayer
{
    private readonly Tilemap _map;
    private readonly int _index;
    private readonly string _name;
    private readonly TileLayerKind _kind;

    // The cells that a bounded layer has; empty for one without bounds.
    private readonly TileRect _bounds;
    private TileLayerStyle _style;

    /// <summary>Makes a layer without any filled cell. Takes no memory from the allocator yet.</summary>
    /// <param name="map">The map. It adds the layer to its list and disposes <see cref="Cells"/>.</param>
    /// <param name="index">The layer's index in the map.</param>
    /// <param name="options">What to make it from, checked already.</param>
    /// <param name="allocator">Where the memory for the cells comes from.</param>
    /// <param name="chunkSize">How many cells a chunk has on each side.</param>
    internal TileLayer(Tilemap map, int index, TileLayerOptions options, INativeAllocator allocator, int chunkSize)
    {
        _map = map;
        _index = index;
        _name = options.Name;
        _kind = options.Kind;
        _bounds = options.Bounds;
        _style = options.Style;
        Cells = new ChunkStore(allocator, chunkSize, options.Name);
    }

    /// <summary>Gets the map that the layer belongs to.</summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    public Tilemap Map
    {
        get
        {
            _map.ThrowIfUnusable("TileLayer.Map");
            return _map;
        }
    }

    /// <summary>Gets the layer's index in its map. It never changes.</summary>
    /// <value>From 0, the layer at the back, and below <see cref="Tilemap.LayerCount"/>.</value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    public int Index
    {
        get
        {
            _map.ThrowIfUnusable("TileLayer.Index");
            return _index;
        }
    }

    /// <summary>Gets the layer's name. Other layers of the map can have the same one.</summary>
    /// <value>1 to 256 characters.</value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    public string Name
    {
        get
        {
            _map.ThrowIfUnusable("TileLayer.Name");
            return _name;
        }
    }

    /// <summary>Gets what the layer's cells hold.</summary>
    /// <value>
    /// <see cref="TileLayerKind.Tiles"/>, read with <see cref="GetTile"/>, or <see cref="TileLayerKind.IntGrid"/>, read with
    /// <see cref="GetValue"/>.
    /// </value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    public TileLayerKind Kind
    {
        get
        {
            _map.ThrowIfUnusable("TileLayer.Kind");
            return _kind;
        }
    }

    /// <summary>Gets whether the layer was made with bounds, <see cref="TileLayerOptions.Bounds"/>.</summary>
    /// <value>
    /// <see langword="false"/> for a layer that has every cell from -1,048,576 to 1,048,575 on both axes.
    /// </value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    public bool IsBounded
    {
        get
        {
            _map.ThrowIfUnusable("TileLayer.IsBounded");
            return !_bounds.IsEmpty;
        }
    }

    /// <summary>Gets the rectangle of cells that the layer covers.</summary>
    /// <value>
    /// For a layer with bounds the cells it has. For one without, the smallest rectangle around the chunks that take memory:
    /// it grows with them, and no cell outside it is filled. Empty, <c>default</c>, while there is no such chunk.
    /// </value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    public TileRect Bounds
    {
        get
        {
            _map.ThrowIfUnusable("TileLayer.Bounds");
            return _bounds.IsEmpty ? Cells.Extent : _bounds;
        }
    }

    /// <summary>Gets or sets how the layer is drawn.</summary>
    /// <value>At first <see cref="TileLayerOptions.Style"/>. The limits are documented with the members of the style.</value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A member of the new style is outside what its documentation allows. The message names it and the layer, and the layer
    /// keeps the old style.
    /// </exception>
    public TileLayerStyle Style
    {
        get
        {
            _map.ThrowIfUnusable("TileLayer.Style");
            return _style;
        }

        set
        {
            _map.ThrowIfUnusable("TileLayer.Style");
            value.Validate(_name, nameof(value));
            _style = value;
        }
    }

    /// <summary>Gets the layer's cells. Checks neither the thread, the map, the kind nor the bounds.</summary>
    internal ChunkStore Cells { get; }

    /// <summary>Tells whether the layer has a cell, filled or empty, so that it can be read.</summary>
    /// <param name="cell">The cell; any coordinates.</param>
    /// <returns>
    /// For a layer with bounds, whether the cell is in them; for one without, whether both coordinates are from -1,048,576 to
    /// 1,048,575.
    /// </returns>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    public bool Contains(TileCoord cell)
    {
        _map.ThrowIfUnusable("TileLayer.Contains");
        return HasCell(cell);
    }

    /// <summary>Reads a cell of a layer of tiles.</summary>
    /// <param name="cell">The cell. <see cref="Contains"/> tells whether the layer has it.</param>
    /// <returns>The cell's tile, or <see cref="TileCell.Empty"/> if it has none.</returns>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="Kind"/> isn't <see cref="TileLayerKind.Tiles"/>. This comes before the check of the cell.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The layer doesn't have the cell. The message names the layer, the cell and the cells that the layer has.
    /// </exception>
    public TileCell GetTile(TileCoord cell)
    {
        _map.ThrowIfUnusable("TileLayer.GetTile");
        CheckRead(TileLayerKind.Tiles, cell);
        return TileCell.FromRawValue(Cells.Get(cell));
    }

    /// <summary>Reads a cell of a layer of whole numbers.</summary>
    /// <param name="cell">The cell. <see cref="Contains"/> tells whether the layer has it.</param>
    /// <returns>The cell's number, or 0 if it is empty.</returns>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="Kind"/> isn't <see cref="TileLayerKind.IntGrid"/>. This comes before the check of the cell.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The layer doesn't have the cell. The message names the layer, the cell and the cells that the layer has.
    /// </exception>
    public int GetValue(TileCoord cell)
    {
        _map.ThrowIfUnusable("TileLayer.GetValue");
        CheckRead(TileLayerKind.IntGrid, cell);
        return unchecked((int)Cells.Get(cell));
    }

    /// <summary>Tells whether the layer has this name and this kind. Checks neither the thread nor the map.</summary>
    /// <param name="name">The name, compared character by character.</param>
    /// <param name="kind">The kind.</param>
    /// <returns><see langword="true"/> when both are the layer's.</returns>
    internal bool Matches(ReadOnlySpan<char> name, TileLayerKind kind) => _kind == kind && name.SequenceEqual(_name);

    private bool HasCell(TileCoord cell) => _bounds.IsEmpty ? CellRange.Contains(cell) : _bounds.Contains(cell);

    private void CheckRead(TileLayerKind kind, TileCoord cell)
    {
        if (_kind != kind)
        {
            throw new InvalidOperationException(_kind == TileLayerKind.Tiles
                ? $"layer '{TileLayerOptions.Shown(_name)}' holds tiles, not whole numbers: read it with GetTile"
                : $"layer '{TileLayerOptions.Shown(_name)}' holds whole numbers, not tiles: read it with GetValue");
        }

        if (!HasCell(cell))
        {
            // For a layer without bounds the whole range, which its rectangle doesn't show.
            const int Side = CellRange.Max - CellRange.Min + 1;
            TileRect has = _bounds.IsEmpty ? new TileRect(CellRange.Min, CellRange.Min, Side, Side) : _bounds;
            throw new ArgumentOutOfRangeException(
                nameof(cell),
                string.Create(CultureInfo.InvariantCulture, $"layer '{TileLayerOptions.Shown(_name)}' doesn't have the cell ({cell.X}, {cell.Y}), only {has.Width} x {has.Height} cells from ({has.X}, {has.Y}) on"));
        }
    }
}
