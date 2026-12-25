using System;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using BrutalEngine.Rendering2D.Tests.Planning;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Rendering;

/// <summary>
/// <see cref="Renderer2D.CreateRetainedBatch"/>, and what a batch and its renderer give back when they are disposed.
/// </summary>
public sealed class RetainedBatchCreationTests
{
    [Theory]
    [InlineData(1, null)]
    [InlineData(100, "Chunk 3, 4")]
    [InlineData(65_536, "")]
    public void Create_MakesTheMemoryAndTheBuffer(int capacity, string? debugName)
    {
        using RendererRig rig = new();
        _ = rig.Renderer;
        int asked = rig.Recorder.Created.Count;
        (int blocks, int objects) = Live(rig);

        RetainedBatch2D batch = rig.Renderer.CreateRetainedBatch(new RetainedBatch2DOptions { Capacity = capacity, DebugName = debugName }).Value;

        Assert.Equal((capacity, 0, false, default(Rect2D)), (batch.Capacity, batch.Count, batch.IsDirty, batch.LocalBounds));
        Assert.Equal((ulong)capacity * 48, rig.RendererMemory.LastByteCount);
        BufferDescription expected = new() { Size = capacity * 48L, Usage = BufferUsage.Vertex | BufferUsage.CopyDestination, Memory = MemoryIntent.GpuOnly, DebugName = debugName };
        Assert.Equal(expected, Assert.Single(rig.Recorder.Created[asked..]));
        Assert.Equal((blocks + 1, objects + 1), Live(rig));
        Assert.Equal(1, rig.Renderer.RetainedBatches);
    }

    // The steps in their order. A lost device recovered by its handler, in the middle of the call, is usable again at the end.
    [Theory]
    [InlineData("memory", true)]
    [InlineData("memory, unexpected", true)]
    [InlineData("buffer", false)]
    [InlineData("buffer, thrown", true)]
    [InlineData("buffer, lost", false)]
    [InlineData("buffer, lost and recovered", false)]
    public void FailedStep_LeavesNothing(string step, bool throws)
    {
        using RendererRig rig = new();
        RetainedBatch2DOptions options = new() { Capacity = 8 };
        RetainedBatch2D other = rig.Renderer.CreateRetainedBatch(options).Value;
        (int, int) before = Live(rig);
        int asked = rig.Recorder.Created.Count;
        bool isLost = step.StartsWith("buffer, lost", StringComparison.Ordinal);
        Exception unexpected = new TimeoutException("Not one the contract names.");
        if (step.StartsWith("memory", StringComparison.Ordinal))
        {
            rig.RendererMemory.FailAfter = 0;
            rig.RendererMemory.Failure = step == "memory" ? rig.RendererMemory.Failure : unexpected;
        }
        else
        {
            rig.Recorder.FailAt = asked;
            rig.Recorder.Exception = step == "buffer, thrown" ? unexpected : null;
            rig.Recorder.Error = new EngineError(isLost ? ErrorKind.Unavailable : ErrorKind.OutOfMemory, "Scripted by the test.", 7);
        }

        if (step == "buffer, lost and recovered")
        {
            rig.Device.DeviceLost += (_, _) => Assert.True(rig.Device.Recover().IsSuccess);
        }

        if (throws)
        {
            Exception thrown = Assert.ThrowsAny<Exception>(() => rig.Renderer.CreateRetainedBatch(options));
            Assert.Same(step == "memory" ? rig.RendererMemory.Failure : unexpected, thrown);
        }
        else
        {
            Assert.Equal(rig.Recorder.Error, rig.Renderer.CreateRetainedBatch(options).Error);
        }

        // Without memory the device isn't asked. The other batch is all there is.
        Assert.Equal(step.StartsWith("memory", StringComparison.Ordinal), rig.Recorder.Created.Count == asked);
        Assert.Equal(before, Live(rig));
        Assert.Equal((1, step == "buffer, lost"), (rig.Renderer.RetainedBatches, rig.Device.IsLost));
        Assert.False(other.IsDisposed);

        // The next one works, once the device does.
        rig.Recorder.FailAt = -1;
        if (rig.Device.IsLost)
        {
            Assert.True(rig.Device.Recover().IsSuccess);
        }

        Assert.Equal(8, rig.Renderer.CreateRetainedBatch(options).Value.Capacity);
        Assert.Equal(2, rig.Renderer.RetainedBatches);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(0, false)]
    [InlineData(65_537, false)]
    [InlineData(65_536, true)]
    // The options are checked before the device.
    [InlineData(null, true)]
    [InlineData(0, true)]
    public void Refused_MakesNothing(int? capacity, bool lost)
    {
        using RendererRig rig = new();
        _ = rig.Renderer;
        if (lost)
        {
            rig.LoseDevice();
        }

        int asked = rig.Recorder.Created.Count;
        long blocks = rig.RendererMemory.TotalAllocations;
        RetainedBatch2DOptions? options = capacity is { } given ? new RetainedBatch2DOptions { Capacity = given } : null;

        if (capacity == 65_536)
        {
            EngineError error = rig.Renderer.CreateRetainedBatch(options!).Error;
            Assert.Equal((ErrorKind.Unavailable, "Renderer2D.CreateRetainedBatch: the device is lost. Recover it before creating a batch."), (error.Kind, error.Message));
        }
        else
        {
            ArgumentException e = Assert.ThrowsAny<ArgumentException>(() => rig.Renderer.CreateRetainedBatch(options!));
            Assert.Equal((capacity is null ? typeof(ArgumentNullException) : typeof(ArgumentOutOfRangeException), "options"), (e.GetType(), e.ParamName));
        }

        Assert.Equal((asked, blocks, 0), (rig.Recorder.Created.Count, rig.RendererMemory.TotalAllocations, rig.Renderer.RetainedBatches));
    }

