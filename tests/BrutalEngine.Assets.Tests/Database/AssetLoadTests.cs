using System;
using System.Threading;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;
using PackCompression = BrutalEngine.Assets.Tests.Packs.PackCompression;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>The two steps of a load by themselves. What a load gives and refuses is in <see cref="LoadNowTests"/>.</summary>
public sealed class AssetLoadTests : IDisposable
{
    private readonly TrackingStream _stream = new(PackWriter.Write([Entry(1, "hero") with { Content = [1, 2, 3] }]));
    private readonly AssetPack _pack;

    public AssetLoadTests() => _pack = AssetPack.Open(_stream, "game.bepack").Value;

    public void Dispose()
    {
        _pack.Dispose();
        _stream.Dispose();
    }

    [Fact]
    public void Steps_ReadThenCallTheLoader()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        TestLoader loader = new("hero");
        AssetLoad load = Create(loader, logger);

        load.Read();
        Assert.Empty(loader.Calls);
        Assert.Null(load.Asset);

        // The second step has the bytes already.
        _stream.BeforeRead = (_, _) => throw new NotSupportedException("no reads today");
        load.CallLoader();

        Assert.Equal("010203", Assert.Single(loader.Calls).Data);
        Assert.Same(Assert.Single(loader.Loaded), load.Asset);
        Assert.Equal((null, null), (load.Error, load.Exception));
    }

    [Fact]
    public void ReadFails_LoaderIsNotCalled()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        TestLoader loader = new("hero");
        AssetLoad load = Create(loader, logger);
        _pack.Dispose();

        load.Read();
        load.CallLoader();

        Assert.Empty(loader.Calls);
        Assert.Equal(ErrorKind.Unavailable, load.Error?.Kind);
        Assert.Equal((null, null), (load.Asset, load.Exception));
    }

    // It is for the thread that takes the load, so the one that runs a step never sees it.
    [Theory]
    [InlineData("the stream of the pack", 0)]
    [InlineData("the log", 1)]
    public void ExceptionOutOfAStep_IsKept(string cause, int calls)
    {
        FullSink sink = new();
        using Logger logger = new(new LoggerOptions { Sinks = [sink] });
        NotSupportedException unread = new("no reads today");
        TestLoader loader = new("hero") { OnCall = () => throw new TimeoutException("not ready") };
        AssetLoad load = Create(loader, logger);
        _stream.BeforeRead = cause == "the log" ? null : (_, _) => throw unread;

        load.Read();
        load.CallLoader();

        Assert.Same(cause == "the log" ? Assert.Single(sink.Thrown) : unread, load.Exception);
        Assert.Equal((null, null), (load.Asset, load.Error));
        Assert.Equal(calls, loader.Calls.Count);
    }

    [Theory]
    [InlineData(AssetContentMode.Bytes)]
    [InlineData(AssetContentMode.Stream)]
    public void CancelledBeforeAStep_DoesNothing(AssetContentMode content)
    {
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        using CancellationTokenSource first = new();
        using CancellationTokenSource second = new();
        TestLoader loader = new("hero") { TraitsToGive = new() { Content = content } };
        AssetLoad unread = Create(loader, logger, first);
        AssetLoad read = Create(loader, logger, second);
        read.Read();
        Assert.True(read.IsOpen);
        int reads = 0;
        _stream.BeforeRead = (_, _) => reads++;

        unread.Cancel();
        unread.Read();
        unread.CallLoader();
        read.Cancel();
        read.CallLoader();

        Assert.Equal(0, reads);
        Assert.Empty(loader.Calls);
        Assert.Null(unread.Content);
        Assert.Equal(content == AssetContentMode.Stream, read.Content is not null);
        Assert.True(read.Content?.OpenRead().IsFailure ?? true);
        Assert.All([unread, read], load => Assert.Equal((null, ErrorKind.Cancelled, null), (load.Asset, load.Error?.Kind, load.Exception)));
    }

    // What is stored isn't Deflate, which only decompressing it finds.
    [Theory]
    [InlineData(false, ErrorKind.InvalidData)]
    [InlineData(true, ErrorKind.Cancelled)]
    public void CancelledDuringTheRead_IsNotDecompressed(bool isCancelled, ErrorKind expected)
    {
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        using CancellationTokenSource source = new();
        using TrackingStream stream = new(PackWriter.Write([Entry(1, "hero") with { Content = new byte[40], Compression = PackCompression.Deflate, Stored = [7] }]));
        using AssetPack pack = AssetPack.Open(stream, "game.bepack").Value;
        TestLoader loader = new("hero");
        AssetLoad load = Create(loader, logger, source, pack);
        stream.AfterRead = _ =>
        {
            if (isCancelled)
            {
                load.Cancel();
            }
        };

        load.Read();

        Assert.Equal((null, expected, null), (load.Asset, load.Error?.Kind, load.Exception));
    }

    private AssetLoad Create(TestLoader loader, Logger logger, CancellationTokenSource? cancellation = null, AssetPack? pack = null) =>
        new(pack ?? _pack, 0, new LoaderSlot<Hero>(loader, loader.Traits), new LoadedDependencies([]), logger.CreateCategory("Assets")) { Cancellation = cancellation };
}
