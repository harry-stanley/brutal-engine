using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using CsCheck;
using Xunit;
using ReaderCompression = BrutalEngine.Assets.Packs.PackCompression;

namespace BrutalEngine.Assets.Tests.Packs;

public sealed class AssetPackViewTests
{
    private const string PackName = "game.bepack";

    // The most bytes one read returns (docs/design/assets.md, section 6, "Reads are thread-safe").
    private const int ChunkSize = 262_144;

    private const int AllocationIterations = 100;

    // What the tests' buffers hold before a read, to show which bytes it wrote.
    private const byte GuardByte = 0xA5;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(ChunkSize)]
    [InlineData(ChunkSize + 1)]
    [InlineData(600_000)]
    public void Read_ReturnsTheEntrysBytes(int size)
    {
        byte[] content = Noise(size);
        var stream = new TrackingStream(PackWith(content));
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;
        int reads = 0;
        stream.BeforeRead = (_, _) => reads++;

        using Stream whole = pack.OpenContent(1).Value;
        using Stream pieces = pack.OpenContent(1).Value;

        Assert.Equal(0, reads); // Opening a view reads nothing.
        Assert.True(whole.CanRead);
        Assert.True(whole.CanSeek);
        Assert.Equal(size, whole.Length);
        Assert.Equal(0, whole.Position);
        AssertBytes(content, ReadToEnd(whole, size + 1));
        Assert.Equal(size, whole.Position);
        AssertBytes(content, ReadToEnd(pieces, 999));
    }

    [Fact]
    public void RandomSeeksAndReads_MatchTheContent()
    {
        byte[] content = Noise(600_000);
        using AssetPack pack = Open(PackWith(content));

        // A position up to 1,000 bytes past the end, how to go there, how many bytes to ask for, and how to read them.
        Gen<(int Target, int Move, int Count, int Form)> step = Gen.Select(
            Gen.Int[0, content.Length + 1_000],
            Gen.Int[0, 4],
            Gen.Frequency((3, Gen.Int[0, 300]), (1, Gen.Int[ChunkSize - 2, ChunkSize + 2])),
            Gen.Int[0, 2]);

        step.Array[1, 40].Sample(steps =>
        {
            using Stream view = pack.OpenContent(1).Value;
            long position = 0;
            foreach ((int target, int move, int count, int form) in steps)
            {
                // With move 4 the read goes on from where the last one ended.
                position = move == 4 ? position : target;
                long reached = move switch
                {
                    0 => view.Position = target,
                    1 => view.Seek(target, SeekOrigin.Begin),
                    2 => view.Seek(target - view.Position, SeekOrigin.Current),
                    3 => view.Seek(target - content.Length, SeekOrigin.End),
                    _ => view.Position,
                };
                Assert.Equal(position, reached);

                byte[] read = ReadOnce(view, form == 2 ? 1 : count, form);
                int start = (int)Math.Min(position, content.Length);
                int expected = Math.Min(form == 2 ? 1 : Math.Min(count, ChunkSize), content.Length - start);
                AssertBytes(content.AsSpan(start, expected), read);
                position += expected;
                Assert.Equal(position, view.Position);
            }
        });
    }

    [Theory]
    [InlineData(ChunkSize - 1, ChunkSize - 1)]
    [InlineData(ChunkSize, ChunkSize)]
    [InlineData(ChunkSize + 1, ChunkSize)]
    [InlineData(600_000, ChunkSize)]
    public void Read_ReturnsAtMostOneChunk_OneLockHold(int bufferSize, int expected)
    {
        byte[] content = Noise(600_000);

        // The pack's stream gives 100,000 bytes at a time, so a chunk takes three of its reads, in one hold.
        var stream = new TrackingStream(PackWith(content)) { MaxBytesPerRead = 100_000 };
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;
        using Stream view = pack.OpenContent(1).Value;
        byte[] buffer = Guarded(bufferSize);

        Assert.Equal(expected, view.Read(buffer));

        Assert.Equal(1, pack.ReadLockHolds);
        AssertBytes(content.AsSpan(0, expected), buffer.AsSpan(0, expected));
        Assert.Equal(-1, buffer.AsSpan(expected).IndexOfAnyExcept(GuardByte));
        Assert.Equal(expected, view.Position);
        Assert.Equal(expected, view.Read(buffer, 0, bufferSize));
        Assert.Equal(2, pack.ReadLockHolds);
        AssertBytes(content.AsSpan(expected, expected), buffer.AsSpan(0, expected));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Read_LastPiece_StopsAtTheEntrysEnd(int form)
    {
        // Entry 1's 40 bytes, 8 bytes of padding, then the next entry's.
        byte[] content = Noise(40);
        using AssetPack pack = Open(PackWith(content));
        using Stream view = pack.OpenContent(1).Value;
        view.Position = 30;

        AssertBytes(content.AsSpan(30), ReadOnce(view, 100, form));

        Assert.Equal(40, view.Position);
        Assert.Empty(ReadOnce(view, 100, form));
        Assert.Equal(-1, view.ReadByte());
        Assert.Equal(40, view.Position);
        Assert.Equal(1, pack.ReadLockHolds); // Reads that return 0 don't take the lock.
    }

    // An entry of 40 bytes. origin null sets Position to offset; expected null means that the move throws.
    [Theory]
    [InlineData(5, 7, SeekOrigin.Begin, 7L)]
    [InlineData(5, 7, SeekOrigin.Current, 12L)]
    [InlineData(5, -5, SeekOrigin.Current, 0L)]
    [InlineData(5, -40, SeekOrigin.End, 0L)]
    [InlineData(5, -1, SeekOrigin.End, 39L)]
    [InlineData(5, 0, SeekOrigin.End, 40L)] // At the end.
    [InlineData(5, 3, SeekOrigin.End, 43L)] // Past it.
    [InlineData(43, -4, SeekOrigin.Current, 39L)]
    [InlineData(5, long.MaxValue, SeekOrigin.Begin, long.MaxValue)]
    [InlineData(5, 0, null, 0L)]
    [InlineData(5, 40, null, 40L)]
    [InlineData(5, 43, null, 43L)]
    [InlineData(5, long.MaxValue, null, long.MaxValue)]
    [InlineData(5, -1, SeekOrigin.Begin, null)]
    [InlineData(5, -6, SeekOrigin.Current, null)]
    [InlineData(5, -41, SeekOrigin.End, null)]
    [InlineData(5, long.MaxValue, SeekOrigin.Current, null)] // Past the largest position.
    [InlineData(5, long.MinValue, SeekOrigin.Begin, null)]
    [InlineData(5, -1, null, null)]
    [InlineData(5, long.MinValue, null, null)]
    public void Seek_AndPosition_FollowTheContract(long start, long offset, SeekOrigin? origin, long? expected)
    {
        byte[] content = Noise(40);
        using AssetPack pack = Open(PackWith(content));
        using Stream view = pack.OpenContent(1).Value;
        view.Position = start;
        long moved = 0;

        Exception? thrown = Record.Exception(() => moved = origin is { } seekFrom ? view.Seek(offset, seekFrom) : view.Position = offset);

        if (expected is null)
        {
            Assert.IsType(origin is null ? typeof(ArgumentOutOfRangeException) : typeof(IOException), thrown);
        }
        else
        {
            Assert.Null(thrown);
            Assert.Equal(expected, moved);
        }

        // A move that throws leaves the view where it was.
        long position = expected ?? start;
        Assert.Equal(position, view.Position);
        Assert.Equal(position < 40 ? content[position] : -1, view.ReadByte());
    }

    [Fact]
    public void Seek_UndefinedOrigin_Throws()
    {
        using AssetPack pack = Open(PackWith(Noise(40)));
        using Stream view = pack.OpenContent(1).Value;

        Assert.Equal("origin", Assert.Throws<ArgumentOutOfRangeException>(() => view.Seek(0, (SeekOrigin)3)).ParamName);
    }

    [Theory]
    [InlineData(ReaderCompression.Deflate)]
    [InlineData(ReaderCompression.Brotli)]
    public void OpenContent_Compressed_IsUnsupported(ReaderCompression compression)
    {
        using AssetPack pack = Open(PackWith(Noise(40), compression));

        Result<Stream> opened = pack.OpenContent(1);

        Assert.True(opened.IsFailure, "Expected no view of a compressed entry.");
        Assert.Equal(
            new EngineError(
                ErrorKind.Unsupported,
                $"game.bepack: entry 1 Compression {compression}, but only an uncompressed entry can be read as a stream"),
            opened.Error);
        Assert.Equal(0, pack.ReadLockHolds);
        Assert.True(pack.ReadContent(1, new byte[40]).IsSuccess);
    }

    // Entry 0 is uncompressed and entry 1 compressed. parameter is the argument at fault; null for a disposed pack.
    [Theory]
    [InlineData(-1, false, "index")]
    [InlineData(int.MinValue, false, "index")]
    [InlineData(3, false, "index")] // EntryCount.
    [InlineData(int.MaxValue, false, "index")]
    [InlineData(3, true, "index")] // The index is checked first.
    [InlineData(0, true, null)]
    [InlineData(1, true, null)]
    public void OpenContent_Misuse_Throws(int index, bool disposed, string? parameter)
    {
        using AssetPack pack = Open(PackWith(Noise(40), ReaderCompression.Deflate));
        if (disposed)
        {
            pack.Dispose();
        }

        Exception? thrown = Record.Exception(() => { _ = pack.OpenContent(index); });

        if (parameter is null)
        {
            AssertDisposed<AssetPack>(thrown);
        }
        else
        {
            Assert.Equal(parameter, Assert.IsType<ArgumentOutOfRangeException>(thrown).ParamName);
        }
    }

    [Fact]
    public void ClosedView_Throws()
    {
        using AssetPack pack = Open(PackWith(Noise(40)));
        Stream view = pack.OpenContent(1).Value;

        view.Dispose();
        view.Dispose();

        Assert.False(view.CanRead);
        Assert.False(view.CanSeek);
        Assert.All(
            new Action[]
            {
                () => _ = view.Read(new byte[1]),
                () => _ = view.Read(new byte[1], 0, 1),
                () => _ = view.ReadByte(),
                () => _ = view.Read([]),
                () => _ = view.Length,
                () => _ = view.Position,
                () => view.Position = 0,
                () => _ = view.Seek(0, SeekOrigin.Begin),
            },
            use => AssertDisposed<PackEntryStream>(Record.Exception(use)));
        Assert.Equal(0, pack.ReadLockHolds);
        _ = Assert.Throws<NotSupportedException>(() => view.WriteByte(1)); // As on an open view.
        view.Flush();
    }

    [Fact]
    public void WritingMembers_Throw()
    {
        byte[] content = Noise(40);
        using AssetPack pack = Open(PackWith(content));
        using Stream view = pack.OpenContent(1).Value;

        Assert.False(view.CanWrite);
        Assert.All(
            new Action[]
            {
                () => view.Write(new byte[1]),
                () => view.Write(new byte[1], 0, 1),
                () => view.WriteByte(1),
                () => view.SetLength(1),
            },
            write => Assert.Throws<NotSupportedException>(write));

        view.Flush();
        Assert.Equal(40, view.Length);
        AssertBytes(content, ReadToEnd(view, 100));
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, -1)]
    [InlineData(5, 6)] // Past the array's end.
    public void Read_ArrayRangeInvalid_Throws(int offset, int count)
    {
        using AssetPack pack = Open(PackWith(Noise(40)));
        using Stream view = pack.OpenContent(1).Value;

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => view.Read(new byte[10], offset, count));

        Assert.Equal(0, view.Position);
    }

    [Fact]
    public void Dispose_OfAView_LeavesPackAndOtherViews()
    {
        byte[] content = Noise(40);
        var stream = new TrackingStream(PackWith(content));
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;
        Stream closed = pack.OpenContent(1).Value;
        using Stream other = pack.OpenContent(1).Value;
        _ = closed.ReadByte();

        closed.Dispose();

        Assert.Equal(0, stream.DisposeCount);
        AssertBytes(content, ReadToEnd(other, 7)); // From its own position, not the closed view's.
        byte[] read = new byte[40];
        Assert.True(pack.ReadContent(1, read).IsSuccess);
        AssertBytes(content, read);
        using Stream reopened = pack.OpenContent(1).Value;
        AssertBytes(content, ReadToEnd(reopened, 100));
    }

    [Fact]
    public void Dispose_OfThePack_EndsTheViews()
    {
        var stream = new TrackingStream(PackWith(Noise(40)));
        AssetPack pack = AssetPack.Open(stream, PackName).Value;
        using Stream first = pack.OpenContent(1).Value;
        using Stream second = pack.OpenContent(0).Value;
        _ = first.ReadByte();

        pack.Dispose();

        foreach (Stream view in new[] { first, second })
        {
            AssertDisposed<AssetPack>(Record.Exception(() => { _ = view.Read(new byte[1]); }));
            AssertDisposed<AssetPack>(Record.Exception(() => { _ = view.ReadByte(); }));
            view.Position = view.Length; // Also where a read would return 0.
            AssertDisposed<AssetPack>(Record.Exception(() => { _ = view.Read(new byte[1], 0, 1); }));
            view.Dispose();
        }

        pack.Dispose();
        Assert.Equal(1, stream.DisposeCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // The file ends inside the entry.
    public void Read_StreamFails_ThrowsItsException(bool endsEarly)
    {
        byte[] bytes = PackWith(Noise(40));
        int secondHalf = DataOffset(bytes, 1) + 20;
        var failure = new IOException("Injected.");
        var stream = new TrackingStream(bytes, failReadsFrom: endsEarly ? long.MaxValue : secondHalf) { Failure = () => failure };
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;
        using Stream view = pack.OpenContent(1).Value;
        stream.EndsAt = endsEarly ? secondHalf : long.MaxValue;
        AssertBytes(Noise(40).AsSpan(0, 20), ReadOnce(view, 20, form: 0));

        Exception? thrown = Record.Exception(() => { _ = view.Read(new byte[20]); });

        if (endsEarly)
        {
            _ = Assert.IsType<EndOfStreamException>(thrown);
        }
        else
        {
            Assert.Same(failure, thrown);
        }

        // The view stays where it was, and usable.
        Assert.Equal(20, view.Position);
        view.Position = 0;
        AssertBytes(Noise(40).AsSpan(0, 20), ReadOnce(view, 20, form: 0));
    }

    [Fact]
    public void Read_CorruptData_IsNotChecked()
    {
        byte[] bytes = PackWith(Noise(40));
        bytes[DataOffset(bytes, 1)] ^= 0x10;
        using AssetPack pack = Open(bytes);
        using Stream view = pack.OpenContent(1).Value;

        Assert.Equal(Noise(40)[0] ^ 0x10, view.ReadByte());
        Assert.Equal(ErrorKind.InvalidData, pack.ReadContent(1, new byte[40]).Error.Kind);
    }

    [Fact]
    public void Read_DoesNotAllocate()
    {
        // Not a TrackingStream, whose reads allocate.
        using AssetPack pack = AssetPack.Open(new MemoryStream(PackWith(Noise(ChunkSize + 100))), PackName).Value;
        using Stream view = pack.OpenContent(1).Value;
        byte[] buffer = new byte[2 * ChunkSize];

        // Warm up the measured call, so first-use runtime work stays out of the window.
        long read = ReadEveryWay(view, buffer);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < AllocationIterations; i++)
        {
            read += ReadEveryWay(view, buffer);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal((AllocationIterations + 1L) * (ChunkSize + 100), read);
    }

    // Reads the whole entry from its start: a chunk, a byte, the rest, then twice at the end.
    private static long ReadEveryWay(Stream view, byte[] buffer)
    {
        view.Position = 0;
        long read = view.Read(buffer);
        read += view.ReadByte() >= 0 ? 1 : 0;
        read += view.Read(buffer, 0, buffer.Length);
        read += view.Seek(0, SeekOrigin.End) == view.Length ? view.Read(buffer) : -1;
        return read + view.ReadByte() + 1;
    }

    // One read of up to count bytes: form 0 into a span, 1 into the middle of an array, 2 a single byte.
    private static byte[] ReadOnce(Stream view, int count, int form)
    {
        byte[] buffer = Guarded(count + 2);
        int read;
        switch (form)
        {
            case 0:
                read = view.Read(buffer.AsSpan(1, count));
                break;
            case 1:
                read = view.Read(buffer, 1, count);
                break;
            default:
                int value = view.ReadByte();
                read = value < 0 ? 0 : 1;
                buffer[1] = value < 0 ? GuardByte : (byte)value;
                break;
        }

        // Nothing outside the returned bytes is written.
        Assert.Equal(GuardByte, buffer[0]);
        Assert.Equal(-1, buffer.AsSpan(1 + read).IndexOfAnyExcept(GuardByte));
        return buffer[1..(1 + read)];
    }

    private static byte[] ReadToEnd(Stream view, int bytesPerRead)
    {
        List<byte> bytes = [];
        for (byte[] read = ReadOnce(view, bytesPerRead, form: 0); read.Length > 0; read = ReadOnce(view, bytesPerRead, form: 0))
        {
            bytes.AddRange(read);
        }

        return [.. bytes];
    }

    private static byte[] Guarded(int size)
    {
        byte[] buffer = new byte[size];
        Array.Fill(buffer, GuardByte);
        return buffer;
    }

    private static byte[] Noise(int size)
    {
        byte[] bytes = new byte[size];
        new Random(830).NextBytes(bytes);
        return bytes;
    }

    // A pack whose entry 1 is the given one, between two uncompressed entries of 17 and 7 bytes.
    private static byte[] PackWith(byte[] content, ReaderCompression compression = ReaderCompression.None) => PackWriter.Write(
    [
        new(TestPacks.FirstId, "BLOB", Enumerable.Repeat((byte)0x11, 17).ToArray()),
        new(TestPacks.SecondId, "BLOB", content) { Compression = (PackCompression)compression },
        new(TestPacks.ThirdId, "BLOB", Enumerable.Repeat((byte)0x33, 7).ToArray()),
    ]);

    private static int DataOffset(byte[] pack, int entry) =>
        (int)BinaryPrimitives.ReadUInt64LittleEndian(pack.AsSpan(PackWriter.HeaderSize + (PackWriter.EntrySize * entry) + 24));

    private static AssetPack Open(byte[] pack) => AssetPack.Open(new TrackingStream(pack), PackName).Value;

    // Without the bytes in the message, as Assert.Equal would print them.
    private static void AssertBytes(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        Assert.True(actual.SequenceEqual(expected), "The bytes read aren't the entry's.");
    }

    private static void AssertDisposed<T>(Exception? thrown) =>
        Assert.Equal(typeof(T).FullName, Assert.IsType<ObjectDisposedException>(thrown).ObjectName);
}
