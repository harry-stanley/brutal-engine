using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using CsCheck;
using Xunit;
using ReaderCompression = BrutalEngine.Assets.Packs.PackCompression;

namespace BrutalEngine.Assets.Tests.Packs;

public sealed class AssetPackReadTests
{
    private const string PackName = "game.bepack";

    // The most bytes read per hold of the lock (docs/design/assets.md, section 6, "Reads are thread-safe").
    private const int ChunkSize = 262_144;
    private const int MiB = 1_048_576;

    private const int AllocationIterations = 100;

    // What a compressed read may allocate beyond its StoredLength bytes. Measured on linux-x64: the array's header and
    // alignment (at most 31 bytes) with either codec's objects (Deflate about 300 bytes, Brotli 32). DeflateStream also
    // rents an 8 KiB input buffer from the shared array pool, which allocates it (8,216 bytes) after a collection has
    // trimmed the pool.
    private const int DecoderAllocationBound = 9_216;

    // Bytes on both sides of every destination, which no read may change.
    private const int GuardSize = 32;
    private const byte GuardByte = 0xA5;

    // Sizes either side of one and of two chunks, and the smallest ones.
    private static readonly int[] _edgeSizes = [0, 1, ChunkSize - 1, ChunkSize, ChunkSize + 1, 2 * ChunkSize, (2 * ChunkSize) + 1];

    [Theory]
    [InlineData(ReaderCompression.None, 0)]
    [InlineData(ReaderCompression.None, 1)]
    [InlineData(ReaderCompression.None, 40)]
    [InlineData(ReaderCompression.None, ChunkSize - 1)]
    [InlineData(ReaderCompression.None, ChunkSize)]
    [InlineData(ReaderCompression.None, ChunkSize + 1)]
    [InlineData(ReaderCompression.None, MiB)]
    [InlineData(ReaderCompression.Deflate, 1)]
    [InlineData(ReaderCompression.Deflate, 40)]
    [InlineData(ReaderCompression.Deflate, MiB)]
    [InlineData(ReaderCompression.Brotli, 1)]
    [InlineData(ReaderCompression.Brotli, 40)]
    [InlineData(ReaderCompression.Brotli, MiB)]
    public void Read_EachCompression_RoundTrips(ReaderCompression compression, int size)
    {
        // Noise, whose compressed form is as long as it is, so 1 MiB takes several chunks with every compression; then
        // one repeated byte, whose compressed form is tiny.
        foreach (byte[] content in new[] { Noise(size), Repeated(size) })
        {
            using AssetPack pack = Open(PackWith(content, compression));

            // Last entry first, so a read that doesn't seek returns the wrong bytes.
            AssertReads(pack, 2, "seven!!"u8.ToArray());
            AssertReads(pack, 1, content);
            AssertReads(pack, 0, Noise(17));
            AssertReads(pack, 1, content);
        }
    }

    [Fact]
    public void Read_WorkedExample_Contents()
    {
        using AssetPack pack = Open(TestPacks.WorkedExampleFixture());

        AssertReads(pack, 0, "Hello, pack!"u8.ToArray());
        AssertReads(pack, 1, Enumerable.Repeat((byte)'A', 32).ToArray());
    }

    [Theory]
    [InlineData(ReaderCompression.None, 0, 0)]
    [InlineData(ReaderCompression.None, 1, 1)]
    [InlineData(ReaderCompression.None, ChunkSize, 1)]
    [InlineData(ReaderCompression.None, ChunkSize + 1, 2)]
    [InlineData(ReaderCompression.None, MiB, 4)]
    [InlineData(ReaderCompression.Deflate, MiB, 5)] // Noise, stored in a little more than 1 MiB.
    [InlineData(ReaderCompression.Brotli, MiB, 5)]
    public void Read_LockHolds_OnePerChunk(ReaderCompression compression, int size, int holds)
    {
        var stream = new TrackingStream(PackWith(Noise(size), compression));
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;
        List<int> reads = [];
        stream.BeforeRead = (_, count) => reads.Add(count);

        AssertReads(pack, 1, Noise(size));

        // ReadLockHolds counts the times a read took the lock, not the chunks: one hold around every chunk is one.
        Assert.Equal(holds, pack.ReadLockHolds);
        Assert.Equal(holds, reads.Count);
        Assert.All(reads.SkipLast(1), count => Assert.Equal(ChunkSize, count));
        Assert.Equal(pack.GetEntry(1).StoredLength, reads.Sum());
    }