    [Fact]
    public void Dispose_FreesTheMemoryAndTheBuffer()
    {
        using RendererRig rig = new();
        _ = rig.Renderer;
        (int blocks, int objects) = Live(rig);
        RetainedBatch2DOptions options = new() { Capacity = 8 };
        RetainedBatch2D[] batches = [.. Enumerable.Range(0, 4).Select(_ => rig.Renderer.CreateRetainedBatch(options).Value)];

        // One in the middle, twice, then the first and the last.
        foreach ((int index, int left) in (ReadOnlySpan<(int, int)>)[(1, 3), (1, 3), (0, 2), (3, 1)])
        {
            batches[index].Dispose();
            Assert.Equal((left, (blocks + left, objects + left)), (rig.Renderer.RetainedBatches, Live(rig)));
        }

        // The renderer disposes what is left, and a batch can be disposed after it.
        rig.Renderer.Dispose();
        Assert.True(batches[2].IsDisposed);
        rig.RendererMemory.ThrowIfLeaks();
        rig.Device.ThrowIfLeaks();
        batches[2].Dispose();
    }

    // The device has destroyed the buffers by then, and says so. Everything else is freed all the same.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeviceDisposedFirst_StillFreesTheMemory(bool byRenderer)
    {
        using RendererRig rig = new();
        PlanningAllocator memory = new();
        GraphicsDevice device = GraphicsDevice.Create(rig.Backend, new GraphicsDeviceOptions { Logger = rig.Options.Logger }).Value;
        Renderer2D renderer = Renderer2D.Create(rig.Options with { Device = device, Allocator = memory }).Value;
        RetainedBatch2D[] batches = [renderer.CreateRetainedBatch(new RetainedBatch2DOptions { Capacity = 8 }).Value, renderer.CreateRetainedBatch(new RetainedBatch2DOptions { Capacity = 8 }).Value];
        _ = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = renderer }).Value;
        device.Dispose();
        int blocks = memory.LiveAllocations;
        int lines = rig.Log.Count;

        if (!byRenderer)
        {
            AssertThrows(batches[0].Dispose);
            Assert.Equal((blocks - 1, 1), (memory.LiveAllocations, renderer.RetainedBatches));
            batches[0].Dispose();
        }

        AssertThrows(renderer.Dispose);

        // The material set too, without its warning.
        Assert.All(batches, batch => Assert.True(batch.IsDisposed));
        Assert.Null(renderer.Materials);
        Assert.Equal(lines, rig.Log.Count);
        memory.ThrowIfLeaks();
        renderer.Dispose();
        batches[1].Dispose();

        static void AssertThrows(Action dispose) =>
            Assert.Equal(typeof(GraphicsDevice).FullName, Assert.Throws<ObjectDisposedException>(dispose).ObjectName);
    }

    // The allocator only has to outlive the renderer, which has disposed the batch by then.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisposedAgain_LeavesTheAllocatorAlone(bool byRenderer)
    {
        using RendererRig rig = new();
        PlanningAllocator memory = new();
        FragileAllocator allocator = new(memory);
        Renderer2D renderer = Renderer2D.Create(rig.Options with { Allocator = allocator }).Value;
        RetainedBatch2D batch = renderer.CreateRetainedBatch(new RetainedBatch2DOptions { Capacity = 8 }).Value;
        if (!byRenderer)
        {
            batch.Dispose();
        }

        renderer.Dispose();
        memory.ThrowIfLeaks();
        allocator.HasEnded = true;

        batch.Dispose();

        Assert.True(batch.IsDisposed);
    }

    // The allocator frees the first batch's block and then throws. A second Free of it would be an exception of its own.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FreeThatThrows_StillDestroysTheBuffer(bool byRenderer)
    {
        using RendererRig rig = new();
        PlanningAllocator memory = new();
        FragileAllocator allocator = new(memory);
        Renderer2D renderer = Renderer2D.Create(rig.Options with { Allocator = allocator }).Value;
        RetainedBatch2DOptions options = new() { Capacity = 8 };
        RetainedBatch2D[] batches = [renderer.CreateRetainedBatch(options).Value, renderer.CreateRetainedBatch(options).Value];
        TimeoutException thrown = new("Not one the contract names.");
        allocator.AfterNextFree = thrown;

        Assert.Same(thrown, Assert.Throws<TimeoutException>(byRenderer ? renderer.Dispose : batches[0].Dispose));

        Assert.Equal((true, byRenderer), (batches[0].IsDisposed, batches[1].IsDisposed));
        batches[0].Dispose();
        renderer.Dispose();
        memory.ThrowIfLeaks();
        rig.Device.ThrowIfLeaks();
    }

    private static (int Blocks, int Objects) Live(RendererRig rig) => (rig.RendererMemory.LiveAllocations, rig.Device.Statistics.LiveObjects);

    // Throws at every call once its owner has ended it, or once right after it has freed a block.
    private sealed unsafe class FragileAllocator(INativeAllocator inner) : INativeAllocator
    {
        public bool HasEnded { get; set; }

        public Exception? AfterNextFree { get; set; }

        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
        {
            ObjectDisposedException.ThrowIf(HasEnded, this);
            return inner.Allocate(byteCount, alignment, callerFile, callerLine);
        }

        public void Free(void* memory)
        {
            ObjectDisposedException.ThrowIf(HasEnded, this);
            inner.Free(memory);
            if (AfterNextFree is { } exception)
            {
                AfterNextFree = null;
                throw exception;
            }
        }
    }
}
