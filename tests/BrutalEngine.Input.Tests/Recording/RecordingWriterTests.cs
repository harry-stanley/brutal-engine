using System;
using System.Buffers.Binary;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using BrutalEngine.Input.Recording;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests.Recording;

// The bytes that RecordingWriter writes: the format of docs/design/input.md, section 7. RecordingWriterTests.Layout.cs has
// whole recordings, written out by hand.
public sealed partial class RecordingWriterTests
{
    // A start block without contexts and held keys, whose bindings are those of a map named m. Its 77 bytes are padded to
    // 80, so the first frame is at 144.
    private const int FirstFrame = 144;
    private const int FrameHeader = 24;
    private const int EventRecord = 40;
    private const int Hash = 32;

    private static readonly WindowId _window = new(7);
    private static readonly byte[] _mapHash = [.. Enumerable.Range(0xA0, 32).Select(value => (byte)value)];

    // From the note's section 2. A kind that is added later is in neither list and fails here until somebody decides.
    private static readonly PlatformEventKind[] _recorded =
    [
        PlatformEventKind.WindowRestored, PlatformEventKind.WindowFocusGained, PlatformEventKind.WindowFocusLost,
        PlatformEventKind.WindowMouseEntered, PlatformEventKind.WindowMouseLeft, PlatformEventKind.KeyDown,
        PlatformEventKind.KeyUp, PlatformEventKind.MouseMotion,
        PlatformEventKind.MouseButtonDown, PlatformEventKind.MouseButtonUp, PlatformEventKind.MouseWheel,
    ];

    private static readonly PlatformEventKind[] _leftOut =
    [
        PlatformEventKind.None, PlatformEventKind.QuitRequested, PlatformEventKind.WindowShown,
        PlatformEventKind.WindowHidden, PlatformEventKind.WindowMoved, PlatformEventKind.WindowResized,
        PlatformEventKind.WindowPixelSizeChanged, PlatformEventKind.WindowDisplayScaleChanged,
        PlatformEventKind.WindowDisplayChanged, PlatformEventKind.WindowMinimized, PlatformEventKind.WindowMaximized,
        PlatformEventKind.WindowOccluded, PlatformEventKind.WindowExposed, PlatformEventKind.WindowCloseRequested,
        PlatformEventKind.DisplayAdded, PlatformEventKind.DisplayRemoved, PlatformEventKind.DisplayContentScaleChanged,
        PlatformEventKind.DisplayCurrentModeChanged, PlatformEventKind.GamepadAdded, PlatformEventKind.GamepadRemoved,
        PlatformEventKind.GamepadRemapped, PlatformEventKind.GamepadButtonDown, PlatformEventKind.GamepadButtonUp,
        PlatformEventKind.GamepadAxisMotion,
    ];

    [Fact]
    public void Kinds_AreThoseInputApplies()
    {
        // Text isn't written yet.
        Assert.Equal(Enum.GetValues<PlatformEventKind>(), _recorded.Concat(_leftOut).Append(PlatformEventKind.TextInput).Order());

        foreach (PlatformEventKind kind in Enum.GetValues<PlatformEventKind>())
        {
            RecordingWriter writer = Writer();
            Assert.True(writer.TryAddFrame(Forge([EventOf(kind)], default, false), TimeSpan.Zero, _window, false));
            byte[] bytes = writer.ToRecording().ToBytes();

            uint count = _recorded.Contains(kind) ? 1u : 0u;
            Assert.Equal((kind, count), (kind, U32(bytes, FirstFrame)));
            Assert.Equal((kind, FirstFrame + FrameHeader + ((int)count * EventRecord) + Hash), (kind, bytes.Length));
        }
    }

    [Fact]
    public void Windows_AreFilteredAsByTheService()
    {
        WindowId[] windows = [default, new(1), new(2), new(uint.MaxValue)];
        InputMap map = InputMap.Create(new() { Name = "m", Contexts = [new() { Name = "c" }] }).Value;
        foreach (WindowId input in windows)
        {
            foreach (WindowId source in windows)
            {
                InputBatch batch = new InputBatch().In(source).Down(Scancode.W);
                InputService service = new(new() { Map = map, Window = input });
                service.BeginFrame(batch.Events, TimeSpan.Zero);
                RecordingWriter writer = Writer();
                Assert.True(writer.TryAddFrame(batch.Events, TimeSpan.Zero, input, false));

                uint written = U32(writer.ToRecording().ToBytes(), FirstFrame + FrameHeader + 4);

                Assert.Equal((input, source, service.IsKeyDown(Scancode.W) ? 0u : 1u), (input, source, written));
            }
        }
    }

