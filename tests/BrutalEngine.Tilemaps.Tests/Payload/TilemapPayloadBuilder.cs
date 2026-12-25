using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace BrutalEngine.Tilemaps.Tests.Payload;

/// <summary>
/// Cooked map payloads (<c>TMAP</c>) for the tests: the reference writer, written from the tables in
/// docs/design/tilemaps.md, sections 7 and 8. It shares nothing with the readers under test. A new one is the note's
/// worked example.
/// </summary>
/// <remarks>
/// It works out the counts, the ranges and the text references, and writes every other value as given, so a test can give
/// a wrong one. What the layout has no place for throws <see cref="ArgumentException"/>, and an id in the wrong form
/// <see cref="FormatException"/>. The ranges of one table follow each other in the note's order of their owners: the
/// map's, then those of each table's records, table by table. An empty range and an empty text are 0, 0. A text is stored
/// once.
/// </remarks>
internal sealed record TilemapPayloadBuilder
{
    /// <summary>An id that is none.</summary>
    public const string NoId = "00000000-0000-0000-0000-000000000000";

    /// <summary>Bit 0: an LDtk world.</summary>
    public ushort Flags { get; init; }

    public ushort TileWidth { get; init; } = 16;

    public ushort TileHeight { get; init; } = 16;

    public uint BackgroundColor { get; init; }

    public Vector2 ParallaxOrigin { get; init; }

    /// <summary>A level's world. Ids are in their text form, whose order is that of the payload's bytes.</summary>
    public string TilesetSource { get; init; } = NoId;

    public IReadOnlyList<MapProperty> Properties { get; init; } = [];

    public IReadOnlyList<MapTileset> Tilesets { get; init; } = [new("0f8fad5b-d9cb-469f-a165-70867728950e", "ground", 2, 2)];

    public IReadOnlyList<MapLayer> Layers { get; init; } =
        [new("floor") { Flags = 3, Bounds = (0, 0, 2, 2), Chunks = [new(0, 0, [(1, 0, 0x0201_0001)])] }];

    public IReadOnlyList<MapLevel> Levels { get; init; } = [];

    /// <summary>Replaces bytes of a payload.</summary>
    /// <param name="payload">The payload to change.</param>
    /// <param name="offset">Where the value starts.</param>
    /// <param name="size">How many of its bytes to write, 1 to 4, the lowest first.</param>
    /// <param name="value">The value.</param>
    public static void Replace(byte[] payload, int offset, int size, uint value)
    {
        for (int i = 0; i < size; i++)
        {
            payload[offset + i] = (byte)(value >> (8 * i));
        }
    }

    /// <summary>The 8 bytes of a range's first record and count, or of a text's offset and length.</summary>
    public static byte[] Pair(uint first, uint second)
    {
        byte[] pair = new byte[8];
        Replace(pair, 0, 4, first);
        Replace(pair, 4, 4, second);
        return pair;
    }

    /// <summary>The payload, in the order of the note's table.</summary>
    public byte[] Build() => new Writer().Write(this);

    /// <summary>The bytes of one table, or of the header.</summary>
    private sealed class Table(int recordSize)
    {
        public List<byte> Bytes { get; } = [];

        /// <summary>The properties of this table's records, and where in the bytes each range of them stands.</summary>
        public List<(int At, Table Properties)> Owned { get; } = [];

        public int Count => Bytes.Count / recordSize;

        public Table U8(params ReadOnlySpan<byte> values)
        {
            Bytes.AddRange(values);
            return this;
        }

        public Table U16(params ReadOnlySpan<ushort> values)
        {
            foreach (ushort value in values)
            {
                U8((byte)value, (byte)(value >> 8));
            }

            return this;
        }

        public Table U32(params ReadOnlySpan<uint> values)
        {
            foreach (uint value in values)
            {
                U16((ushort)value, (ushort)(value >> 16));
            }

            return this;
        }

        public Table I32(params ReadOnlySpan<int> values)
        {
            foreach (int value in values)
            {
                U32(unchecked((uint)value));
            }

            return this;
        }

        public Table F32(params ReadOnlySpan<float> values)
        {
            foreach (float value in values)
            {
                I32(BitConverter.SingleToInt32Bits(value));
            }

            return this;
        }

