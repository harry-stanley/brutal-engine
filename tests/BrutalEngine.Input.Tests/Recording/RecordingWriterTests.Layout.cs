using System;
using System.Linq;
using System.Security.Cryptography;
using BrutalEngine.Input.Recording;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests.Recording;

// Whole recordings, byte by byte from the tables of the note's section 7. Nothing here comes from the writer or shares code
// with it. Numbers are little-endian. The SHA-256 at the end is worked out from the bytes above it.
public sealed partial class RecordingWriterTests
{
    [Theory]
    [InlineData("empty")]
    [InlineData("start state")]
    [InlineData("16 contexts")]
    [InlineData("window kinds")]
    [InlineData("input kinds")]
    [InlineData("kinds left out")]
    public void Bytes_MatchTheLayout(string recording)
    {
        (RecordingWriter writer, byte[] expected) = Layout(recording);

        byte[] bytes = Bytes(writer);

        Assert.Equal([.. expected, .. SHA256.HashData(expected)], bytes);
    }

    // The bindings' JSON grows with the map's name, so the block has every length modulo 8.
    [Theory]
    [InlineData("m", 80)]
    [InlineData("mm", 80)]
    [InlineData("mmm", 80)]
    [InlineData("mmmm", 80)]
    [InlineData("mmmmm", 88)]
    [InlineData("mmmmmm", 88)]
    [InlineData("mmmmmmm", 88)]
    [InlineData("mmmmmmmm", 88)]
    public void StartBlock_IsPaddedToEight(string map, int size)
    {
        RecordingWriter writer = new(1024, new() { MapHash = _mapHash, BindingsJson = Bindings(map).ToJson(), TextCapacityBytes = TextCapacity });
        Assert.True(writer.TryAddFrame(new InputBatch().Down(Scancode.W).Events, TimeSpan.Zero, _window, false));

        byte[] bytes = Bytes(writer);

        Assert.Equal((uint)size, U32(bytes, 12));
        Assert.Equal(new byte[size - 76 - map.Length], bytes[(64 + 76 + map.Length)..(64 + size)]);
        Assert.Equal(1u, U32(bytes, 64 + size));
        Assert.Equal(64 + size + FrameHeader + EventRecord + Hash, bytes.Length);
    }

    [Fact]
    public void StartBlock_AllKeysHeld()
    {
        byte[] bytes = Written("all keys held").ToBytes();

        // The count is the last thing before the keys: 72 bytes into the start block.
        Assert.Equal(4168u, U32(bytes, 12));
        Assert.Equal(511, U16(bytes, 64 + 72));
        Assert.Equal([0xFF, 0x01, 0, 0, 0, 0, 0xFF, 0x01], bytes[(64 + 74 + (510 * 8))..(64 + 74 + (511 * 8))]);
    }

    // The length of the bindings, and the whole block's, need more than 16 bits.
    [Fact]
    public void StartBlock_ManyBindings()
    {
        byte[] json = ManyBindings().ToJson();
        Assert.True(json.Length > ushort.MaxValue);

        byte[] bytes = Written("many bindings").ToBytes();

        Assert.Equal((uint)bytes.Length - 64 - Hash, U32(bytes, 12));
        Assert.Equal((uint)json.Length, U32(bytes, 65));
        Assert.Equal(json, bytes[69..(69 + json.Length)]);
    }

    // The recordings of the rows above, and others with many keys, bindings, frames and events, for RecordingReadTests.
    internal static InputRecording Written(string recording)
    {
        HeldKey[] keys = [.. Enumerable.Range(1, 511).Select(scancode => new HeldKey((Scancode)scancode, new((uint)scancode << 16)))];
        RecordingStart allKeys = new() { MapHash = _mapHash, BindingsJson = Bindings("m").ToJson(), TextCapacityBytes = TextCapacity, HeldKeys = keys };
        RecordingStart manyBindings = new() { MapHash = _mapHash, BindingsJson = ManyBindings().ToJson(), TextCapacityBytes = TextCapacity };
        return (recording switch
        {
            "all keys held" => new RecordingWriter(8192, in allKeys),
            "many bindings" => new RecordingWriter(256 * 1024, in manyBindings),
            "three frames" => ThreeFrames(),
            "most events" => MostEvents(),
            "many frames" => ManyFrames(),
            _ => Layout(recording).Writer,
        }).ToRecording();
    }