    [Theory]
    [InlineData(ReaderCompression.None, false)]
    [InlineData(ReaderCompression.None, true)]
    [InlineData(ReaderCompression.Deflate, false)]
    [InlineData(ReaderCompression.Deflate, true)]
    [InlineData(ReaderCompression.Brotli, false)]
    [InlineData(ReaderCompression.Brotli, true)]
    public void Read_CrcMismatch_InvalidData(ReaderCompression compression, bool lastByte)
    {
        // Two chunks, so the last byte is in another chunk than the first.
        byte[] bytes = PackWith(Noise(ChunkSize + 1), compression);
        int offset = DataOffset(bytes, 1);
        int storedLength = (int)BinaryPrimitives.ReadUInt64LittleEndian(EntryField(bytes, 1, 32));
        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(EntryField(bytes, 1, 48));
        bytes[lastByte ? offset + storedLength - 1 : offset] ^= 0x10;
        uint computed = PackWriter.BitwiseCrc32(bytes.AsSpan(offset, storedLength));
        using AssetPack pack = Open(bytes);

        AssertFails(pack, ErrorKind.InvalidData, Text($"game.bepack: entry 1 DataCrc32 0x{stored:x8}, expected 0x{computed:x8}"));
    }

    [Fact]
    public void Read_EmptyEntryCrcNotZero_InvalidData()
    {
        byte[] bytes = PackWriter.WithEntryBytes(PackWith([], ReaderCompression.None), 1, 48, [1]);
        using AssetPack pack = Open(bytes);

        AssertFails(pack, ErrorKind.InvalidData, "game.bepack: entry 1 DataCrc32 0x00000001, expected 0x00000000");
    }

    [Theory]
    [InlineData(ReaderCompression.Deflate, 40, 39, "entry 1 Length 39 is below its decompressed size")] // The stream gives Length + 1.
    [InlineData(ReaderCompression.Deflate, 40, 41, "entry 1 Length 41, expected 40 (its decompressed size)")] // Length - 1.
    [InlineData(ReaderCompression.Deflate, MiB, 1, "entry 1 Length 1 is below its decompressed size")] // A bomb.
    [InlineData(ReaderCompression.Deflate, MiB, MiB - 1, "entry 1 Length 1048575 is below its decompressed size")]
    [InlineData(ReaderCompression.Brotli, 40, 39, "entry 1 Length 39 is below its decompressed size")]
    [InlineData(ReaderCompression.Brotli, 40, 41, "entry 1 Length 41, expected 40 (its decompressed size)")]
    [InlineData(ReaderCompression.Brotli, MiB, 1, "entry 1 Length 1 is below its decompressed size")]
    [InlineData(ReaderCompression.Brotli, MiB, MiB - 1, "entry 1 Length 1048575 is below its decompressed size")]
    public void Read_LengthMismatch_InvalidData(ReaderCompression compression, int decompressed, int length, string message)
    {
        PackEntry entry = Entry(Repeated(decompressed), compression) with { Length = length };
        using AssetPack pack = Open(PackWith(entry));

        AssertFails(pack, ErrorKind.InvalidData, "game.bepack: " + message);
    }

    // The token is cancelled when the stored bytes have been read. An uncompressed entry is complete then.
    [Theory]
    [InlineData(ReaderCompression.None, null)]
    [InlineData(ReaderCompression.Deflate, "game.bepack: entry 1 wasn't decompressed, because that was cancelled")]
    [InlineData(ReaderCompression.Brotli, "game.bepack: entry 1 wasn't decompressed, because that was cancelled")]
    public void ReadUnlessCancelled_DoesNotDecompress(ReaderCompression compression, string? message)
    {
        using CancellationTokenSource source = new();
        using TrackingStream stream = new(PackWith(Repeated(40), compression));
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;
        byte[] content = new byte[40];
        Assert.True(pack.ReadUnlessCancelled(1, content, source.Token).IsSuccess);
        Assert.Equal(Repeated(40), content);
        Array.Clear(content);
        stream.AfterRead = _ => source.Cancel();

        Result result = pack.ReadUnlessCancelled(1, content, source.Token);

        Assert.Equal(message is null, result.IsSuccess);
        _ = result.TryGetError(out EngineError error);
        Assert.Equal(message is null ? default : new EngineError(ErrorKind.Cancelled, message), error);
        Assert.Equal(message is null ? Repeated(40) : new byte[40], content);
    }

