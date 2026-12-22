using System;
using System.Collections.Concurrent;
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

    // True once the thread waits, which it does nowhere but at the pack's lock; false when it ends without waiting.
    private static bool WaitsForLock(Thread thread)
    {
        bool waits = false;
        _ = SpinWait.SpinUntil(() => (waits = (thread.ThreadState & ThreadState.WaitSleepJoin) != 0) || !thread.IsAlive, _timeout);
        return waits;
    }

    private static void AssertDisposed(Exception? thrown) =>
        Assert.Equal(typeof(AssetPack).FullName, Assert.IsType<ObjectDisposedException>(thrown).ObjectName);

    private static string Id(int n) => new Guid(n + 1, 0, 0, new byte[8]).ToString();

    private static byte[] Noise(int size, int seed)
    {
        byte[] bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }
}