    private static UserBindings ManyBindings() => Bindings("m", [.. Enumerable.Range(0, 1024).Select(i =>
        new UserBindingsEntry(new(FormattableString.Invariant($"action-{i}"), 0, CompositePart.None, InputControl.ForKey(Scancode.Space)), null))]);

    private static RecordingWriter ThreeFrames()
    {
        RecordingWriter writer = Writer();
        Assert.True(writer.TryAddFrame(new InputBatch().Down(Scancode.W).Events, TimeSpan.FromTicks(3), _window, true));
        Assert.True(writer.TrySetFixedSteps(772));
        Assert.True(writer.TryAddFrame(new InputBatch().Text("a").Text("").Text("😀").Events, TimeSpan.Zero, _window, false));
        Assert.True(writer.TrySetFixedSteps(65_535));
        Assert.True(writer.TryAddFrame(new InputBatch().Events, TimeSpan.MaxValue, _window, false));
        return writer;
    }

    private static RecordingWriter MostEvents()
    {
        PlatformEvent[] events = [.. Enumerable.Repeat(TextEvent(0, 0), 65_536)];
        RecordingWriter writer = Writer(4 * 1024 * 1024);
        Assert.True(writer.TryAddFrame(Forge(events, default, false), TimeSpan.Zero, _window, false));
        Assert.True(AddEmpty(writer));
        Assert.True(writer.TrySetFixedSteps(1));
        return writer;
    }

    private static RecordingWriter ManyFrames()
    {
        RecordingWriter writer = Writer(1024 * 1024);
        InputBatch batch = new InputBatch().Down(Scancode.W).Text("néw");
        for (int i = 0; i < 1000; i++)
        {
            Assert.True(writer.TryAddFrame(batch.Events, TimeSpan.FromTicks(i), default, batchesSkipped: true));
            Assert.True(writer.TrySetFixedSteps(3));
        }

        return writer;
    }

    private static (RecordingWriter Writer, byte[] Expected) Layout(string recording) => recording switch
    {
        "empty" => (Writer(), Empty(frames: 0)),
        "start state" => StartState(),
        "16 contexts" => SixteenContexts(),
        "window kinds" => WindowKinds(),
        "input kinds" => InputKinds(),
        "kinds left out" => KindsLeftOut(),
        _ => throw new ArgumentOutOfRangeException(nameof(recording), recording, null),
    };

    // The header and the start block that Writer() makes, 144 bytes.
    private static byte[] Empty(byte frames) =>
    [
        .. "BEINPREC"u8,
        1, 0, // version
        0, 0, // flags
        80, 0, 0, 0, // the start block's length
        .. _mapHash,
        frames, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, // reserved

        0, // contexts
        51, 0, 0, 0, // the bindings' length
        .. "{\n  \"version\": 1,\n  \"map\": \"m\",\n  \"overrides\": []\n}"u8,
        1, 0, 0, 0, // players, the keyboard-and-mouse player, GamepadAssignment, flags
        0x00, 0x20, 0, 0, // TextCapacityBytes, 8,192
        0, 0, 0, 0, 0, 0, 0, 0, // mouse x, y
        0, 0, // held keys
        0, 0, 0, // held buttons, gamepads, custom controls
        0, 0, 0, // padding
    ];