    // The frame: its key events and its size.
    [Theory]
    [InlineData(0, 24)]
    [InlineData(1, 64)]
    [InlineData(2, 104)]
    public void FullBuffer_ChangesNothing(int keys, int size)
    {
        InputBatch batch = new InputBatch().In(_window);
        for (int i = 0; i < keys; i++)
        {
            _ = batch.Down(Scancode.W, 0x77);
        }

        // Each has an empty frame first, and one is a byte short for the second.
        const int Before = FirstFrame + FrameHeader + Hash;
        RecordingWriter exact = Writer(Before + size);
        RecordingWriter full = Writer(Before + size - 1);
        RecordingWriter untouched = Writer(Before + size - 1);
        Assert.All([exact, full, untouched], writer => Assert.True(AddEmpty(writer)));

        Assert.True(exact.TryAddFrame(batch.Events, TimeSpan.FromTicks(5), _window, true));
        Assert.False(full.TryAddFrame(batch.Events, TimeSpan.FromTicks(5), _window, true));

        Assert.Equal(Before + size, exact.ToRecording().ToBytes().Length);
        Assert.Equal(untouched.ToRecording().ToBytes(), full.ToRecording().ToBytes());

        // The last frame is still the one before, and a smaller one still fits.
        Assert.True(untouched.TrySetFixedSteps(7));
        Assert.True(full.TrySetFixedSteps(7));
        Assert.Equal(size > FrameHeader, AddEmpty(untouched));
        Assert.Equal(size > FrameHeader, AddEmpty(full));
        Assert.Equal(untouched.ToRecording().ToBytes(), full.ToRecording().ToBytes());
        Assert.Equal(7, U16(full.ToRecording().ToBytes(), FirstFrame + 4));
    }

    // A batch from an event buffer can't pass this limit, so these are made from their parts.
    [Theory]
    [InlineData(65_536, 0, true)]
    [InlineData(65_537, 0, false)]
    [InlineData(65_536, 1, true)]
    public void Frame_Limits(int events, int leftOut, bool fits)
    {
        PlatformEvent[] items =
        [
            .. Enumerable.Repeat(EventOf(PlatformEventKind.KeyDown), events), .. Enumerable.Repeat(EventOf(PlatformEventKind.WindowMoved), leftOut),
        ];
        RecordingWriter writer = Writer(4 * 1024 * 1024);
        byte[] before = writer.ToRecording().ToBytes();

        Assert.Equal(fits, writer.TryAddFrame(Forge(items, default, false), TimeSpan.Zero, _window, false));

        byte[] bytes = writer.ToRecording().ToBytes();
        if (!fits)
        {
            Assert.Equal(before, bytes);
            return;
        }

        Assert.Equal(before.Length + FrameHeader + (events * EventRecord), bytes.Length);
        Assert.Equal((uint)events, U32(bytes, FirstFrame));
    }

    // The writer relies on zeroes behind its last frame, so what a refused frame has written would show in the unused bytes
    // of the next one.
    [Fact]
    public void RefusedFrame_LeavesNoTrace()
    {
        var motion = PlatformEvent.CreateMouseMotion(
            new(PlatformEventKind.MouseMotion, new(8), -1), new(-1f, -1f, -1f, -1f, (MouseButtons)0xFF));
        PlatformEvent[] events = [.. Enumerable.Repeat(motion, 10)];
        RecordingWriter writer = Writer(FirstFrame + 200 + Hash);
        RecordingWriter untouched = Writer(FirstFrame + 200 + Hash);

        Assert.False(writer.TryAddFrame(Forge(events, default, false), TimeSpan.FromTicks(-1), _window, true));

        InputBatch small = new InputBatch().In(_window).Add(PlatformEventKind.WindowRestored);
        Assert.True(writer.TryAddFrame(small.Events, TimeSpan.Zero, _window, false));
        Assert.True(untouched.TryAddFrame(small.Events, TimeSpan.Zero, _window, false));
        Assert.Equal(untouched.ToRecording().ToBytes(), writer.ToRecording().ToBytes());
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(258, true)]
    [InlineData(65_535, true)]
    [InlineData(65_536, false)]
    [InlineData(int.MaxValue, false)]
    [InlineData(-1, false)]
    [InlineData(int.MinValue, false)]
    public void FixedSteps_Limits(int steps, bool fits)
    {
        RecordingWriter writer = Writer();
        byte[] empty = writer.ToRecording().ToBytes();

        // Before the first frame there is nothing to give the steps to.
        Assert.False(writer.TrySetFixedSteps(steps));
        Assert.Equal(empty, writer.ToRecording().ToBytes());

        // Three frames: one with a count of its own, one that had 513 before, and one that is never given a count.
        Assert.True(AddEmpty(writer));
        Assert.True(writer.TrySetFixedSteps(772));
        Assert.True(AddEmpty(writer));
        Assert.True(writer.TrySetFixedSteps(513));
        Assert.Equal(fits, writer.TrySetFixedSteps(steps));
        Assert.True(AddEmpty(writer));

        byte[] bytes = writer.ToRecording().ToBytes();
        Assert.Equal(
            [772, fits ? steps : 513, 0],
            new int[] { U16(bytes, FirstFrame + 4), U16(bytes, FirstFrame + 28), U16(bytes, FirstFrame + 52) });
    }

