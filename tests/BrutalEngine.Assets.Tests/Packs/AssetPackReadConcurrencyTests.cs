using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using Xunit;
using ReaderCompression = BrutalEngine.Assets.Packs.PackCompression;

namespace BrutalEngine.Assets.Tests.Packs;

public sealed class AssetPackReadConcurrencyTests
{
    private const string PackName = "game.bepack";
    private const int ChunkSize = 262_144;

    // The size of PackOfContentAndView's entry 1, the pack's last bytes.
    private const int ViewSize = 10;

    private const int ReaderCount = 8;
    private const int ReadsPerReader = 60;

    // Bounds every wait, so a hang fails its row.
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public void ParallelReads_Correct()
    {
        // Every compression, up to three chunks each.
        int[] sizes = [0, 1, 40, 5_000, 70_000, ChunkSize, ChunkSize + 1, 600_000];
        PackEntry[] entries =
        [
            .. sizes.SelectMany((size, i) => Enumerable.Range(size == 0 ? 2 : 0, size == 0 ? 1 : 3)
                .Select(c => new PackEntry(Id((3 * i) + c), "BLOB", Noise(size, (3 * i) + c)) { Compression = (PackCompression)(2 - c) })),
        ];

        // The yield lets another reader in between a chunk's seek and its read, if nothing keeps it out.
        var stream = new TrackingStream(PackWriter.Write(entries)) { BeforeRead = (_, _) => Thread.Yield() };
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;
        using var barrier = new Barrier(ReaderCount);
        ConcurrentQueue<string> failures = [];
        int correct = 0;
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        Thread[] readers =
        [
            .. Enumerable.Range(0, ReaderCount).Select(seed => new Thread(() =>
            {
                try
                {
                    var random = new Random(seed);
                    Assert.True(barrier.SignalAndWait(_timeout, cancellation));
                    for (int i = 0; i < ReadsPerReader; i++)
                    {
                        PackEntry entry = entries[random.Next(entries.Length)];
                        Assert.True(pack.TryFind(AssetId.Parse(entry.Id), out int index));
                        byte[] content = new byte[entry.Content.Length];
                        pack.ReadContent(index, content).ThrowIfFailed();
                        Assert.True(content.AsSpan().SequenceEqual(entry.Content), "The bytes read aren't the ones written.");
                        _ = Interlocked.Increment(ref correct);
                    }
                }
                catch (Exception exception)
                {
                    failures.Enqueue(exception.ToString());
                }
            })
            { IsBackground = true }),
        ];
        Array.ForEach(readers, reader => reader.Start());

        Assert.All(readers, reader => Assert.True(reader.Join(_timeout)));
        Assert.Empty(failures);
        Assert.Equal(ReaderCount * ReadsPerReader, correct);
    }

    [Fact]
    public void ParallelReadsAndViews_Correct()
    {
        // Uncompressed entries of up to three chunks, which both ways of reading take, and a compressed one.
        int[] sizes = [0, 1, 5_000, ChunkSize, ChunkSize + 1, 600_000];
        PackEntry[] entries =
        [
            .. sizes.Select((size, i) => new PackEntry(Id(i), "BLOB", Noise(size, i))),
            new(Id(sizes.Length), "BLOB", Noise(300_000, sizes.Length)) { Compression = PackCompression.Deflate },
        ];
        var stream = new TrackingStream(PackWriter.Write(entries)) { BeforeRead = (_, _) => Thread.Yield() };
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;
        using var barrier = new Barrier(ReaderCount);
        ConcurrentQueue<string> failures = [];
        int correct = 0;
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        Thread[] readers =
        [
            .. Enumerable.Range(0, ReaderCount).Select(seed => Worker(failures, () =>
            {
                var random = new Random(seed);
                Assert.True(barrier.SignalAndWait(_timeout, cancellation));
                for (int i = 0; i < ReadsPerReader; i++)
                {
                    int index = random.Next(entries.Length); // The ids ascend, so the entries keep this order.
                    byte[] read = new byte[entries[index].Content.Length];
                    if (entries[index].Compression != PackCompression.None || random.Next(2) == 0)
                    {
                        pack.ReadContent(index, read).ThrowIfFailed();
                    }
                    else
                    {
                        // The end first, so the view seeks back.
                        using Stream view = pack.OpenContent(index).Value;
                        int middle = random.Next(read.Length + 1);
                        view.Position = middle;
                        view.ReadExactly(read.AsSpan(middle));
                        view.Position = 0;
                        view.ReadExactly(read.AsSpan(0, middle));
                    }

                    AssertBytes(entries[index].Content, read);
                    _ = Interlocked.Increment(ref correct);
                }
            })),
        ];
        Array.ForEach(readers, reader => reader.Start());

        Assert.All(readers, reader => Assert.True(reader.Join(_timeout)));
        Assert.Empty(failures);
        Assert.Equal(ReaderCount * ReadsPerReader, correct);
    }