    private static (RecordingWriter Writer, byte[] Expected) StartState()
    {
        string[] contexts = ["game", "menu-2"];
        HeldKey[] keys = [new(Scancode.W, new(0x77)), new((Scancode)400, new(0x40000051))];
        UserBindings bindings = Bindings(
            "player",
            new(new("jump", 1, CompositePart.None, InputControl.ForKey(Scancode.Space)), null),
            new(new("move", 0, CompositePart.Up, InputControl.ForMouseButton(MouseButton.X1)), null),
            new(new("fire", 2, CompositePart.None, default), null));
        RecordingWriter writer = new(4096, new()
        {
            MapHash = _mapHash,
            Contexts = contexts,
            BindingsJson = bindings.ToJson(),
            IsFocused = true,
            TextCapacityBytes = 0x01234,
            MousePosition = new(1.5f, -2.25f),
            HeldKeys = keys,
            HeldButtons = MouseButtons.Left | MouseButtons.X2,
        });
        return (writer,
        [
            .. "BEINPREC"u8,
            1, 0,
            0, 0,
            0x38, 0x01, 0, 0, // 312
            .. _mapHash,
            0, 0, 0, 0, 0, 0, 0, 0,
            0, 0, 0, 0, 0, 0, 0, 0,

            2, // contexts, the bottom one first
            4, .. "game"u8,
            6, .. "menu-2"u8,
            0x00, 0x01, 0, 0, // 256
            .. "{\n  \"version\": 1,\n  \"map\": \"player\",\n  \"overrides\": [\n"u8,
            .. "    { \"action\": \"jump\", \"binding\": 1, \"control\": \"key:Space\" },\n"u8,
            .. "    { \"action\": \"move\", \"binding\": 0, \"part\": \"Up\", \"control\": \"mouse:X1\" },\n"u8,
            .. "    { \"action\": \"fire\", \"binding\": 2, \"control\": null }\n  ]\n}"u8,
            1, 0, 0,
            1, // focused, outside the window
            0x34, 0x12, 0, 0,
            0x00, 0x00, 0xC0, 0x3F, 0x00, 0x00, 0x10, 0xC0, // 1.5, -2.25
            2, 0,
            26, 0, 0, 0, 0x77, 0, 0, 0,
            0x90, 0x01, 0, 0, 0x51, 0, 0, 0x40, // a scancode without a member
            0x11, // Left and X2
            0, 0,
            0, 0, // padding
        ]);
    }

    private static (RecordingWriter Writer, byte[] Expected) SixteenContexts()
    {
        string[] contexts = [.. Enumerable.Range(1, 16).Select(i => FormattableString.Invariant($"c{i}"))];
        RecordingWriter writer = new(4096, new()
        {
            MapHash = _mapHash,
            Contexts = contexts,
            BindingsJson = Bindings("m").ToJson(),
            IsInWindow = true,
            TextCapacityBytes = 1_048_576,
            MousePosition = new(-0f, float.MaxValue),
        });
        return (writer,
        [
            .. "BEINPREC"u8,
            1, 0,
            0, 0,
            136, 0, 0, 0,
            .. _mapHash,
            0, 0, 0, 0, 0, 0, 0, 0,
            0, 0, 0, 0, 0, 0, 0, 0,

            16,
            2, .. "c1"u8, 2, .. "c2"u8, 2, .. "c3"u8, 2, .. "c4"u8, 2, .. "c5"u8, 2, .. "c6"u8, 2, .. "c7"u8, 2, .. "c8"u8,
            2, .. "c9"u8, 3, .. "c10"u8, 3, .. "c11"u8, 3, .. "c12"u8, 3, .. "c13"u8, 3, .. "c14"u8, 3, .. "c15"u8, 3, .. "c16"u8,
            51, 0, 0, 0,
            .. "{\n  \"version\": 1,\n  \"map\": \"m\",\n  \"overrides\": []\n}"u8,
            1, 0, 0,
            2, // not focused, in the window
            0x00, 0x00, 0x10, 0x00,
            0x00, 0x00, 0x00, 0x80, 0xFF, 0xFF, 0x7F, 0x7F, // -0 and the largest float
            0, 0,
            0, 0, 0,
            0, 0, 0, 0, // padding
        ]);
    }

