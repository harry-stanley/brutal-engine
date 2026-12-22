using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using Xunit;
using ReaderCompression = BrutalEngine.Assets.Packs.PackCompression;
using WriterCompression = BrutalEngine.Assets.Tests.Packs.PackCompression;

namespace BrutalEngine.Assets.Tests;

/// <summary>
/// The content source a <see cref="AssetContentMode.Stream"/> loader keeps (docs/design/assets.md section 4), made
/// through the internal constructor the asset database will use.
/// </summary>
public sealed class AssetContentSourceTests
{
    // The entry the sources are made for: neither the pack's first nor its last.
    private const int SourceIndex = 1;

    // How often one of ParallelOpenAndRelease's threads opens a source before it waits for the source's end. Without a
    // limit, threads that never wait hold every core of a small machine, and the one that ends the sources gets none.
    private const int OpensPerSource = 500;

    // Bounds every wait, so a hang fails its row.
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public void OpenRead_GivesIndependentStreams()
    {
        byte[] content = Noise(1_000);
        using AssetPack pack = Open(content);
        AssetContentSource source = new(pack, SourceIndex);

        Stream first = source.OpenRead().Value;
        Assert.Equal(0, pack.ReadLockHolds); // Opening reads nothing.
        byte[] start = new byte[10];
        first.ReadExactly(start);
        using Stream second = source.OpenRead().Value;

        // The second starts at 0 wherever the first is, and neither moves or closes the other.
        Assert.NotSame(first, second);
        Assert.Equal(0, second.Position);
        Assert.Equal(content[..10], start);
        Assert.Equal(content, ReadToEnd(second));
        Assert.Equal(10, first.Position);
        Assert.Equal(content[10..], ReadToEnd(first));
        first.Dispose();
        second.Position = 990;
        Assert.Equal(content[990..], ReadToEnd(second));

        Assert.Equal(1_000, source.Length);
        Assert.Equal(1_000, second.Length);
        Assert.False(second.CanWrite);
    }

    [Fact]
    public void OpenRead_EmptyEntry_GivesAnEmptyStream()
    {
        using AssetPack pack = Open([]);
        AssetContentSource source = new(pack, SourceIndex);

        using Stream stream = source.OpenRead().Value;

        Assert.Equal(0, source.Length);
        Assert.Equal(-1, stream.ReadByte());
    }

    [Fact]
    public void Release_StopsNewStreamsOnly()
    {
        byte[] content = Noise(1_000);
        using AssetPack pack = Open(content);
        AssetContentSource source = new(pack, SourceIndex);
        AssetContentSource other = new(pack, SourceIndex);
        using Stream open = source.OpenRead().Value;
        byte[] start = new byte[500];

        source.Release();

        AssertUnavailable(source.OpenRead());
        Assert.Equal(1_000, source.Length);
        open.ReadExactly(start);
        Assert.Equal(content[..500], start);

        source.Release();

        AssertUnavailable(source.OpenRead());
        Assert.Equal(content[500..], ReadToEnd(open));

        // Another source of the same entry isn't released with it.
        using Stream others = other.OpenRead().Value;
        Assert.Equal(content, ReadToEnd(others));
    }

    [Fact]
    public void DisposedPack_IsUnavailable()
    {
        AssetPack pack = Open(Noise(1_000));
        AssetContentSource source = new(pack, SourceIndex);
        using Stream open = source.OpenRead().Value;

        pack.Dispose();

        // The answer a released source gives, though nothing released this one.
        AssertUnavailable(source.OpenRead());
        Assert.Equal(1_000, source.Length);
        _ = Assert.Throws<ObjectDisposedException>(() => open.ReadByte());

        source.Release();

        AssertUnavailable(source.OpenRead());
    }