    [Theory]
    [InlineData(ReaderCompression.Deflate, "07")] // Block type 3, which RFC 1951 reserves.
    [InlineData(ReaderCompression.Deflate, "FFFFFFFFFF")]
    [InlineData(ReaderCompression.Brotli, "11")] // A window size RFC 7932 reserves.
    [InlineData(ReaderCompression.Brotli, "FFFFFFFFFF")]
    public void Read_CorruptStream_InvalidData(ReaderCompression compression, string stored)
    {
        PackEntry entry = Entry(Repeated(40), compression) with { Stored = Convert.FromHexString(stored) };
        using AssetPack pack = Open(PackWith(entry));

        AssertFails(pack, ErrorKind.InvalidData, Text($"game.bepack: entry 1 data is not a valid {compression} stream"));
    }

    [Theory]
    [InlineData(ReaderCompression.Deflate, false)] // Cut after its last output byte: every byte of Length comes out.
    [InlineData(ReaderCompression.Deflate, true)]
    [InlineData(ReaderCompression.Brotli, false)]
    [InlineData(ReaderCompression.Brotli, true)]
    public void Read_CutStream_InvalidData(ReaderCompression compression, bool empty)
    {
        byte[] stored = empty ? [] : PackWriter.Compress(Repeated(40), (PackCompression)compression)[..^1];
        PackEntry entry = Entry(Repeated(40), compression) with { Stored = stored };
        using AssetPack pack = Open(PackWith(entry));

        AssertFails(pack, ErrorKind.InvalidData, Text($"game.bepack: entry 1 StoredLength {stored.Length} ends inside its {compression} stream"));
    }

    [Theory]
    [InlineData(ReaderCompression.Deflate, 1)]
    [InlineData(ReaderCompression.Deflate, 9_000)] // More than DeflateStream reads at a time (8 KiB).
    [InlineData(ReaderCompression.Brotli, 1)]
    [InlineData(ReaderCompression.Brotli, 9_000)]
    public void Read_BytesAfterStream_InvalidData(ReaderCompression compression, int extra)
    {
        byte[] stream = PackWriter.Compress(Repeated(40), (PackCompression)compression);
        PackEntry entry = Entry(Repeated(40), compression) with { Stored = [.. stream, .. new byte[extra]] };
        using AssetPack pack = Open(PackWith(entry));

        AssertFails(
            pack,
            ErrorKind.InvalidData,
            Text($"game.bepack: entry 1 StoredLength {stream.Length + extra}, expected {stream.Length} (the end of its {compression} stream)"));
    }

    // The typical pack: entry 0 is 12 bytes uncompressed, entry 1 40 bytes of Deflate, entry 2 105 bytes of Brotli.
    // parameter is the argument at fault; null for a disposed pack.
    [Theory]
    [InlineData(-1, 12, false, "index")]
    [InlineData(int.MinValue, 12, false, "index")]
    [InlineData(3, 12, false, "index")] // EntryCount.
    [InlineData(int.MaxValue, 12, false, "index")]
    [InlineData(0, 11, false, "destination")]
    [InlineData(0, 13, false, "destination")]
    [InlineData(0, 0, false, "destination")]
    [InlineData(1, 39, false, "destination")]
    [InlineData(1, 41, false, "destination")]
    [InlineData(2, 104, false, "destination")]
    [InlineData(2, 106, false, "destination")]
    [InlineData(0, 12, true, null)]
    [InlineData(1, 40, true, null)]
    [InlineData(2, 105, true, null)]
    [InlineData(3, 12, true, "index")] // The arguments are checked first.
    [InlineData(0, 11, true, "destination")]
    public void Read_Misuse_Throws(int index, int length, bool disposed, string? parameter)
    {
        using AssetPack pack = Open(PackWriter.Write(TestPacks.Typical));
        if (disposed)
        {
            pack.Dispose();
        }

        Exception? thrown = Record.Exception(() => { _ = pack.ReadContent(index, new byte[length]); });

        Assert.Equal(0, pack.ReadLockHolds);
        switch (parameter)
        {
            case "index":
                Assert.Equal("index", Assert.IsType<ArgumentOutOfRangeException>(thrown).ParamName);
                break;
            case "destination":
                ArgumentException exception = Assert.IsType<ArgumentException>(thrown);
                Assert.Equal("destination", exception.ParamName);
                Assert.Contains(
                    Text($"game.bepack: entry {index} Length {pack.GetEntry(index).Length}, but the destination is {length} bytes"),
                    exception.Message,
                    StringComparison.Ordinal);
                break;
            default:
                Assert.Equal(typeof(AssetPack).FullName, Assert.IsType<ObjectDisposedException>(thrown).ObjectName);
                break;
        }
    }