        public Table F64(double value)
        {
            byte[] bytes = new byte[8];
            BinaryPrimitives.WriteDoubleLittleEndian(bytes, value);
            return U8(bytes);
        }

        public Table Id(string id) => U8(Guid.ParseExact(id, "D").ToByteArray(bigEndian: true));

        /// <summary>A range's first record and count, or a text's offset and length.</summary>
        public Table Pair((int First, int Count) pair) => I32(pair.First, pair.Count);

        /// <summary>A place for a range of properties, whose first one isn't known before all tables are.</summary>
        public Table Properties(Table properties)
        {
            Owned.Add((Bytes.Count, properties));
            return Pair((0, 0));
        }
    }

    private sealed class Writer
    {
        private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        private readonly Dictionary<string, (int Offset, int Length)> _texts = [];
        private readonly Table _tilesets = new(80);
        private readonly Table _tileInfos = new(40);
        private readonly Table _wangSets = new(32);
        private readonly Table _wangTiles = new(12);
        private readonly Table _frames = new(8);
        private readonly Table _layers = new(80);
        private readonly Table _chunks = new(4_112);
        private readonly Table _levels = new(64);
        private readonly Table _objects = new(64);
        private readonly Table _points = new(8);
        private readonly Table _properties = new(32);
        private readonly Table _strings = new(1);

        public byte[] Write(TilemapPayloadBuilder map)
        {
            Table properties = Properties(map.Properties);
            _ = AddAll(_tilesets, map.Tilesets, Add);
            _ = AddAll(_layers, map.Layers, Add);
            _ = AddAll(_levels, map.Levels, Add);

            // The map's are the first, so they start at 0, as those of an owner without any do.
            _properties.U8([.. properties.Bytes]);
            foreach (Table owner in (Table[])[_tilesets, _tileInfos, _wangSets, _layers, _levels, _objects])
            {
                foreach ((int at, Table owned) in owner.Owned.Where(range => range.Properties.Count > 0))
                {
                    byte[] pair = [.. new Table(8).Pair((_properties.Count, owned.Count)).Bytes];
                    pair.CopyTo(CollectionsMarshal.AsSpan(owner.Bytes)[at..]);
                    _properties.U8([.. owned.Bytes]);
                }
            }

            Table[] tables =
            [
                _tilesets, _tileInfos, _wangSets, _wangTiles, _frames, _layers, _chunks, _levels, _objects, _points, _properties, _strings,
            ];
            Table header = new Table(112)
                .U16(1, map.Flags)
                .U8(0, 0, 0, 5)
                .U16(map.TileWidth, map.TileHeight, 0, 0)
                .U32(map.BackgroundColor)
                .F32(map.ParallaxOrigin.X, map.ParallaxOrigin.Y)
                .U32(0)
                .Id(map.TilesetSource)
                .I32([.. tables.Select(table => table.Count)])
                .Pair((0, properties.Count))
                .U32(0, 0);
            return [.. header.Bytes, .. tables.SelectMany(table => table.Bytes)];
        }

        // One owner's properties, which are written before what else it owns, so that their texts are the first of its.
        private Table Properties(IReadOnlyList<MapProperty> properties)
        {
            Table table = new(32);
            foreach (MapProperty property in properties)
            {
                Add(table, property);
            }

            return table;
        }

        // One owner's records of a table, which are next to each other because nothing they own is in the same table.
        private static (int First, int Count) AddAll<T>(Table table, IReadOnlyList<T> records, Action<T> add)
        {
            int first = table.Count;
            foreach (T record in records)
            {
                add(record);
            }

            return records.Count == 0 ? (0, 0) : (first, records.Count);
        }

        private void Add(MapTileset tileset)
        {
            Table properties = Properties(tileset.Properties);
            (int First, int Count) tiles = AddAll(_tileInfos, tileset.Tiles, Add);
            (int First, int Count) wangSets = AddAll(_wangSets, tileset.WangSets, Add);
            _tilesets.Id(tileset.Texture)
                .Pair(Text(tileset.Name))
                .U32(tileset.TileCount, tileset.Columns)
                .U16(tileset.TileWidth, tileset.TileHeight, tileset.Margin, tileset.Spacing)
                .I32(tileset.OffsetX, tileset.OffsetY)
                .Pair(tiles)
                .Pair(wangSets)
                .Properties(properties)
                .U32(0, 0);
        }

