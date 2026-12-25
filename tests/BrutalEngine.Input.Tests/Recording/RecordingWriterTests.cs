using System;
using System.Buffers.Binary;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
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
    private const int TextCapacity = 8192;

    private static readonly WindowId _window = new(7);
    private static readonly byte[] _mapHash = [.. Enumerable.Range(0xA0, 32).Select(value => (byte)value)];

    // From the note's section 2. A kind that is added later is in neither list and fails here until somebody decides.
    private static readonly PlatformEventKind[] _recorded =
    [
        PlatformEventKind.WindowRestored, PlatformEventKind.WindowFocusGained, PlatformEventKind.WindowFocusLost,
        PlatformEventKind.WindowMouseEntered, PlatformEventKind.WindowMouseLeft, PlatformEventKind.KeyDown,
        PlatformEventKind.KeyUp, PlatformEventKind.TextInput, PlatformEventKind.MouseMotion,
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
        Assert.Equal(Enum.GetValues<PlatformEventKind>(), _recorded.Concat(_leftOut).Order());

        foreach (PlatformEventKind kind in Enum.GetValues<PlatformEventKind>())
        {
            RecordingWriter writer = Writer();
            Assert.True(writer.TryAddFrame(Forge([EventOf(kind)], default, false), TimeSpan.Zero, _window, false));
            byte[] bytes = writer.ToRecording().ToBytes();

            uint count = _recorded.Contains(kind) ? 1u : 0u;
            Assert.Equal((kind, count), (kind, U32(bytes, FirstFrame)));
            Assert.Equal((kind, FirstFrame + FrameHeader + ((int)count * EventRecord) + Hash), (kind, bytes.Length));
            Assert.Equal((kind, count == 1), (kind, IsApplied(kind, isHeld: false) || IsApplied(kind, isHeld: true)));
        }

        // Whether the devices do anything with an event of the kind: in the state that they start in, or with a key and a
        // button held and the pointer in the window.
        static bool IsApplied(PlatformEventKind kind, bool isHeld)
        {
            DeviceRig rig = new(_window);
            if (isHeld)
            {
                rig.Frame(new InputBatch().In(_window).Add(PlatformEventKind.WindowMouseEntered).Down(Scancode.W).Down(MouseButton.Left));
            }

            MouseSnapshot before = rig.Devices.Mouse;
            InputBatch batch = new InputBatch().In(_window);
            rig.Frame(kind == PlatformEventKind.TextInput ? batch.Text("é") : batch.Add(EventOf(kind)));
            return rig.Changes.Count + rig.Others.Count > 0 || rig.Devices.Mouse != before || rig.Devices.Motion != Vector2.Zero;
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

    // The texts of a frame's events, where each is in the frame's text and how many bytes it has, and the frame's size. The
    // event of a kind that is left out stands between them.
    [Theory]
    [InlineData("a|é|€|😀", "0+1 1+2 3+3 6+4", 200)]
    [InlineData("ab||c", "0+2 2+0 2+1", 152)]
    [InlineData("|x", "0+0 0+1", 112)]
    [InlineData("", "0+0", 64)]
    [InlineData("12345678", "0+8", 72)]
    [InlineData("1234567", "0+7", 72)]
    [InlineData("123456789", "0+9", 80)]
    public void Text_HasItsRanges(string texts, string ranges, int frameSize)
    {
        InputBatch batch = new InputBatch().In(_window);
        foreach (string text in texts.Split('|'))
        {
            _ = batch.Text(text).Add(PlatformEventKind.WindowMoved);
        }

        RecordingWriter writer = Writer();
        Assert.True(writer.TryAddFrame(batch.Events, TimeSpan.Zero, _window, false));
        Assert.True(writer.TryAddFrame(batch.Events, TimeSpan.Zero, _window, false));

        // Twice: the ranges count from their own frame's text.
        byte[] bytes = writer.ToRecording().ToBytes();
        Assert.Equal(FirstFrame + (2 * frameSize) + Hash, bytes.Length);
        AssertText(bytes.AsSpan(FirstFrame, frameSize), texts, ranges);
        AssertText(bytes.AsSpan(FirstFrame + frameSize, frameSize), texts, ranges);
    }

    [Fact]
    public void Text_IsPackedInTheOrderOfTheEvents()
    {
        // The batch's text has gaps, and its events use it out of order and twice.
        PlatformEvent[] events = [TextEvent(6, 2), TextEvent(2, 3), TextEvent(6, 2)];
        RecordingWriter writer = Writer();

        Assert.True(writer.TryAddFrame(Forge(events, "--abc-de--"u8, false), TimeSpan.Zero, _window, false));

        AssertText(writer.ToRecording().ToBytes().AsSpan(FirstFrame, 152), "de|abc|de", "0+2 2+3 5+2");
    }

    // The frame: its key events, the bytes of one text event (-1: no such event), and its size.
    [Theory]
    [InlineData(0, -1, 24)]
    [InlineData(1, -1, 64)]
    [InlineData(0, 0, 64)]
    [InlineData(0, 1, 72)]
    [InlineData(0, 8, 72)]
    [InlineData(1, 9, 120)]
    public void FullBuffer_ChangesNothing(int keys, int textBytes, int size)
    {
        InputBatch batch = new InputBatch().In(_window);
        for (int i = 0; i < keys; i++)
        {
            _ = batch.Down(Scancode.W, 0x77);
        }

        if (textBytes >= 0)
        {
            _ = batch.Text(new string('x', textBytes));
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

    // A batch from an event buffer can't pass these limits, so these are made from their parts. 17 * 61,681 is 1 MiB and 1.
    [Theory]
    [InlineData(65_536, 0, 0, true)]
    [InlineData(65_537, 0, 0, false)]
    [InlineData(65_536, 1, 0, true)]
    [InlineData(2, 0, 524_288, true)]
    [InlineData(17, 0, 61_681, false)]
    public void Frame_Limits(int events, int leftOut, int textBytes, bool fits)
    {
        PlatformEvent[] items =
        [
            .. Enumerable.Repeat(TextEvent(0, textBytes), events), .. Enumerable.Repeat(EventOf(PlatformEventKind.WindowMoved), leftOut),
        ];
        RecordingWriter writer = Writer(4 * 1024 * 1024);
        byte[] before = writer.ToRecording().ToBytes();

        Assert.Equal(fits, writer.TryAddFrame(Forge(items, new byte[textBytes], false), TimeSpan.Zero, _window, false));

        byte[] bytes = writer.ToRecording().ToBytes();
        if (!fits)
        {
            Assert.Equal(before, bytes);
            return;
        }

        int last = FirstFrame + FrameHeader + ((events - 1) * EventRecord);
        Assert.Equal(before.Length + FrameHeader + (events * (EventRecord + textBytes)), bytes.Length);
        Assert.Equal(((uint)events, (uint)(events * textBytes)), (U32(bytes, FirstFrame), U32(bytes, FirstFrame + 8)));
        Assert.Equal(((uint)((events - 1) * textBytes), (uint)textBytes), (U32(bytes, last + 16), U32(bytes, last + 20)));
    }

    // The writer relies on zeroes behind its last frame, so what a refused frame has written would show in the unused bytes
    // of the next one. The first frame is too large, and the second has a text that isn't in its batch.
    [Theory]
    [InlineData(10, 3, false)]
    [InlineData(2, 2, true)]
    public void RefusedFrame_LeavesNoTrace(int motions, int batchText, bool throws)
    {
        var motion = PlatformEvent.CreateMouseMotion(
            new(PlatformEventKind.MouseMotion, new(8), -1), new(-1f, -1f, -1f, -1f, (MouseButtons)0xFF));
        PlatformEvent[] events = [.. Enumerable.Repeat(motion, motions), TextEvent(1, 2)];
        RecordingWriter writer = Writer(FirstFrame + 200 + Hash);
        RecordingWriter untouched = Writer(FirstFrame + 200 + Hash);

        if (throws)
        {
            _ = Assert.Throws<ArgumentException>(() => Refused());
        }
        else
        {
            Assert.False(Refused());
        }

        InputBatch small = new InputBatch().In(_window).Add(PlatformEventKind.WindowRestored).Text("x");
        Assert.True(writer.TryAddFrame(small.Events, TimeSpan.Zero, _window, false));
        Assert.True(untouched.TryAddFrame(small.Events, TimeSpan.Zero, _window, false));
        Assert.Equal(untouched.ToRecording().ToBytes(), writer.ToRecording().ToBytes());

        bool Refused() => writer.TryAddFrame(Forge(events, new byte[batchText], false), TimeSpan.FromTicks(-1), _window, true);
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
        RecordingWriter writer = new(1024, new() { MapHash = mapHash, Bindings = Bindings("m"), TextCapacityBytes = TextCapacity });
        mapHash.AsSpan().Clear();
        RecordingWriter same = Writer(2048);
        InputBatch batch = new InputBatch().In(_window).Down(Scancode.W).Text("w");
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
        RecordingWriter writer = new(1024, new() { MapHash = map.ContentHash, Bindings = Bindings("m"), TextCapacityBytes = TextCapacity });
        Assert.True(writer.TryAddFrame(new InputBatch().Text("text").Events, TimeSpan.Zero, _window, false));

        InputRecording recording = writer.ToRecording();

        byte[] bytes = recording.ToBytes();
        Assert.Equal(FirstFrame + 72 + Hash, bytes.Length);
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
            Assert.Equal(capacity, Bytes(Writer(capacity)).Length);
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
            _ = kind == PlatformEventKind.TextInput ? batch.Text("é") : batch.Add(EventOf(kind));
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

    private static RecordingWriter Writer(int capacity = 4096) =>
        new(capacity, new() { MapHash = _mapHash, Bindings = Bindings("m"), TextCapacityBytes = TextCapacity });

    // The bytes of the writer's recording. Read has to give each of them back.
    private static byte[] Bytes(RecordingWriter writer)
    {
        InputRecording written = writer.ToRecording();
        byte[] bytes = written.ToBytes();
        InputRecording read = InputRecording.Read(bytes).Value;
        Assert.Equal(bytes, read.ToBytes());
        Assert.Equal(written.FrameCount, read.FrameCount);
        Assert.Equal(written.MapHash, read.MapHash);
        return bytes;
    }

    private static bool AddEmpty(RecordingWriter writer) =>
        writer.TryAddFrame(new InputBatch(64).Events, TimeSpan.Zero, _window, false);

    private static UserBindings Bindings(string map, params UserBindingsEntry[] entries) => new(map, entries);

    private static ushort U16(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset));

    private static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    // The frame has only text events. After its text, it has zeroes to its end.
    private static void AssertText(ReadOnlySpan<byte> frame, string texts, string ranges)
    {
        byte[] text = Encoding.UTF8.GetBytes(texts.Replace("|", "", StringComparison.Ordinal));
        string[] expected = ranges.Split(' ');
        Assert.Equal((uint)expected.Length, U32(frame, 0));
        Assert.Equal((uint)text.Length, U32(frame, 8));
        string[] written = new string[expected.Length];
        for (int i = 0; i < written.Length; i++)
        {
            ReadOnlySpan<byte> record = frame.Slice(FrameHeader + (i * EventRecord), EventRecord);
            written[i] = FormattableString.Invariant($"{U32(record, 16)}+{U32(record, 20)}");
        }

        Assert.Equal(expected, written);
        ReadOnlySpan<byte> rest = frame[(FrameHeader + (written.Length * EventRecord))..];
        Assert.Equal(text, rest[..text.Length]);
        Assert.Equal(new byte[rest.Length - text.Length], rest[text.Length..]);
    }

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
            PlatformEventKind.KeyDown or PlatformEventKind.KeyUp => PlatformEvent.CreateKey(inWindow, new(Scancode.W, default, KeyModifiers.None, false)),
            PlatformEventKind.MouseMotion => PlatformEvent.CreateMouseMotion(inWindow, new(1f, 2f, 3f, 4f, MouseButtons.None)),
            PlatformEventKind.MouseButtonDown or PlatformEventKind.MouseButtonUp =>
                PlatformEvent.CreateMouseButton(inWindow, new(MouseButton.Left, 1, 0f, 0f)),
            PlatformEventKind.MouseWheel => PlatformEvent.CreateMouseWheel(inWindow, new(0f, 1f, 0f, 0f)),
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

    // The batch's constructor, which is internal to BrutalEngine.Platform: an event buffer keeps smaller limits, and packs
    // its text. Found when the test runs, so a change there fails these tests and not the build.
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern PlatformEventBatch Forge(ReadOnlySpan<PlatformEvent> events, ReadOnlySpan<byte> text, bool hasDeferredEvents);
}