    [Theory]
    [InlineData(ReaderCompression.None)]
    [InlineData(ReaderCompression.Deflate)]
    [InlineData(ReaderCompression.Brotli)]
    public void WaitingView_IsServedBeforeTheNextChunk(ReaderCompression compression)
    {
        // Noise, so the stored bytes take three chunks with every compression.
        byte[] content = Noise(600_000, 1);
        byte[] bytes = PackOfContentAndView(content, compression);
        var stream = new TrackingStream(bytes);
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;
        using Stream view = pack.OpenContent(1).Value;
        ConcurrentQueue<string> failures = [];
        byte[] viewed = new byte[ViewSize];
        byte[] read = new byte[content.Length];
        Thread viewer = Worker(failures, () => Assert.Equal(ViewSize, view.Read(viewed)));
        Thread reader = Worker(failures, () => pack.ReadContent(0, read).ThrowIfFailed());
        bool waited = false;
        List<long> reads = [];
        stream.BeforeRead = (position, _) =>
        {
            reads.Add(position);
            if (reads.Count == 1)
            {
                // The content read holds the lock here, for its first chunk.
                viewer.Start();
                waited = WaitsForLock(viewer);
            }
        };

        reader.Start();

        Assert.True(reader.Join(_timeout), "The content read didn't end.");
        Assert.True(waited, "The view didn't wait for the content read.");
        Assert.True(viewer.Join(_timeout));
        Assert.Empty(failures);
        Assert.Equal([reads[0], bytes.Length - ViewSize, reads[0] + ChunkSize, reads[0] + (2 * ChunkSize)], reads);
        AssertBytes(content, read);
        AssertBytes(Noise(ViewSize, 2), viewed);
    }

    [Fact]
    public void WaitingView_IsServedBeforeTheNextRead()
    {
        // A view that waits during one content read goes before the first chunk of the next one, which the same thread
        // starts at once. The entry is tiny, so that the next read nearly always asks for the lock before the view has
        // woken up. Sometimes the view is faster, and then a read that doesn't give way shows nothing: hence the rounds.
        const int Rounds = 100;
        byte[] content = Noise(16, 1);
        byte[] bytes = PackOfContentAndView(content);
        var stream = new TrackingStream(bytes);
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;
        ConcurrentQueue<string> failures = [];
        List<long> reads = [];
        int waited = 0;
        int inOrder = 0;
        Thread reader = Worker(failures, () =>
        {
            byte[] read = new byte[content.Length];
            for (int round = 0; round < Rounds; round++)
            {
                using Stream view = pack.OpenContent(1).Value;
                Thread viewer = Worker(failures, () => Assert.Equal(ViewSize, view.Read(new byte[ViewSize])));
                reads.Clear();
                stream.BeforeRead = (position, _) =>
                {
                    reads.Add(position);
                    if (reads.Count == 1)
                    {
                        // The first content read holds the lock here.
                        viewer.Start();
                        waited += WaitsForLock(viewer) ? 1 : 0;
                    }
                };

                pack.ReadContent(0, read).ThrowIfFailed();
                pack.ReadContent(0, read).ThrowIfFailed();

                Assert.True(viewer.Join(_timeout));
                inOrder += reads.Count == 3 && reads[1] == bytes.Length - ViewSize ? 1 : 0; // Content, view, content.
            }
        });

        reader.Start();

        Assert.True(reader.Join(_timeout), "The content reads didn't end.");
        Assert.Empty(failures);
        Assert.Equal(Rounds, waited);
        Assert.Equal(Rounds, inOrder);
    }

