using System.Runtime.CompilerServices;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>Changes to a tile layer (docs/design/tilemaps.md section 4).</summary>
public sealed class TileChangeListTests
{
    // The bytes of a change.
    private const long Size = 12;

    [Fact]
    public void TileChange_SizeAndEquality()
    {
        TileChange change = new(new TileCoord(3, -4), new TileCell(5, 6));

        Assert.Equal(Size, Unsafe.SizeOf<TileChange>());
        Assert.Equal((new TileCoord(3, -4), new TileCell(5, 6)), (change.Cell, change.Value));
        Assert.Equal(new TileChange(new TileCoord(3, -4), new TileCell(5, 6)), change);
        Assert.NotEqual(change with { Cell = new TileCoord(3, 4) }, change);
        Assert.NotEqual(change with { Value = TileCell.Empty }, change);
    }
}
