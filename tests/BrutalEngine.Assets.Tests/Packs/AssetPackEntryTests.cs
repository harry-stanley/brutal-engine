using System;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using CsCheck;
using Xunit;
using ReaderCompression = BrutalEngine.Assets.Packs.PackCompression;

namespace BrutalEngine.Assets.Tests.Packs;

public sealed class AssetPackEntryTests
{
    private const string PackName = "game.bepack";

    private const string KindCharacters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    private const int AllocationIterations = 1_000;

    [Fact]
    public void GetEntry_WorkedExample_Fields()
    {
        using AssetPack pack = Open(TestPacks.WorkedExampleFixture()).Value;

        Assert.Equal(
            new AssetPackEntry
            {
                Id = AssetId.Parse(TestPacks.FirstId),
                Kind = AssetKind.Bytes,
                Compression = ReaderCompression.None,
                Length = 12,
                StoredLength = 12,
            },
            pack.GetEntry(0));
        Assert.Equal(
            new AssetPackEntry
            {
                Id = AssetId.Parse(TestPacks.SecondId),
                Kind = AssetKind.Bytes,
                Compression = ReaderCompression.Deflate,
                Length = 32,
                StoredLength = 5,
            },
            pack.GetEntry(1));
    }

    [Fact]
    public void GetEntry_TypicalPack_EveryCompression()
    {
        using AssetPack pack = Open(PackWriter.Write(TestPacks.Typical)).Value;

        Assert.Equal(
            [ReaderCompression.None, ReaderCompression.Deflate, ReaderCompression.Brotli],
            Enumerable.Range(0, 3).Select(e => pack.GetEntry(e).Compression));
        Assert.Equal(AssetKind.FromCode("TEXT"), pack.GetEntry(2).Kind);
    }

    [Fact]
    public void GetEntry_RandomPacks_MatchWriter()
    {
        Gen<string> kind = Gen.Int[0, KindCharacters.Length - 1].Array[4].Select(i => string.Concat(i.Select(c => KindCharacters[c])));
        Gen<PackEntry> entry =
            from id in Gen.Guid
            from k in kind
            from bytes in Gen.Byte.Array[0, 300]
            from compression in Gen.Int[0, 2]
            select new PackEntry(id.ToString(), k, bytes)
            {
                // Compressed entries can't be empty (section 6, Length).
                Compression = bytes.Length == 0 ? PackCompression.None : (PackCompression)compression,
            };

        entry.Array[0, 8].Sample(entries =>
        {
            using AssetPack pack = Open(PackWriter.Write(entries)).Value;

            PackEntry[] sorted = [.. entries.OrderBy(e => AssetId.Parse(e.Id))];
            Assert.Equal(sorted.Length, pack.EntryCount);
            for (int i = 0; i < sorted.Length; i++)
            {
                PackEntry e = sorted[i];
                Assert.Equal(
                    new AssetPackEntry
                    {
                        Id = AssetId.Parse(e.Id),
                        Kind = AssetKind.FromCode(e.Kind),
                        Compression = (ReaderCompression)e.Compression,
                        Length = e.Content.Length,
                        StoredLength = PackWriter.Compress(e.Content, e.Compression).Length,
                    },
                    pack.GetEntry(i));
            }
        });
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(3)] // EntryCount.
    [InlineData(4)]
    [InlineData(int.MaxValue)]
    public void GetEntry_OutOfRange_Throws(int index)
    {
        using AssetPack pack = Open(PackWriter.Write(TestPacks.Typical)).Value;

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => pack.GetEntry(index));

        Assert.Equal("index", exception.ParamName);
    }

    [Fact]
    public void GetEntry_EmptyPack_Throws()
    {
        using AssetPack pack = Open(PackWriter.Write([])).Value;

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => pack.GetEntry(0));

        Assert.Equal("index", exception.ParamName);
    }

    [Fact]
    public void GetEntry_DoesNotAllocate()
    {
        using AssetPack pack = Open(PackWriter.Write(TestPacks.Typical)).Value;

        // Warm up the measured call, so first-use runtime work stays out of the window.
        long checksum = Exercise(pack);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < AllocationIterations; i++)
        {
            checksum += Exercise(pack);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    // Reads every entry and folds each field into a checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(AssetPack pack)
    {
        long checksum = 0;
        for (int i = 0; i < pack.EntryCount; i++)
        {
            AssetPackEntry entry = pack.GetEntry(i);
            checksum += entry.Id.GetHashCode() + entry.Kind.Value + (byte)entry.Compression + entry.Length + entry.StoredLength;
        }

        return checksum;
    }

    private static Result<AssetPack> Open(byte[] pack) => AssetPack.Open(new TrackingStream(pack), PackName);
}