    private static (RecordingWriter Writer, byte[] Expected) WindowKinds()
    {
        WindowId other = new(8);
        PlatformEvent[] events =
        [
            PlatformEvent.Create(new(PlatformEventKind.WindowRestored, _window, 0x0102030405060708)),
            PlatformEvent.Create(new(PlatformEventKind.WindowFocusGained, other, 2)),
            PlatformEvent.Create(new(PlatformEventKind.WindowFocusLost, _window, 3)),
            PlatformEvent.Create(new(PlatformEventKind.WindowMouseEntered, other, 4)),
            PlatformEvent.Create(new(PlatformEventKind.WindowMouseLeft, _window, -5)),
        ];
        RecordingWriter writer = Writer();
        Assert.True(writer.TryAddFrame(Forge(events, default, false), TimeSpan.FromTicks(0x0123456789), _window, batchesSkipped: true));
        Assert.True(writer.TrySetFixedSteps(0x0102));
        return (writer,
        [
            .. Empty(frames: 1),

            5, 0, 0, 0, // events
            0x02, 0x01, // fixed steps
            1, 0, // flags: batches were skipped
            0, 0, 0, 0, // text bytes
            0, 0, 0, 0, // the reserved key and 0
            0x89, 0x67, 0x45, 0x23, 0x01, 0, 0, 0, // ticks

            11, 0, 0, 0,
            0, 0, 0, 0, // the input window
            0x08, 0x07, 0x06, 0x05, 0x04, 0x03, 0x02, 0x01, // timestamp
            .. new byte[24],

            12, 0, 0, 0,
            1, 0, 0, 0, // another window
            2, 0, 0, 0, 0, 0, 0, 0,
            .. new byte[24],

            13, 0, 0, 0,
            0, 0, 0, 0,
            3, 0, 0, 0, 0, 0, 0, 0,
            .. new byte[24],

            14, 0, 0, 0,
            1, 0, 0, 0,
            4, 0, 0, 0, 0, 0, 0, 0,
            .. new byte[24],

            15, 0, 0, 0,
            0, 0, 0, 0,
            0xFB, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
            .. new byte[24],
        ]);
    }