    [Fact]
    public void TwoWaitingViews_ContentReadStillEnds()
    {
        byte[] content = Noise(600_000, 1);
        byte[] bytes = PackOfContentAndView(content);
        var stream = new TrackingStream(bytes);
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;
        ConcurrentQueue<string> failures = [];
        bool stop = false;

        // Three views, so that two wait while the third reads.
        Thread[] viewers =
        [
            .. Enumerable.Range(0, 3).Select(_ => Worker(failures, () =>
            {
                // Read after read, until the content read has ended.
                using Stream view = pack.OpenContent(1).Value;
                byte[] viewed = new byte[ViewSize];
                while (!Volatile.Read(ref stop))
                {
                    view.Position = 0;
                    Assert.Equal(ViewSize, view.Read(viewed));
                    AssertBytes(Noise(ViewSize, 2), viewed);
                }
            })),
        ];
        List<bool> contentReads = [];
        stream.BeforeRead = (position, size) =>
        {
            contentReads.Add(position < bytes.Length - ViewSize);
            if (contentReads.Count == 1)
            {
                Array.ForEach(viewers, viewer => viewer.Start());
            }

            // Each read goes on only once every other view waits, so at any time until the content read ends a view is
            // waiting: a content read that waited for all of them would never go on.
            foreach (Thread viewer in viewers.Where(viewer => viewer != Thread.CurrentThread))
            {
                _ = WaitsForLock(viewer);
            }
        };
        byte[] read = new byte[content.Length];
        Thread reader = Worker(failures, () => pack.ReadContent(0, read).ThrowIfFailed());

        reader.Start();
        bool ended = reader.Join(_timeout);
        Volatile.Write(ref stop, true);

        Assert.All(viewers, viewer => Assert.True(viewer.Join(_timeout)));
        Assert.True(ended, "The content read didn't end while views were waiting.");
        Assert.Empty(failures);
        AssertBytes(content, read);
        Assert.Equal(3, contentReads.Count(isContent => isContent));
        Assert.DoesNotContain((true, true), contentReads.Zip(contentReads.Skip(1))); // A view read between every two chunks.
    }

    [Theory]
    [InlineData(typeof(ObjectDisposedException))] // The pack is disposed while the view waits.
    [InlineData(typeof(IOException))] // The view's read fails in the stream.
    [InlineData(typeof(ThreadInterruptedException))] // Its wait for the lock is interrupted.
    public void WaitingView_Throws_ContentReadGoesOn(Type viewFailure)
    {
        byte[] content = Noise(600_000, 1);
        byte[] bytes = PackOfContentAndView(content);
        var stream = new TrackingStream(bytes, failReadsFrom: viewFailure == typeof(IOException) ? bytes.Length - ViewSize : long.MaxValue);
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;
        using Stream view = pack.OpenContent(1).Value;
        ConcurrentQueue<string> failures = [];
        byte[] read = new byte[content.Length];
        Exception? viewThrew = null;
        Exception? readThrew = null;
        Thread viewer = Worker(failures, () => viewThrew = Record.Exception(() => { _ = view.Read(new byte[ViewSize]); }));
        Thread reader = Worker(failures, () => readThrew = Record.Exception(() => pack.ReadContent(0, read).ThrowIfFailed()));
        bool waited = false;
        int chunks = 0;
        stream.AfterRead = position =>
        {
            if (++chunks > 1)
            {
                return;
            }

            // The first chunk is read, and this thread still holds the lock, which is re-entrant.
            viewer.Start();
            waited = WaitsForLock(viewer);
            if (viewFailure == typeof(ObjectDisposedException))
            {
                pack.Dispose();
            }
            else if (viewFailure == typeof(ThreadInterruptedException))
            {
                viewer.Interrupt();
                _ = viewer.Join(_timeout);
            }
        };

        reader.Start();

        Assert.True(reader.Join(_timeout), "The content read didn't end.");
        Assert.True(waited, "The view didn't wait for the content read.");
        Assert.True(viewer.Join(_timeout));
        Assert.Empty(failures);
        Assert.IsType(viewFailure, viewThrew);
        if (viewFailure == typeof(ObjectDisposedException))
        {
            AssertDisposed(viewThrew);
            AssertDisposed(readThrew);
            Assert.Equal(1, pack.ReadLockHolds); // The first chunk's: a hold that finds the pack disposed doesn't count.
        }
        else
        {
            Assert.Null(readThrew);
            AssertBytes(content, read);
        }
    }