    [Fact]
    public void Recordings_AreIndependent()
    {
        byte[] mapHash = [.. _mapHash];
        RecordingWriter writer = new(1024, new() { MapHash = mapHash, Bindings = Bindings("m") });
        mapHash.AsSpan().Clear();
        RecordingWriter same = Writer(2048);
        InputBatch batch = new InputBatch().In(_window).Down(Scancode.W);
        Assert.True(writer.TryAddFrame(batch.Events, TimeSpan.FromTicks(3), _window, false));
        Assert.True(same.TryAddFrame(batch.Events, TimeSpan.FromTicks(3), _window, false));

        InputRecording first = writer.ToRecording();
        byte[] bytes = first.ToBytes();
        Assert.Equal(same.ToRecording().ToBytes(), bytes);

        // Later steps, frames and recordings, and writing into a copy, don't change the first one.
        Assert.All([writer, same], one => Assert.True(one.TrySetFixedSteps(2) && AddEmpty(one)));
        InputRecording second = writer.ToRecording();
        first.ToBytes().AsSpan().Clear();
        Assert.Equal(bytes, first.ToBytes());
        Assert.Equal((1, 2), (first.FrameCount, second.FrameCount));
        Assert.Equal(same.ToRecording().ToBytes(), second.ToBytes());
    }

    [Fact]
    public void Hash_CoversEverything()
    {
        InputMap map = InputMap.Create(new() { Name = "m", Contexts = [new() { Name = "c" }] }).Value;
        RecordingWriter writer = new(1024, new() { MapHash = map.ContentHash, Bindings = Bindings("m") });
        Assert.True(writer.TryAddFrame(new InputBatch().Down(Scancode.W).Events, TimeSpan.Zero, _window, false));

        InputRecording recording = writer.ToRecording();

        byte[] bytes = recording.ToBytes();
        Assert.Equal(FirstFrame + 64 + Hash, bytes.Length);
        Assert.Equal(SHA256.HashData(bytes.AsSpan(..^Hash)), bytes[^Hash..]);
        Assert.Equal(map.ContentHash, recording.MapHash);
        Assert.Equal(1, recording.FrameCount);
    }

    [Fact]
    public void Properties_DoNotAllocate()
    {
        InputRecording recording = Writer().ToRecording();
        Assert.Equal(32, Read(recording, 1));
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long read = Read(recording, 1000);

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(32_000, read);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long Read(InputRecording recording, int rounds)
        {
            long sum = 0;
            for (int i = 0; i < rounds; i++)
            {
                sum += recording.FrameCount + recording.MapHash.Length;
            }

            return sum;
        }
    }

