using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Tilemaps.Internal;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// One layer of a <see cref="Tilemap"/>: what its cells hold, and how it is drawn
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
/// was ever filled takes memory: 4 bytes for each of its cells, from <see cref="TilemapStorage.Allocator"/>, until the map is
/// disposed. No member allocates managed memory, except one that throws.
/// </para>
/// </remarks>
public sealed class TileLayer
{
    private readonly Tilemap _map;
    private readonly int _index;
    private readonly string _name;
    private readonly TileLayerKind _kind;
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
    /// <value><see cref="TileLayerKind.Tiles"/> or <see cref="TileLayerKind.IntGrid"/>.</value>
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

    /// <summary>Gets the layer's cells. Checks neither the thread, the map nor the kind.</summary>
    internal ChunkStore Cells { get; }

    /// <summary>Tells whether the layer has this name and this kind. Checks neither the thread nor the map.</summary>
    /// <param name="name">The name, compared character by character.</param>
    /// <param name="kind">The kind.</param>
    /// <returns><see langword="true"/> when both are the layer's.</returns>
    internal bool Matches(ReadOnlySpan<char> name, TileLayerKind kind) => _kind == kind && name.SequenceEqual(_name);
}