    [Fact]
    public void NestedRead_WhileAViewWaits_Ends()
    {
        // The pack's stream reads the pack again, in the lock that the waiting view can't get until both reads are done.
        byte[] content = Noise(1_000, 1);
        var stream = new TrackingStream(PackOfContentAndView(content));
        AssetPack pack = AssetPack.Open(stream, PackName).Value;
        Stream view = pack.OpenContent(1).Value;
        ConcurrentQueue<string> failures = [];
        byte[] nested = new byte[content.Length];
        Thread viewer = Worker(failures, () => Assert.Equal(ViewSize, view.Read(new byte[ViewSize])));
        Thread reader = Worker(failures, () => pack.ReadContent(0, new byte[content.Length]).ThrowIfFailed());
        bool waited = false;
        stream.AfterRead = _ =>
        {
            stream.AfterRead = null;
            viewer.Start();
            waited = WaitsForLock(viewer);
            pack.ReadContent(0, nested).ThrowIfFailed();
            using Stream nestedView = pack.OpenContent(0).Value;
            Assert.Equal(content[0], nestedView.ReadByte());
        };

        reader.Start();

        // Nothing is disposed when this fails: the reader would still hold the lock.
        Assert.True(reader.Join(_timeout), "The nested read didn't end.");
        Assert.True(waited, "The view didn't wait for the content read.");
        Assert.True(viewer.Join(_timeout));
        Assert.Empty(failures);
        AssertBytes(content, nested);
        Assert.Equal(2, pack.ReadLockHolds); // The reader's and the viewer's: the holds inside the reader's don't count.
        view.Dispose();
        pack.Dispose();
    }

    [Fact]
    public void Dispose_DuringRead_WaitsForTheChunk()
    {
        byte[] content = Noise(1_000, 1);
        var stream = new TrackingStream(PackWriter.Write([new(Id(0), "BLOB", content)]));
        AssetPack pack = AssetPack.Open(stream, PackName).Value;
        var disposer = new Thread(pack.Dispose) { IsBackground = true };
        bool waited = false;
        int disposedDuringRead = -1;
        stream.BeforeRead = (_, _) =>
        {
            // The reader holds the lock here.
            disposer.Start();
            waited = WaitsForLock(disposer);
            disposedDuringRead = stream.DisposeCount;
        };
        byte[] read = new byte[content.Length];

        Result result = pack.ReadContent(0, read);

        Assert.True(waited, "Dispose didn't wait for the read.");
        Assert.Equal(0, disposedDuringRead);
        Assert.True(result.IsSuccess);
        Assert.Equal(content, read);
        Assert.True(disposer.Join(_timeout));
        Assert.Equal(1, stream.DisposeCount);
        AssertDisposed(Record.Exception(() => { _ = pack.ReadContent(0, read); }));
    }

    [Fact]
    public void Dispose_TwiceDuringRead_ClosesOnce()
    {
        byte[] content = Noise(1_000, 1);
        var stream = new TrackingStream(PackOfContentAndView(content));
        AssetPack pack = AssetPack.Open(stream, PackName).Value;
        ConcurrentQueue<string> failures = [];
        Thread[] disposers = [Worker(failures, pack.Dispose), Worker(failures, pack.Dispose)];
        bool bothWaited = false;
        int disposedDuringRead = -1;
        stream.BeforeRead = (_, _) =>
        {
            // The reader holds the lock here.
            Array.ForEach(disposers, disposer => disposer.Start());
            bothWaited = disposers.All(WaitsForLock);
            disposedDuringRead = stream.DisposeCount;
        };
        byte[] read = new byte[content.Length];

        Result result = pack.ReadContent(0, read);

        Assert.True(bothWaited, "A Dispose didn't wait for the read.");
        Assert.Equal(0, disposedDuringRead);
        Assert.True(result.IsSuccess);
        AssertBytes(content, read);
        Assert.All(disposers, disposer => Assert.True(disposer.Join(_timeout)));
        Assert.Empty(failures);
        Assert.Equal(1, stream.DisposeCount);
    }