    [Theory]
    [InlineData(FirstFrame + Hash, true)]
    [InlineData(FirstFrame + Hash - 1, false)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(int.MinValue, false)]
    public void Start_MustFit(int capacity, bool fits)
    {
        if (fits)
        {
            Assert.Equal(capacity, Writer(capacity).ToRecording().ToBytes().Length);
            Assert.False(AddEmpty(Writer(capacity)));
            return;
        }

        ArgumentException exception = Assert.Throws<ArgumentException>(() => Writer(capacity));

        Assert.Equal("capacityBytes", exception.ParamName);
        Assert.Contains(
            FormattableString.Invariant($"The capacity is {capacity} bytes, and the recording takes 176 without a frame"),
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Frames_DoNotAllocate()
    {
        InputBatch batch = new InputBatch().In(_window);
        foreach (PlatformEventKind kind in _recorded.Concat(_leftOut))
        {
            _ = batch.Add(EventOf(kind));
        }

        RecordingWriter writer = Writer(1024 * 1024);
        RecordingWriter full = Writer(FirstFrame + Hash);
        Assert.Equal(1, Exercise(writer, full, batch, 1));
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long added = Exercise(writer, full, batch, 1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(1000, added);
        Assert.Equal(1001, writer.ToRecording().FrameCount);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(RecordingWriter writer, RecordingWriter full, InputBatch batch, int rounds)
    {
        long added = 0;
        for (int i = 0; i < rounds; i++)
        {
            bool fits = writer.TryAddFrame(batch.Events, TimeSpan.FromTicks(i), _window, false);
            fits &= writer.TrySetFixedSteps(i);
            fits &= !writer.TrySetFixedSteps(-1);
            fits &= !full.TryAddFrame(batch.Events, TimeSpan.Zero, _window, true);
            added += fits ? 1 : 0;
        }

        return added;
    }

    private static RecordingWriter Writer(int capacity = 4096) => new(capacity, new() { MapHash = _mapHash, Bindings = Bindings("m") });

    private static bool AddEmpty(RecordingWriter writer) =>
        writer.TryAddFrame(new InputBatch(64).Events, TimeSpan.Zero, _window, false);

    private static UserBindings Bindings(string map, params UserBindingsEntry[] entries) => new(map, entries);

    private static ushort U16(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset));

    private static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    private static PlatformEvent TextEvent(int offset, int length) =>
        PlatformEvent.CreateText(new(PlatformEventKind.TextInput, _window, 0), new(offset, length));

    private static PlatformEvent EventOf(PlatformEventKind kind)
    {
        PlatformEventHeader inWindow = new(kind, _window, 0);
        PlatformEventHeader noWindow = new(kind, default, 0);
        return kind switch
        {
            PlatformEventKind.None => default,
            PlatformEventKind.TextInput => TextEvent(0, 0),
            PlatformEventKind.KeyDown or PlatformEventKind.KeyUp => PlatformEvent.CreateKey(inWindow, default),
            PlatformEventKind.MouseMotion => PlatformEvent.CreateMouseMotion(inWindow, default),
            PlatformEventKind.MouseButtonDown or PlatformEventKind.MouseButtonUp => PlatformEvent.CreateMouseButton(inWindow, default),
            PlatformEventKind.MouseWheel => PlatformEvent.CreateMouseWheel(inWindow, default),
            PlatformEventKind.WindowResized or PlatformEventKind.WindowPixelSizeChanged => PlatformEvent.CreateSize(inWindow, new(4, 3)),
            PlatformEventKind.WindowDisplayScaleChanged => PlatformEvent.CreateScale(inWindow, 2f),
            PlatformEventKind.WindowDisplayChanged => PlatformEvent.CreateDisplay(inWindow, new(1)),
            PlatformEventKind.DisplayAdded or PlatformEventKind.DisplayRemoved or PlatformEventKind.DisplayCurrentModeChanged =>
                PlatformEvent.CreateDisplay(noWindow, new(1)),
            PlatformEventKind.DisplayContentScaleChanged => PlatformEvent.CreateDisplayScale(noWindow, new(1), 2f),
            PlatformEventKind.GamepadAdded or PlatformEventKind.GamepadRemoved or PlatformEventKind.GamepadRemapped =>
                PlatformEvent.CreateGamepadDevice(noWindow, new(new(1))),
            PlatformEventKind.GamepadButtonDown or PlatformEventKind.GamepadButtonUp =>
                PlatformEvent.CreateGamepadButton(noWindow, new(new(1), GamepadButton.South)),
            PlatformEventKind.GamepadAxisMotion => PlatformEvent.CreateGamepadAxis(noWindow, new(new(1), GamepadAxis.LeftX, 1f)),
            PlatformEventKind.QuitRequested => PlatformEvent.Create(noWindow),
            _ => PlatformEvent.Create(inWindow),
        };
    }

    // The batch's constructor, which is internal to BrutalEngine.Platform: an event buffer keeps smaller limits. Found when
    // the test runs, so a change there fails these tests and not the build.
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern PlatformEventBatch Forge(ReadOnlySpan<PlatformEvent> events, ReadOnlySpan<byte> text, bool hasDeferredEvents);
}