    private static (RecordingWriter Writer, byte[] Expected) InputKinds()
    {
        const KeyModifiers Modifiers = KeyModifiers.LeftShift | KeyModifiers.LeftControl | KeyModifiers.Caps; // 0x2041
        WindowId other = new(8);
        float nan = BitConverter.Int32BitsToSingle(0x7FC12345);

        // The values without a member are ones that the platform passes on.
        PlatformEvent[] events =
        [
            PlatformEvent.CreateKey(new(PlatformEventKind.KeyDown, _window, 1), new((Scancode)400, new(0x40000051), Modifiers, true)),
            PlatformEvent.CreateKey(new(PlatformEventKind.KeyUp, other, 2), new(Scancode.W, new(0x77), KeyModifiers.Scroll, false)),
            PlatformEvent.CreateText(new(PlatformEventKind.TextInput, default, 3), new(0, 3)),
            PlatformEvent.CreateMouseMotion(
                new(PlatformEventKind.MouseMotion, _window, 4), new(1.5f, -0f, nan, float.PositiveInfinity, (MouseButtons)0xA1)),
            PlatformEvent.CreateMouseButton(
                new(PlatformEventKind.MouseButtonDown, other, 5), new((MouseButton)6, 2, 0.1f, float.NegativeInfinity)),
            PlatformEvent.CreateMouseButton(new(PlatformEventKind.MouseButtonUp, _window, 6), new(MouseButton.Left, 255, 3f, 4.25f)),
            PlatformEvent.CreateMouseWheel(new(PlatformEventKind.MouseWheel, _window, 7), new(1f, -0.5f, 1024.75f, 2f)),
            PlatformEvent.CreateText(new(PlatformEventKind.TextInput, other, 8), new(3, 1)),
        ];
        RecordingWriter writer = Writer();
        Assert.True(writer.TryAddFrame(Forge(events, "néw"u8, false), TimeSpan.Zero, _window, batchesSkipped: false));
        return (writer,
        [
            .. Empty(frames: 1),

            8, 0, 0, 0,
            0, 0,
            0, 0,
            4, 0, 0, 0,
            0, 0, 0, 0,
            0, 0, 0, 0, 0, 0, 0, 0,

            19, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0,
            0x90, 0x01, // scancode
            0x41, 0x20, // modifiers
            0x51, 0x00, 0x00, 0x40, // keycode
            1, // repeat
            .. new byte[15],

            20, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0,
            26, 0,
            0x00, 0x80,
            0x77, 0, 0, 0,
            0,
            .. new byte[15],

            21, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, // no window counts as the input window
            0, 0, 0, 0, // offset
            3, 0, 0, 0, // length
            .. new byte[16],

            22, 0, 0, 0, 0, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0,
            0x00, 0x00, 0xC0, 0x3F, // x
            0x00, 0x00, 0x00, 0x80, // y
            0x45, 0x23, 0xC1, 0x7F, // delta x, the bits of the NaN
            0x00, 0x00, 0x80, 0x7F, // delta y
            0xA1, // buttons
            .. new byte[7],

            23, 0, 0, 0, 1, 0, 0, 0, 5, 0, 0, 0, 0, 0, 0, 0,
            6, // button
            2, // clicks
            0, 0,
            0xCD, 0xCC, 0xCC, 0x3D, // x
            0x00, 0x00, 0x80, 0xFF, // y
            .. new byte[12],

            24, 0, 0, 0, 0, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0,
            1,
            255,
            0, 0,
            0x00, 0x00, 0x40, 0x40,
            0x00, 0x00, 0x88, 0x40,
            .. new byte[12],

            25, 0, 0, 0, 0, 0, 0, 0, 7, 0, 0, 0, 0, 0, 0, 0,
            0x00, 0x00, 0x80, 0x3F, // x
            0x00, 0x00, 0x00, 0xBF, // y
            0x00, 0x18, 0x80, 0x44, // mouse x
            0x00, 0x00, 0x00, 0x40, // mouse y
            .. new byte[8],

            21, 0, 0, 0, 1, 0, 0, 0, 8, 0, 0, 0, 0, 0, 0, 0,
            3, 0, 0, 0,
            1, 0, 0, 0,
            .. new byte[16],

            .. "néw"u8,
            0, 0, 0, 0, // padding
        ]);
    }

    private static (RecordingWriter Writer, byte[] Expected) KindsLeftOut()
    {
        InputBatch some = new InputBatch().In(_window).Down(MouseButton.Left);
        InputBatch none = new InputBatch().In(_window);
        foreach (PlatformEventKind kind in _leftOut)
        {
            _ = some.Add(EventOf(kind));
            _ = none.Add(EventOf(kind));
        }

        RecordingWriter writer = Writer();
        Assert.True(writer.TryAddFrame(some.Wheel(0f, 1f).Events, TimeSpan.FromTicks(1), _window, batchesSkipped: false));
        Assert.True(writer.TryAddFrame(none.Events, TimeSpan.FromTicks(2), _window, batchesSkipped: true));
        return (writer,
        [
            .. Empty(frames: 2),

            2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            1, 0, 0, 0, 0, 0, 0, 0,

            23, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            .. new byte[12],

            25, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0, 0, 0, 0, 0x00, 0x00, 0x80, 0x3F,
            .. new byte[16],

            0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            2, 0, 0, 0, 0, 0, 0, 0,
        ]);
    }
}
