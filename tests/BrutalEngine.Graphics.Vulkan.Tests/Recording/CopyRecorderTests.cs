using System;
using System.Linq;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// The copies (docs/design/graphics-vulkan.md section 7, "Uploads", its "The copies" bullet; section 5, "Host visibility
/// for readback"; section 13, rule 3) over the recording seam and made-up tables: each kind's one call with its handles,
/// layouts and region, the stale-id failures, the misuse throws, and the host-readback flag; and on every suitable real
/// adapter of one shared validated instance round trips of each kind, a sub-rectangle of a non-zero mip and layer, and
/// 1,000 frames that allocate nothing. Barriers are recorded raw around the copies.
/// </summary>
public sealed unsafe class CopyRecorderTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private const long WaitNanoseconds = 5_000_000_000;
    private const int Pitch = 256;
    private const int Side = 16;
    private const string RowsRegion = "buffer=512 row=32 height=0 ColorBit mip=1 layer=2 layers=1 at=(3,4,0) extent=(5,6,1) next=True";
    private static readonly VkCommandBuffer _commands = new(0x7500);

    private static nint Timeout => unchecked((nint)WaitNanoseconds);

    /// <summary>Each kind, with the texture format of its round trip and that format's texel size (from the specification).</summary>
    public static TheoryData<CommandKind, TextureFormat, int> Kinds => new()
    {
        { CommandKind.CopyBufferToBuffer, TextureFormat.Undefined, 1 },
        { CommandKind.CopyBufferToTexture, TextureFormat.Rgba16Float, 8 },
        { CommandKind.CopyTextureToBuffer, TextureFormat.R8Unorm, 1 },
        { CommandKind.CopyTextureToBuffer, TextureFormat.Depth16Unorm, 2 },
        { CommandKind.CopyTextureToTexture, TextureFormat.Rgba8Unorm, 4 },
    };

    /// <summary>Each kind with its source id, its destination id or both stale, and the error that names the first.</summary>
    public static TheoryData<CommandKind, string, string> StaleIds => new()
    {
        { CommandKind.CopyBufferToBuffer, "source", CopyRecorder.StaleBuffer },
        { CommandKind.CopyBufferToBuffer, "destination", CopyRecorder.StaleBuffer },
        { CommandKind.CopyBufferToTexture, "source", CopyRecorder.StaleBuffer },
        { CommandKind.CopyBufferToTexture, "destination", CopyRecorder.StaleTexture },
        { CommandKind.CopyBufferToTexture, "both", CopyRecorder.StaleBuffer },
        { CommandKind.CopyTextureToBuffer, "source", CopyRecorder.StaleTexture },
        { CommandKind.CopyTextureToBuffer, "destination", CopyRecorder.StaleBuffer },
        { CommandKind.CopyTextureToBuffer, "both", CopyRecorder.StaleTexture },
        { CommandKind.CopyTextureToTexture, "source", CopyRecorder.StaleTexture },
        { CommandKind.CopyTextureToTexture, "destination", CopyRecorder.StaleTexture },
    };

    [Fact]
    public void BufferToBuffer_RecordsOneCall()
    {
        FakeObjects objects = new();
        CopyBufferToBufferCommand copy = new() { Source = objects.AddBuffer(0x3401), SourceOffset = 4, Destination = objects.AddBuffer(0x3402), DestinationOffset = 8, Size = 12 };

        (Result result, RecordingCommands native, _) = Record(objects, p => p.Add(CommandKind.CopyBufferToBuffer, copy));

        Assert.True(result.IsSuccess);
        Assert.Equal(new RecordingCommands.CopyBufferCall(_commands, new VkBuffer(0x3401), new VkBuffer(0x3402), "src=4 dst=8 size=12 next=True"), Assert.Single(native.Calls));
    }

    // The texture's format (8-byte texels) sets the row length; the texture is written in TRANSFER_DST_OPTIMAL.
    [Fact]
    public void BufferToTexture_RecordsOneCallIntoTransferDst()
    {
        FakeObjects objects = new();
        CopyBufferTextureCommand rows = Rows(objects.AddBuffer(0x3401), objects.AddTexture(0x4001, TextureFormat.Rgba16Float));

        (Result result, RecordingCommands native, _) = Record(objects, p => p.Add(CommandKind.CopyBufferToTexture, rows));

        Assert.True(result.IsSuccess);
        Assert.Equal(new RecordingCommands.CopyBufferToImageCall(_commands, new VkBuffer(0x3401), new VkImage(0x4001), VkImageLayout.TransferDstOptimal, RowsRegion), Assert.Single(native.Calls));
    }

    [Fact]
    public void TextureToBuffer_RecordsOneCallFromTransferSrc()
    {
        FakeObjects objects = new();
        CopyBufferTextureCommand rows = Rows(objects.AddBuffer(0x3401), objects.AddTexture(0x4001, TextureFormat.Rgba16Float));

        (Result result, RecordingCommands native, _) = Record(objects, p => p.Add(CommandKind.CopyTextureToBuffer, rows));

        Assert.True(result.IsSuccess);
        Assert.Equal(new RecordingCommands.CopyImageToBufferCall(_commands, new VkImage(0x4001), VkImageLayout.TransferSrcOptimal, new VkBuffer(0x3401), RowsRegion), Assert.Single(native.Calls));
    }

    [Fact]
    public void TextureToTexture_RecordsOneCallBetweenTransferLayouts()
    {
        FakeObjects objects = new();
        CopyTextureToTextureCommand copy = new() { Source = objects.AddTexture(0x4001), SourceMipLevel = 1, SourceArrayLayer = 2, SourceRegion = new TextureRegion(3, 4, 5, 6), Destination = objects.AddTexture(0x4002), DestinationMipLevel = 2, DestinationArrayLayer = 1, DestinationX = 7, DestinationY = 8 };

        (Result result, RecordingCommands native, _) = Record(objects, p => p.Add(CommandKind.CopyTextureToTexture, copy));

        Assert.True(result.IsSuccess);
        Assert.Equal(
            new RecordingCommands.CopyImageCall(_commands, new VkImage(0x4001), VkImageLayout.TransferSrcOptimal, new VkImage(0x4002), VkImageLayout.TransferDstOptimal, "ColorBit mip=1 layer=2 layers=1 at=(3,4,0) -> ColorBit mip=2 layer=1 layers=1 at=(7,8,0) extent=(5,6,1) next=True"),
            Assert.Single(native.Calls));
    }

    // A stale id is the error naming it, with no call, and no flag even though the buffer is a readback buffer.
    [Theory]
    [MemberData(nameof(StaleIds))]
    public void StaleId_FailsWithNoCall(CommandKind kind, string stale, string message)
    {
        FakeObjects objects = new();
        ulong buffer = objects.AddBuffer(0x3401, BackendMemory.HostReadback);
        ulong texture = objects.AddTexture(0x4001);
        ulong source = stale is "source" or "both" ? 999UL : 0;
        ulong destination = stale is "destination" or "both" ? 998UL : 0;

        (Result result, RecordingCommands native, bool readback) = Record(objects, p => kind switch
        {
            CommandKind.CopyBufferToBuffer => p.Add(kind, new CopyBufferToBufferCommand { Source = Or(source, buffer), Destination = Or(destination, buffer), Size = 4 }),
            CommandKind.CopyBufferToTexture => p.Add(kind, Rows(Or(source, buffer), Or(destination, texture))),
            CommandKind.CopyTextureToBuffer => p.Add(kind, Rows(Or(destination, buffer), Or(source, texture))),
            _ => p.Add(kind, new CopyTextureToTextureCommand { Source = Or(source, texture), Destination = Or(destination, texture) }),
        });

        Assert.Equal((ErrorKind.Native, message), (result.Error.Kind, result.Error.Message));
        Assert.Empty(native.Calls);
        Assert.False(readback);
    }

    // An aspect that isn't a member throws from the region mapping before any call, and sets no flag.
    [Fact]
    public void UndefinedAspect_ThrowsBeforeTheCall()
    {
        FakeObjects objects = new();
        CopyBufferTextureCommand rows = Rows(objects.AddBuffer(0x3401, BackendMemory.HostReadback), objects.AddTexture(0x4001)) with { Aspect = (TextureAspect)2 };
        ulong texture = objects.AddTexture(0x4002);
        RecordingCommands native = new();
        FrameRecorder recorder = new(native);

        foreach (Func<PlanBuilder, PlanBuilder> build in new Func<PlanBuilder, PlanBuilder>[]
        {
            p => p.Add(CommandKind.CopyBufferToTexture, rows),
            p => p.Add(CommandKind.CopyTextureToBuffer, rows),
            p => p.Add(CommandKind.CopyTextureToTexture, new CopyTextureToTextureCommand { Source = texture, Destination = texture, DestinationAspect = (TextureAspect)(-1) }),
        })
        {
            using PlanBuilder plan = new();
            build(plan);
            Assert.Equal("aspect", Assert.Throws<ArgumentOutOfRangeException>(() => recorder.Record(_commands, plan.Plan, objects.Context)).ParamName);
            Assert.Empty(native.Calls);
            Assert.False(recorder.WroteHostReadback);
        }
    }

    // AC3: the flag is set by a copy whose destination is a HostReadback buffer, buffer to buffer or texture to buffer, and
    // by nothing else: not that buffer as a source, not a texture destination, not another memory kind. Each call starts
    // with the flag clear, so after a readback copy the next call's copies decide it again.
    [Theory]
    [InlineData(BackendMemory.DeviceLocal)]
    [InlineData(BackendMemory.DeviceLocalHostVisiblePreferred)]
    [InlineData(BackendMemory.HostUpload)]
    [InlineData(BackendMemory.HostReadback)]
    public void ReadbackFlag_OnlyForHostReadback(BackendMemory memory)
    {
        FakeObjects objects = new();
        ulong buffer = objects.AddBuffer(0x3401, memory);
        ulong other = objects.AddBuffer(0x3402);
        ulong texture = objects.AddTexture(0x4001);
        FrameRecorder recorder = new(new RecordingCommands());
        bool readback = memory == BackendMemory.HostReadback;

        Assert.Equal(readback, Flag(recorder, objects, p => p.Add(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = other, Destination = buffer, Size = 4 })));
        Assert.False(Flag(recorder, objects, p => p.Add(CommandKind.CopyBufferToTexture, Rows(buffer, texture))));
        Assert.Equal(readback, Flag(recorder, objects, p => p.Add(CommandKind.CopyTextureToBuffer, Rows(buffer, texture))));
        Assert.False(Flag(recorder, objects, p => p.Add(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = buffer, Destination = other, Size = 4 })));
        Assert.False(Flag(recorder, objects, p => p.Add(CommandKind.CopyTextureToTexture, new CopyTextureToTextureCommand { Source = texture, Destination = texture })));
    }

    // A call that fails after a readback copy keeps the flag that copy set.
    [Fact]
    public void ReadbackFlag_FailedCall_KeepsEarlierCopies()
    {
        FakeObjects objects = new();
        CopyBufferToBufferCommand copy = new() { Source = objects.AddBuffer(0x3401), Destination = objects.AddBuffer(0x3402, BackendMemory.HostReadback), Size = 4 };

        (Result result, RecordingCommands native, bool readback) = Record(objects, p => p.Add(CommandKind.CopyBufferToBuffer, copy).Add(CommandKind.CopyBufferToBuffer, copy with { Source = 999 }));

        Assert.Equal(CopyRecorder.StaleBuffer, result.Error.Message);
        Assert.Single(native.Calls);
        Assert.True(readback);
    }

    // AC1: each kind under test through the recorder and the real seam, the other legs raw, with distinct bytes: buffer to
    // buffer between offsets; buffer to texture and texture to buffer with a 256-byte row pitch (not the row's bytes) from
    // offset 256, read back tight; texture to texture of the whole texture. Every byte of the readback buffer is checked,
    // the untouched 0xEE ones included; the buffers have room for a 256-texel row length, so that mutant moves bytes
    // instead of reading outside a buffer.
    [Theory]
    [MemberData(nameof(Kinds))]
    [Trait("Category", "Gpu")]
    public void RoundTrip_EachKind(CommandKind kind, TextureFormat format, int texel)
    {
        const int Size = 32 * 1024;
        int rowBytes = Side * texel;
        OnEveryGpu(gpu =>
        {
            using CopyScene scene = new(gpu);
            BackendBuffer upload = scene.Buffer(Size, BackendMemory.HostUpload);
            BackendBuffer readback = scene.Buffer(Size, BackendMemory.HostReadback);
            byte[] expected = Enumerable.Repeat((byte)0xEE, Size).ToArray();
            CopyBufferTextureCommand rows = new() { BufferOffset = Pitch, BytesPerRow = Pitch, Aspect = format == TextureFormat.Depth16Unorm ? TextureAspect.Depth : TextureAspect.Color, Region = new TextureRegion(0, 0, Side, Side) };
            ulong texture = kind == CommandKind.CopyBufferToBuffer ? 0 : scene.Texture(format, Side);
            ulong copy = kind == CommandKind.CopyTextureToTexture ? scene.Texture(format, Side) : 0;
            using PlanBuilder plan = new();
            FrameRecorder recorder = new(gpu.Core);
            Action<VkCommandBuffer> record = c => RecordClean(gpu, recorder, c, plan, scene.Context);
            switch (kind)
            {
                case CommandKind.CopyBufferToBuffer:
                    plan.Add(kind, new CopyBufferToBufferCommand { Source = upload.Id, SourceOffset = 100, Destination = readback.Id, DestinationOffset = 200, Size = 512 });
                    Expect(expected, 200, 100, 512);
                    break;
                case CommandKind.CopyBufferToTexture:
                    plan.Add(kind, rows with { Buffer = upload.Id, Texture = texture });
                    record = c =>
                    {
                        scene.Layout(c, texture, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal);
                        RecordClean(gpu, recorder, c, plan, scene.Context);
                        scene.Layout(c, texture, VkImageLayout.TransferDstOptimal, VkImageLayout.TransferSrcOptimal);
                        scene.ReadRaw(c, texture, readback.Id);
                    };
                    for (int y = 0; y < Side; y++)
                    {
                        Expect(expected, y * rowBytes, Pitch + (y * Pitch), rowBytes);
                    }

                    break;
                case CommandKind.CopyTextureToBuffer:
                    plan.Add(kind, rows with { Buffer = readback.Id, Texture = texture });
                    record = c =>
                    {
                        scene.Layout(c, texture, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal);
                        scene.UploadRaw(c, upload.Id, texture);
                        scene.Layout(c, texture, VkImageLayout.TransferDstOptimal, VkImageLayout.TransferSrcOptimal);
                        RecordClean(gpu, recorder, c, plan, scene.Context);
                    };
                    for (int y = 0; y < Side; y++)
                    {
                        Expect(expected, Pitch + (y * Pitch), y * rowBytes, rowBytes);
                    }

                    break;
                default:
                    plan.Add(kind, new CopyTextureToTextureCommand { Source = texture, Destination = copy, SourceRegion = new TextureRegion(0, 0, Side, Side) });
                    record = c =>
                    {
                        scene.Layout(c, texture, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal);
                        scene.Layout(c, copy, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal);
                        scene.UploadRaw(c, upload.Id, texture);
                        scene.Layout(c, texture, VkImageLayout.TransferDstOptimal, VkImageLayout.TransferSrcOptimal);
                        RecordClean(gpu, recorder, c, plan, scene.Context);
                        scene.Layout(c, copy, VkImageLayout.TransferDstOptimal, VkImageLayout.TransferSrcOptimal);
                        scene.ReadRaw(c, copy, readback.Id);
                    };
                    Expect(expected, 0, 0, Side * rowBytes);
                    break;
            }

            scene.Run(record);

            AssertBytes(gpu, expected, CopyScene.Bytes(readback, Size));
        });
    }

    // AC1: a 4 x 3 sub-rectangle at (2, 3) of mip 1, layer 1 of a 16 x 16 texture with 3 mips and 2 layers (both textures
    // cleared to zero first): uploaded through the recorder from rows 256 bytes apart, copied to (0, 1) of mip 2, layer 1
    // of a second texture, and a 6 x 5 rectangle around it read back through the recorder. Raw tight readbacks of both
    // mips, every layer, show the texels landed only there (so copies that all used the wrong mip or layer can't agree
    // with each other and pass); the recorded readback shows the rectangle with its zero border and the 0xEE padding.
    [Fact]
    [Trait("Category", "Gpu")]
    public void SubRectMipLayer_RoundTrips()
    {
        OnEveryGpu(gpu =>
        {
            using CopyScene scene = new(gpu);
            BackendBuffer upload = scene.Buffer(4096, BackendMemory.HostUpload);
            BackendBuffer whole = scene.Buffer(1024, BackendMemory.HostReadback);
            BackendBuffer rows = scene.Buffer(8192, BackendMemory.HostReadback);
            ulong a = scene.Texture(TextureFormat.Rgba8Unorm, Side, mips: 3, layers: 2);
            ulong b = scene.Texture(TextureFormat.Rgba8Unorm, Side, mips: 3, layers: 2);
            using PlanBuilder write = new();
            write.Add(CommandKind.CopyBufferToTexture, new CopyBufferTextureCommand { Buffer = upload.Id, BufferOffset = Pitch, BytesPerRow = Pitch, Texture = a, MipLevel = 1, ArrayLayer = 1, Region = new TextureRegion(2, 3, 4, 3) });
            using PlanBuilder read = new();
            read.Add(CommandKind.CopyTextureToTexture, new CopyTextureToTextureCommand { Source = a, SourceMipLevel = 1, SourceArrayLayer = 1, SourceRegion = new TextureRegion(2, 3, 4, 3), Destination = b, DestinationMipLevel = 2, DestinationArrayLayer = 1, DestinationY = 1 })
                .Add(CommandKind.CopyTextureToBuffer, new CopyBufferTextureCommand { Buffer = rows.Id, BufferOffset = Pitch, BytesPerRow = Pitch, Texture = a, MipLevel = 1, ArrayLayer = 1, Region = new TextureRegion(1, 2, 6, 5) });
            FrameRecorder recorder = new(gpu.Core);

            scene.Run(c =>
            {
                scene.Layout(c, a, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal);
                scene.Layout(c, b, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal);
                scene.ClearRaw(c, a);
                scene.ClearRaw(c, b);
                scene.Barrier(c);
                RecordClean(gpu, recorder, c, write, scene.Context);
                scene.Layout(c, a, VkImageLayout.TransferDstOptimal, VkImageLayout.TransferSrcOptimal);
                RecordClean(gpu, recorder, c, read, scene.Context);
                scene.Layout(c, b, VkImageLayout.TransferDstOptimal, VkImageLayout.TransferSrcOptimal);
                scene.ReadRaw(c, a, whole.Id, 0, mip: 1);
                scene.ReadRaw(c, b, whole.Id, 512, mip: 2);
            });

            // Texel (x, y) of layer 1 of a's mip 1: the upload's row y - 3, column x - 2, inside the rectangle.
            static uint A(int x, int y) => x is >= 2 and < 6 && y is >= 3 and < 6 ? Texel(Pitch + ((y - 3) * Pitch) + ((x - 2) * 4)) : 0;
            uint[] wholeExpected = Enumerable.Repeat(0xEEEEEEEEu, 256).ToArray();
            for (int i = 0; i < 128; i++)
            {
                wholeExpected[i] = i >= 64 ? A(i % 8, (i / 8) % 8) : 0;
            }

            for (int i = 0; i < 32; i++)
            {
                (int x, int y) = (i % 4, (i / 4) % 4);
                wholeExpected[128 + i] = i >= 16 && y >= 1 ? Texel(Pitch + ((y - 1) * Pitch) + (x * 4)) : 0;
            }

            uint[] rowsExpected = Enumerable.Repeat(0xEEEEEEEEu, 2048).ToArray();
            for (int r = 0; r < 5; r++)
            {
                for (int c = 0; c < 6; c++)
                {
                    rowsExpected[((Pitch + (r * Pitch)) / 4) + c] = A(1 + c, 2 + r);
                }
            }

            AssertBytes(gpu, MemoryMarshal.AsBytes(wholeExpected.AsSpan()).ToArray(), CopyScene.Bytes(whole, 1024));
            AssertBytes(gpu, MemoryMarshal.AsBytes(rowsExpected.AsSpan()).ToArray(), CopyScene.Bytes(rows, 8192));
        });
    }

    // AC4: 1,000 frames of all four kinds through the real seam, each frame's raw barriers first; every frame sets the
    // readback flag. The two warm-up frames are the measured frame once per slot (the JIT, the slots' first use).
    [Fact]
    [Trait("Category", "Gpu")]
    public void Record_DoesNotAllocate()
    {
        OnEveryGpu(gpu =>
        {
            using CopyScene scene = new(gpu);
            BackendBuffer upload = scene.Buffer(Pitch + (Side * Pitch), BackendMemory.HostUpload);
            BackendBuffer readback = scene.Buffer(Pitch + (Side * Pitch), BackendMemory.HostReadback);
            ulong target = scene.Texture(TextureFormat.Rgba8Unorm, Side);
            ulong source = scene.Texture(TextureFormat.Rgba8Unorm, Side);
            ulong copy = scene.Texture(TextureFormat.Rgba8Unorm, Side);
            CopyBufferTextureCommand rows = new() { BytesPerRow = Pitch, Region = new TextureRegion(0, 0, Side, Side) };
            using PlanBuilder plan = new();
            plan.Add(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = upload.Id, Destination = readback.Id, Size = Pitch })
                .Add(CommandKind.CopyBufferToTexture, rows with { Buffer = upload.Id, Texture = target })
                .Add(CommandKind.CopyTextureToBuffer, rows with { Buffer = readback.Id, BufferOffset = Pitch, Texture = source })
                .Add(CommandKind.CopyTextureToTexture, new CopyTextureToTextureCommand { Source = source, Destination = copy, SourceRegion = new TextureRegion(0, 0, Side, Side) });
            FrameRecorder recorder = new(gpu.Core);
            FramePlan frame = plan.Plan;
            RecorderContext context = scene.Context;
            bool ok = true;
            long start = 0;
            for (int i = 0; i < 1_002; i++)
            {
                if (i == 2)
                {
                    start = GC.GetAllocatedBytesForCurrentThread();
                }

                int slot = i % 2;
                ok &= scene.Slots.Wait(slot, Timeout).IsSuccess;
                ok &= scene.Slots.Begin(slot).IsSuccess;
                Result<CommandBuffer> commands = scene.Slots.BeginRecording(slot);
                ok &= commands.IsSuccess;
                VkCommandBuffer handle = commands.IsSuccess ? commands.Value.Handle : default;
                scene.Barrier(handle);
                scene.Layout(handle, target, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal);
                scene.Layout(handle, source, VkImageLayout.Undefined, VkImageLayout.TransferSrcOptimal);
                scene.Layout(handle, copy, VkImageLayout.Undefined, VkImageLayout.TransferDstOptimal);
                ok &= recorder.Record(handle, frame, context).IsSuccess;
                ok &= recorder.WroteHostReadback;
                ok &= scene.Slots.Submit(slot, [], []).IsSuccess;
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.True(ok, $"{gpu.Name}: a frame failed");
            Assert.True(allocated == 0, $"{gpu.Name}: 1,000 frames allocated {allocated} bytes");
        });
    }

    private static CopyBufferTextureCommand Rows(ulong buffer, ulong texture) =>
        new() { Buffer = buffer, BufferOffset = 512, BytesPerRow = 256, Texture = texture, MipLevel = 1, ArrayLayer = 2, Region = new TextureRegion(3, 4, 5, 6) };

    private static ulong Or(ulong stale, ulong live) => stale != 0 ? stale : live;

    // The pattern's four bytes at an upload offset, as one little-endian RGBA8 texel.
    private static uint Texel(int offset) =>
        CopyScene.Pattern(offset) | ((uint)CopyScene.Pattern(offset + 1) << 8) | ((uint)CopyScene.Pattern(offset + 2) << 16) | ((uint)CopyScene.Pattern(offset + 3) << 24);

    // The upload's pattern bytes [from, from + count) expected at [at, at + count).
    private static void Expect(byte[] expected, int at, int from, int count)
    {
        for (int i = 0; i < count; i++)
        {
            expected[at + i] = CopyScene.Pattern(from + i);
        }
    }

    private static void AssertBytes(Gpu gpu, byte[] expected, ReadOnlySpan<byte> actual)
    {
        int index = expected.AsSpan().CommonPrefixLength(actual);
        Assert.True(index == expected.Length && actual.Length == expected.Length, $"{gpu.Name}: byte {index} is 0x{(index < actual.Length ? actual[index] : 0):X2}, expected 0x{(index < expected.Length ? expected[index] : 0):X2}");
    }

    private static (Result Result, RecordingCommands Native, bool Readback) Record(FakeObjects objects, Func<PlanBuilder, PlanBuilder> build)
    {
        using PlanBuilder plan = new();
        build(plan);
        RecordingCommands native = new();
        FrameRecorder recorder = new(native);
        Result result = recorder.Record(_commands, plan.Plan, objects.Context);
        return (result, native, recorder.WroteHostReadback);
    }

    private static bool Flag(FrameRecorder recorder, FakeObjects objects, Func<PlanBuilder, PlanBuilder> build)
    {
        using PlanBuilder plan = new();
        build(plan);
        Assert.True(recorder.Record(_commands, plan.Plan, objects.Context).IsSuccess);
        return recorder.WroteHostReadback;
    }

    // Records a plan and checks validation reported nothing while recording, before the submit.
    private void RecordClean(Gpu gpu, FrameRecorder recorder, VkCommandBuffer commands, PlanBuilder plan, in RecorderContext context)
    {
        (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        Assert.True(recorder.Record(commands, plan.Plan, context).IsSuccess);
        Assert.True(counts == (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings), $"{gpu.Name}: {string.Join(" | ", fixture.Sink.Entries.TakeLast(2))}");
    }

    // Runs a row on every suitable adapter, checking the instance's validation counts didn't change.
    private void OnEveryGpu(Action<Gpu> body)
    {
        foreach (Gpu gpu in fixture.Gpus)
        {
            (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
            body(gpu);
            Assert.True(counts == (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings), $"{gpu.Name}: validation reported {fixture.Instance.ValidationErrors - counts.Errors} errors, {fixture.Instance.ValidationWarnings - counts.Warnings} warnings: {string.Join(" | ", fixture.Sink.Entries.TakeLast(3))}");
        }
    }
}