        private void Add(MapTile tile)
        {
            Table properties = Properties(tile.Properties);
            (int First, int Count) frames = AddAll(_frames, tile.Frames, frame => _frames.U32(frame.Tile, frame.DurationMs));
            (int First, int Count) shapes = AddAll(_objects, tile.Shapes, Add);
            _tileInfos.U32(tile.Tile).Pair(Text(tile.Class)).Properties(properties).Pair(frames).Pair(shapes).U32(0);
        }

        private void Add(MapWangSet set)
        {
            Table properties = Properties(set.Properties);
            (int First, int Count) tiles = AddAll(_wangTiles, set.Tiles, tile =>
            {
                Require(tile.Colors.Length == 8, "A Wang tile has 8 colours.");
                _wangTiles.U32(tile.Tile).U8(tile.Colors);
            });
            _wangSets.Pair(Text(set.Name)).U8(set.Type, set.ColorCount, 0, 0).Pair(tiles).Properties(properties).U32(0);
        }

        private void Add(MapLayer layer)
        {
            Require((layer.Kind == 2 ? layer.Chunks.Count : layer.Objects.Count) == 0, "A layer has chunks, or objects when its kind is 2.");
            Table properties = Properties(layer.Properties);
            (int First, int Count) content = layer.Kind == 2 ? AddAll(_objects, layer.Objects, Add) : AddAll(_chunks, layer.Chunks, Add);
            _layers.Pair(Text(layer.Name))
                .Pair(Text(layer.Class))
                .U8(layer.Kind, layer.Flags, layer.RenderLayer, 0)
                .U16(unchecked((ushort)layer.Order), 0)
                .F32(layer.Offset.X, layer.Offset.Y, layer.Parallax.X, layer.Parallax.Y, layer.Opacity)
                .U32(layer.Tint)
                .I32(layer.Bounds.X, layer.Bounds.Y)
                .U32(layer.Bounds.Width, layer.Bounds.Height)
                .Pair(content)
                .Properties(properties);
        }

        private void Add(MapChunk chunk)
        {
            uint[] cells = new uint[1_024];
            foreach ((int column, int row, uint cell) in chunk.Cells)
            {
                Require(column is >= 0 and < 32 && row is >= 0 and < 32, "A chunk has 32 x 32 cells.");
                cells[(32 * row) + column] = cell;
            }

            _chunks.I32(chunk.X, chunk.Y).U32(0, 0).U32(cells);
        }

        private void Add(MapLevel level)
        {
            Table properties = Properties(level.Properties);
            _levels.Id(level.Id)
                .Pair(Text(level.Name))
                .Pair(Text(level.Iid))
                .I32(level.WorldX, level.WorldY)
                .U32(level.Width, level.Height)
                .I32(level.Depth)
                .U32(level.BackgroundColor)
                .Properties(properties);
        }

        private void Add(MapObject item)
        {
            Table properties = Properties(item.Properties);
            (int First, int Count) points = AddAll(_points, item.Points, point => _points.F32(point.X, point.Y));
            _objects.U32(item.Id)
                .Pair(Text(item.Name))
                .Pair(Text(item.Class))
                .U8(item.Shape, item.Flags, 0, 0)
                .F32(item.Position.X, item.Position.Y, item.Size.X, item.Size.Y, item.Rotation)
                .U32(item.Cell)
                .Pair(points)
                .Properties(properties);
        }

        private void Add(Table table, MapProperty property)
        {
            table.Pair(Text(property.Name)).U8(property.Type, 0, 0, 0, 0, 0, 0, 0);
            _ = (property.Type, property.Value) switch
            {
                (0, bool value) => table.U8(value ? (byte)1 : (byte)0),
                (1, int value) => table.I32(value),
                (2, double value) => table.F64(value),
                (3, string value) => table.Pair(Text(value)),
                (4 or 6 or 8, uint value) => table.U32(value),
                (5, string value) => table.Id(value),
                (7, (int x, int y)) => table.I32(x, y),
                _ => throw new ArgumentException($"A property of type {property.Type} can't hold {property.Value}.", nameof(property)),
            };
            while (table.Bytes.Count % 32 != 0)
            {
                table.U8(0);
            }
        }