    [Fact]
    public void Read_EmptyEntryAfterDispose_Throws()
    {
        AssetPack pack = Open(PackWith([], ReaderCompression.None));
        pack.Dispose();

        _ = Assert.Throws<ObjectDisposedException>(() => { _ = pack.ReadContent(1, []); });
    }

    [Theory]
    [InlineData(ReaderCompression.None, 40, 1)]
    [InlineData(ReaderCompression.Deflate, 40, 1)]
    [InlineData(ReaderCompression.Brotli, 40, 1)]
    [InlineData(ReaderCompression.None, ChunkSize + 1, 100_000)] // Three reads for the first chunk.
    public void Read_ShortReads_ReadsOn(ReaderCompression compression, int size, int bytesPerRead)
    {
        byte[] content = Noise(size);
        var stream = new TrackingStream(PackWith(content, compression)) { MaxBytesPerRead = bytesPerRead };
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;

        AssertReads(pack, 1, content);
    }

    [Theory]
    [InlineData(ReaderCompression.None, false)]
    [InlineData(ReaderCompression.None, true)] // Not an IOException, as an operating system's refusal isn't.
    [InlineData(ReaderCompression.Deflate, false)]
    [InlineData(ReaderCompression.Brotli, true)]
    public void Read_StreamFails_Io(ReaderCompression compression, bool unauthorised)
    {
        // Reads fail from entry 1's second chunk on.
        byte[] bytes = PackWith(Noise(ChunkSize + 1), compression);
        Exception failure = unauthorised ? new UnauthorizedAccessException("Injected.") : new IOException("Injected.");
        var stream = new TrackingStream(bytes, failReadsFrom: DataOffset(bytes, 1) + ChunkSize) { Failure = () => failure };
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;
        long storedLength = pack.GetEntry(1).StoredLength;

        AssertFails(
            pack,
            ErrorKind.Io,
            Text($"game.bepack: entry 1 data (DataOffset {DataOffset(bytes, 1)}, StoredLength {storedLength}) can't be read: Injected."),
            failure.HResult);
    }

    [Theory]
    [InlineData(ReaderCompression.None, 0)]
    [InlineData(ReaderCompression.None, 1)]
    [InlineData(ReaderCompression.None, ChunkSize)] // In the second chunk.
    [InlineData(ReaderCompression.Deflate, 1)]
    [InlineData(ReaderCompression.Brotli, ChunkSize)]
    public void Read_FileEndsEarly_Io(ReaderCompression compression, int bytesLeft)
    {
        byte[] bytes = PackWith(Noise(ChunkSize + 1), compression);
        var stream = new TrackingStream(bytes);
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;
        stream.EndsAt = DataOffset(bytes, 1) + bytesLeft;
        long storedLength = pack.GetEntry(1).StoredLength;

        AssertFails(
            pack,
            ErrorKind.Io,
            Text($"game.bepack: entry 1 data (DataOffset {DataOffset(bytes, 1)}, StoredLength {storedLength}) can't be read: the file ends before the data does"),
            new EndOfStreamException().HResult);
    }

    [Fact]
    public void Read_Uncompressed_DoesNotAllocate()
    {
        PackEntry[] entries =
        [
            new(TestPacks.FirstId, "BLOB", []),
            new(TestPacks.SecondId, "BLOB", Noise(40)),
            new(TestPacks.ThirdId, "BLOB", Noise(ChunkSize + 1)),
        ];
        using AssetPack pack = AssetPack.Open(new MemoryStream(PackWriter.Write(entries)), PackName).Value;
        byte[][] destinations = [[], new byte[40], new byte[ChunkSize + 1]];

        // Warm up the measured call, so first-use runtime work stays out of the window.
        int succeeded = ReadAll(pack, destinations);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < AllocationIterations; i++)
        {
            succeeded += ReadAll(pack, destinations);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(3 * (AllocationIterations + 1), succeeded);
    }

    [Theory]
    [InlineData(ReaderCompression.Deflate, false)] // Noise: StoredLength is about Length, so a second copy shows.
    [InlineData(ReaderCompression.Deflate, true)] // A repeated byte: Length is far above StoredLength, so a copy of the output shows.
    [InlineData(ReaderCompression.Brotli, false)]
    [InlineData(ReaderCompression.Brotli, true)]
    public void Read_Compressed_AllocationBounded(ReaderCompression compression, bool repeated)
    {
        byte[] content = repeated ? Repeated(MiB) : Noise(MiB);
        using AssetPack pack = AssetPack.Open(new MemoryStream(PackWith(content, compression)), PackName).Value;
        byte[] destination = new byte[MiB];
        Assert.True(pack.ReadContent(1, destination).IsSuccess);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Result result = pack.ReadContent(1, destination);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(result.IsSuccess);
        long storedLength = pack.GetEntry(1).StoredLength;
        Assert.InRange(allocated, storedLength, storedLength + DecoderAllocationBound);
    }