    [Fact]
    public void Dispose_WhileReadWaitsForTheLock_ReadThrows()
    {
        var stream = new TrackingStream(PackWriter.Write([new(Id(0), "BLOB", Noise(1_000, 1)), new(Id(1), "BLOB", Noise(10, 2))]));
        AssetPack pack = AssetPack.Open(stream, PackName).Value;
        Exception? thrown = null;
        var waiter = new Thread(() => thrown = Record.Exception(() => { _ = pack.ReadContent(1, new byte[10]); })) { IsBackground = true };
        bool waited = false;
        stream.AfterRead = _ =>
        {
            // This thread holds the lock, which is re-entrant: the pack is disposed before the waiting read gets it.
            waiter.Start();
            waited = WaitsForLock(waiter);
            pack.Dispose();
        };

        Result result = pack.ReadContent(0, new byte[1_000]);

        Assert.True(waiter.Join(_timeout));
        Assert.True(waited, "The second read didn't wait for the first.");
        Assert.True(result.IsSuccess); // Its only chunk was read before the pack was disposed.
        AssertDisposed(thrown);
    }

    [Theory]
    [InlineData(ReaderCompression.None)]
    [InlineData(ReaderCompression.Deflate)]
    [InlineData(ReaderCompression.Brotli)]
    public void Dispose_BetweenTwoChunks_ReadThrows(ReaderCompression compression)
    {
        PackEntry entry = new(Id(0), "BLOB", Noise(ChunkSize + 1, 1)) { Compression = (PackCompression)compression };
        var stream = new TrackingStream(PackWriter.Write([entry]));
        AssetPack pack = AssetPack.Open(stream, PackName).Value;
        stream.AfterRead = _ => pack.Dispose(); // The first chunk is read; the lock is re-entrant.

        Exception? thrown = Record.Exception(() => { _ = pack.ReadContent(0, new byte[ChunkSize + 1]); });

        AssertDisposed(thrown);
        Assert.Equal(1, stream.DisposeCount);
    }

    [Fact]
    public void Read_StreamThrowsAnotherException_PropagatesAndFreesTheLock()
    {
        byte[] bytes = PackWriter.Write([new(Id(0), "BLOB", Noise(16, 1)), new(Id(1), "BLOB", Noise(10, 2))]);
        var failure = new InvalidOperationException("Injected.");
        var stream = new TrackingStream(bytes, failReadsFrom: bytes.Length - 10) { Failure = () => failure };
        using AssetPack pack = AssetPack.Open(stream, PackName).Value;

        Assert.Same(failure, Record.Exception(() => { _ = pack.ReadContent(1, new byte[10]); }));

        byte[] read = new byte[16];
        var reader = new Thread(() => { _ = pack.ReadContent(0, read); }) { IsBackground = true };
        reader.Start();
        Assert.True(reader.Join(_timeout));
        Assert.Equal(Noise(16, 1), read);
    }

    // A thread, not started yet, whose exceptions go to failures instead of ending the test process. It's a background
    // thread, so one that never ends fails its row's Join and nothing more.
    private static Thread Worker(ConcurrentQueue<string> failures, Action work) =>
        new(() =>
        {
            try
            {
                work();
            }
            catch (Exception exception)
            {
                failures.Enqueue(exception.ToString());
            }
        })
        { IsBackground = true };

    // True once the thread waits, which it does nowhere but at the pack's lock; false when it ends without waiting. Not
    // for a content read that may give way to a view: that waits too.
    private static bool WaitsForLock(Thread thread)
    {
        bool waits = false;
        _ = SpinWait.SpinUntil(() => (waits = (thread.ThreadState & ThreadState.WaitSleepJoin) != 0) || !thread.IsAlive, _timeout);
        return waits;
    }

    private static void AssertDisposed(Exception? thrown) =>
        Assert.Equal(typeof(AssetPack).FullName, Assert.IsType<ObjectDisposedException>(thrown).ObjectName);

    // The content to read, and the 10 bytes of noise 2 that the views read.
    private static byte[] PackOfContentAndView(byte[] content, ReaderCompression compression = ReaderCompression.None) =>
        PackWriter.Write([new(Id(0), "BLOB", content) { Compression = (PackCompression)compression }, new(Id(1), "BLOB", Noise(ViewSize, 2))]);

    // Without the bytes in the message, as Assert.Equal would print them.
    private static void AssertBytes(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual) =>
        Assert.True(actual.SequenceEqual(expected), "The bytes read aren't the ones written.");

    private static string Id(int n) => new Guid(n + 1, 0, 0, new byte[8]).ToString();

    private static byte[] Noise(int size, int seed)
    {
        byte[] bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}