        private (int Offset, int Length) Text(string text)
        {
            if (text.Length > 0 && !_texts.ContainsKey(text))
            {
                byte[] bytes = _strictUtf8.GetBytes(text);
                _texts.Add(text, (_strings.Count, bytes.Length));
                _strings.U8(bytes);
            }

            return _texts.GetValueOrDefault(text);
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
            {
                throw new ArgumentException(message);
            }
        }
    }
}

internal sealed record MapTileset(string Texture, string Name, uint TileCount, uint Columns)
{
    public ushort TileWidth { get; init; } = 16;

    public ushort TileHeight { get; init; } = 16;

    public ushort Margin { get; init; }

    public ushort Spacing { get; init; }

    public int OffsetX { get; init; }

    public int OffsetY { get; init; }

    public IReadOnlyList<MapTile> Tiles { get; init; } = [];

    public IReadOnlyList<MapWangSet> WangSets { get; init; } = [];

    public IReadOnlyList<MapProperty> Properties { get; init; } = [];
}

/// <summary>What a tileset says about one of its tiles.</summary>
internal sealed record MapTile(uint Tile)
{
    public string Class { get; init; } = "";

    public IReadOnlyList<(uint Tile, uint DurationMs)> Frames { get; init; } = [];

    public IReadOnlyList<MapObject> Shapes { get; init; } = [];

    public IReadOnlyList<MapProperty> Properties { get; init; } = [];
}

/// <summary>The type is 0 corner, 1 edge, 2 mixed. A tile has 8 colours, from the top clockwise.</summary>
internal sealed record MapWangSet(string Name, byte Type, byte ColorCount)
{
    public IReadOnlyList<(uint Tile, byte[] Colors)> Tiles { get; init; } = [];

    public IReadOnlyList<MapProperty> Properties { get; init; } = [];
}

internal sealed record MapLayer(string Name)
{
    public string Class { get; init; } = "";

    /// <summary>0 tiles, 1 IntGrid, 2 objects.</summary>
    public byte Kind { get; init; }

    /// <summary>Bit 0 visible, 1 bounded, 2 y-sort, 3 has a render layer, 4 has an order.</summary>
    public byte Flags { get; init; } = 1;

    public byte RenderLayer { get; init; }

    public short Order { get; init; }

    public Vector2 Offset { get; init; }

    public Vector2 Parallax { get; init; } = Vector2.One;

    public float Opacity { get; init; } = 1f;

    public uint Tint { get; init; } = 0xFFFF_FFFF;

    public (int X, int Y, uint Width, uint Height) Bounds { get; init; }

    public IReadOnlyList<MapChunk> Chunks { get; init; } = [];

    public IReadOnlyList<MapObject> Objects { get; init; } = [];

    public IReadOnlyList<MapProperty> Properties { get; init; } = [];
}

/// <summary>A chunk of 32 x 32 cells; those not listed are 0.</summary>
internal sealed record MapChunk(int X, int Y, IReadOnlyList<(int Column, int Row, uint Cell)> Cells);

internal sealed record MapLevel(string Id, string Name, string Iid)
{
    public int WorldX { get; init; }

    public int WorldY { get; init; }

    public uint Width { get; init; } = 1;

    public uint Height { get; init; } = 1;

    public int Depth { get; init; }

    public uint BackgroundColor { get; init; }

    public IReadOnlyList<MapProperty> Properties { get; init; } = [];
}

/// <summary>The shape is 0 rectangle, 1 point, 2 ellipse, 3 polygon, 4 polyline, 5 tile.</summary>
internal sealed record MapObject(uint Id, byte Shape)
{
    public string Name { get; init; } = "";

    public string Class { get; init; } = "";

    /// <summary>Bit 0 visible.</summary>
    public byte Flags { get; init; } = 1;

    public Vector2 Position { get; init; }

    public Vector2 Size { get; init; }

    public float Rotation { get; init; }

    public uint Cell { get; init; }

    public IReadOnlyList<Vector2> Points { get; init; } = [];

    public IReadOnlyList<MapProperty> Properties { get; init; } = [];
}

/// <summary>
/// The value's type goes with the property's: 0 <see cref="bool"/>, 1 <see cref="int"/>, 2 <see cref="double"/>,
/// 3 <see cref="string"/>, 4 colour, 6 object and 8 tile <see cref="uint"/>, 5 file an id's text, 7 point a pair of
/// <see cref="int"/>.
/// </summary>
internal sealed record MapProperty(string Name, byte Type, object Value);