    [Fact]
    public void RandomPacks_RoundTrip()
    {
        Gen<int> size = Gen.Int[0, (2 * _edgeSizes.Length) - 1]
            .SelectMany(i => i < _edgeSizes.Length ? Gen.Const(_edgeSizes[i]) : Gen.Int[0, 5_000]);
        Gen<PackEntry> entry =
            from id in Gen.Guid
            from length in size
            from seed in Gen.Int
            from repeated in Gen.Bool
            from compression in Gen.Int[0, 2]
            select new PackEntry(id.ToString(), "BLOB", repeated ? Repeated(length) : Noise(length, seed))
            {
                // Compressed entries can't be empty (section 6, Length).
                Compression = length == 0 ? PackCompression.None : (PackCompression)compression,
            };

        entry.Array[0, 5].Sample(entries =>
        {
            using AssetPack pack = Open(PackWriter.Write(entries));

            Assert.Equal(entries.Length, pack.EntryCount);
            foreach (PackEntry e in entries)
            {
                Assert.True(pack.TryFind(AssetId.Parse(e.Id), out int index));
                AssertReads(pack, index, e.Content);
            }
        });
    }

    private static int ReadAll(AssetPack pack, byte[][] destinations)
    {
        int succeeded = 0;
        for (int i = 0; i < destinations.Length; i++)
        {
            succeeded += pack.ReadContent(i, destinations[i]).IsSuccess ? 1 : 0;
        }

        return succeeded;
    }

    // Bytes that don't compress.
    private static byte[] Noise(int size, int seed = 753)
    {
        byte[] bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static byte[] Repeated(int size) => Enumerable.Repeat((byte)'B', size).ToArray();

    private static PackEntry Entry(byte[] content, ReaderCompression compression) =>
        new(TestPacks.SecondId, "BLOB", content) { Compression = (PackCompression)compression };

    private static byte[] PackWith(byte[] content, ReaderCompression compression) => PackWith(Entry(content, compression));

    // A pack whose entry 1 is the given one, between two uncompressed entries of 17 and 7 bytes.
    private static byte[] PackWith(PackEntry entry) => PackWriter.Write(
    [
        new(TestPacks.FirstId, "BLOB", Noise(17)),
        entry,
        new(TestPacks.ThirdId, "TEXT", "seven!!"u8.ToArray()),
    ]);

    private static ReadOnlySpan<byte> EntryField(byte[] pack, int entry, int offset) =>
        pack.AsSpan(PackWriter.HeaderSize + (PackWriter.EntrySize * entry) + offset);

    private static int DataOffset(byte[] pack, int entry) => (int)BinaryPrimitives.ReadUInt64LittleEndian(EntryField(pack, entry, 24));

    private static AssetPack Open(byte[] pack) => AssetPack.Open(new TrackingStream(pack), PackName).Value;

    private static void AssertReads(AssetPack pack, int index, byte[] expected)
    {
        Result result = Read(pack, index, out byte[] content);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.True(content.AsSpan().SequenceEqual(expected), Text($"Entry {index} read {expected.Length} bytes that aren't the ones written."));
    }

    // Reading entry 1 of a PackWith pack fails, and that is the read's failure only: the pack still reads entry 0.
    private static void AssertFails(AssetPack pack, ErrorKind kind, string message, int nativeCode = 0)
    {
        Result result = Read(pack, 1, out _);

        Assert.True(result.IsFailure, "Expected the read to fail.");
        Assert.Equal(new EngineError(kind, message, nativeCode), result.Error);
        AssertReads(pack, 0, Noise(17));
    }

    // Reads an entry into the middle of a larger array, and checks that the bytes on both sides of it are untouched.
    private static Result Read(AssetPack pack, int index, out byte[] content)
    {
        int length = (int)pack.GetEntry(index).Length;
        byte[] buffer = new byte[GuardSize + length + GuardSize];
        Array.Fill(buffer, GuardByte);

        Result result = pack.ReadContent(index, buffer.AsSpan(GuardSize, length));

        Assert.Equal(-1, buffer.AsSpan(0, GuardSize).IndexOfAnyExcept(GuardByte));
        Assert.Equal(-1, buffer.AsSpan(GuardSize + length).IndexOfAnyExcept(GuardByte));
        content = buffer[GuardSize..(GuardSize + length)];
        return result;
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