    // The sources end one after another, while the threads open the newest one again and again. A race shows only at
    // some of the ends, so the row that can show every race, a release and at once the pack's disposal, has the most
    // sources. Nothing waits between two sources: on a busy machine, each such wait would cost a time slice.
    [Theory]
    [InlineData(true, false, 8, 1_000)] // The asset is released while others open and read it.
    [InlineData(true, true, 3, 30_000)] // Its pack is disposed right after that, as a game may do.
    [InlineData(false, true, 3, 1_000)] // The pack is disposed too early.
    public void ParallelOpenAndRelease(bool release, bool disposePack, int openerCount, int sourceCount)
    {
        byte[] content = Noise(40);
        byte[] bytes = PackOf(content);
        List<AssetPack> undisposed = [];
        ConcurrentQueue<string> failures = [];
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using var reading = new CountdownEvent(openerCount);
        SharedSource newest = Create();
        bool finished = false;
        Thread[] openers = [.. Enumerable.Range(0, openerCount).Select(_ => new Thread(OpenNewest) { IsBackground = true })];
        Array.ForEach(openers, opener => opener.Start());

        // All of them have read the first source many times, at once, and go on opening the newest one to the last.
        Assert.True(reading.Wait(_timeout, cancellation));
        for (int left = sourceCount; left > 0; left--)
        {
            SharedSource ending = newest;
            SharedSource next = left > 1 ? Create() : ending;
            if (release)
            {
                ending.Source.Release();
            }

            if (disposePack)
            {
                ending.Pack.Dispose();
            }
            else
            {
                undisposed.Add(ending.Pack); // Until the threads have ended: a stream that is open may still be read.
            }

            ending.Ended.Set();
            Volatile.Write(ref newest, next);
        }

        Volatile.Write(ref finished, true);

        Assert.All(openers, opener => Assert.True(opener.Join(_timeout)));
        Assert.Empty(failures);
        undisposed.ForEach(pack => pack.Dispose());

        SharedSource Create()
        {
            AssetPack pack = AssetPack.Open(new MemoryStream(bytes), "game.bepack").Value;
            return new SharedSource(pack, new AssetContentSource(pack, SourceIndex), new ManualResetEventSlim());
        }

        void OpenNewest()
        {
            try
            {
                try
                {
                    for (int i = 0; i < 100; i++)
                    {
                        Assert.True(OpenAndRead(newest.Source, read: true), "The source didn't open while it was in use.");
                    }
                }
                finally
                {
                    _ = reading.Signal();
                }

                SharedSource? opening = null;
                int opens = 0;
                bool last;
                do
                {
                    // Both flags are read before the call: a call that starts after its source's end must be refused,
                    // and each thread's last one does.
                    last = Volatile.Read(ref finished);
                    SharedSource shared = Volatile.Read(ref newest);
                    bool over = shared.Ended.IsSet;
                    bool opened = OpenAndRead(shared.Source, read: !disposePack); // A disposed pack ends its open streams too.
                    Assert.False(over && opened, "The source opened after its end.");
                    opens = shared == opening ? opens + 1 : 1;
                    opening = shared;
                    Assert.True(opens < OpensPerSource || shared.Ended.Wait(_timeout, cancellation), "The source didn't end.");
                }
                while (!last);
            }
            catch (Exception exception)
            {
                failures.Enqueue(exception.ToString());
            }
        }

        bool OpenAndRead(AssetContentSource source, bool read)
        {
            Result<Stream> result = source.OpenRead();
            if (!result.TryGetValue(out Stream? stream))
            {
                AssertUnavailable(result);
                return false;
            }

            using (stream)
            {
                Assert.True(!read || ReadToEnd(stream).AsSpan().SequenceEqual(content), "The bytes read aren't the entry's.");
            }

            return true;
        }
    }

    [Theory]
    [InlineData(ReaderCompression.Deflate)]
    [InlineData(ReaderCompression.Brotli)]
    public void CompressedEntry_IsRefused(ReaderCompression compression)
    {
        using AssetPack pack = Open(Noise(40), (WriterCompression)compression);

        ArgumentException error = Assert.Throws<ArgumentException>("index", () => new AssetContentSource(pack, SourceIndex));

        Assert.Contains(
            $"game.bepack: entry 1 Compression {compression}, but only an uncompressed entry can be read as a stream",
            error.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_Misuse_Throws()
    {
        using AssetPack pack = Open(Noise(40));

        _ = Assert.Throws<ArgumentNullException>("pack", () => new AssetContentSource(null!, SourceIndex));
        _ = Assert.Throws<ArgumentOutOfRangeException>("index", () => new AssetContentSource(pack, -1));
        _ = Assert.Throws<ArgumentOutOfRangeException>("index", () => new AssetContentSource(pack, pack.EntryCount));
    }

    private static void AssertUnavailable(Result<Stream> result)
    {
        Assert.True(result.IsFailure, "Expected no stream.");
        Assert.Equal(
            new EngineError(
                ErrorKind.Unavailable,
                $"asset {TestPacks.SecondId}: its content can't be opened, because the asset was released or its pack disposed"),
            result.Error);
    }

    // A few bytes at a time, so that streams that shared a position would take bytes from each other.
    private static byte[] ReadToEnd(Stream stream)
    {
        using var read = new MemoryStream();
        stream.CopyTo(read, bufferSize: 7);
        return read.ToArray();
    }

    private static byte[] Noise(int size)
    {
        byte[] bytes = new byte[size];
        new Random(834).NextBytes(bytes);
        return bytes;
    }

    private static AssetPack Open(byte[] content, WriterCompression compression = WriterCompression.None) =>
        AssetPack.Open(new MemoryStream(PackOf(content, compression)), "game.bepack").Value;

    // A pack whose entry 1 is the given one, between two of 17 and 7 bytes. The ids ascend, so the entries keep this order.
    private static byte[] PackOf(byte[] content, WriterCompression compression = WriterCompression.None) => PackWriter.Write(
    [
        new(TestPacks.FirstId, "BLOB", Enumerable.Repeat((byte)0x11, 17).ToArray()),
        new(TestPacks.SecondId, "ASTM", content) { Compression = compression },
        new(TestPacks.ThirdId, "BLOB", Enumerable.Repeat((byte)0x33, 7).ToArray()),
    ]);

    // A source that several threads open, its pack, and whether it was ended.
    private sealed class SharedSource(AssetPack pack, AssetContentSource source, ManualResetEventSlim ended)
    {
        public AssetPack Pack { get; } = pack;

        public AssetContentSource Source { get; } = source;

        public ManualResetEventSlim Ended { get; } = ended;
    }
}
