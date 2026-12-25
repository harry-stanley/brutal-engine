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
    public void Bytes_MatchTheLayout(string recording)
    {
        (RecordingWriter writer, byte[] expected) = recording switch
        {
            "empty" => (Writer(), Empty()),
            "start state" => StartState(),
            _ => SixteenContexts(),
        };

        byte[] bytes = writer.ToRecording().ToBytes();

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
        RecordingWriter writer = new(1024, new() { MapHash = _mapHash, Bindings = Bindings(map) });

        byte[] bytes = writer.ToRecording().ToBytes();

        Assert.Equal((uint)size, U32(bytes, 12));
        Assert.Equal(new byte[size - 76 - map.Length], bytes[(64 + 76 + map.Length)..(64 + size)]);
        Assert.Equal(64 + size + Hash, bytes.Length);
    }

    [Fact]
    public void StartBlock_AllKeysHeld()
    {
        HeldKey[] keys = [.. Enumerable.Range(1, 511).Select(scancode => new HeldKey((Scancode)scancode, new((uint)scancode << 16)))];

        byte[] bytes = new RecordingWriter(8192, new() { MapHash = _mapHash, Bindings = Bindings("m"), HeldKeys = keys })
            .ToRecording().ToBytes();

        // The count is the last thing before the keys: 72 bytes into the start block.
        Assert.Equal(4168u, U32(bytes, 12));
        Assert.Equal(511, U16(bytes, 64 + 72));
        Assert.Equal([0xFF, 0x01, 0, 0, 0, 0, 0xFF, 0x01], bytes[(64 + 74 + (510 * 8))..(64 + 74 + (511 * 8))]);
    }

    // The length of the bindings, and the whole block's, need more than 16 bits.
    [Fact]
    public void StartBlock_ManyBindings()
    {
        UserBindings bindings = Bindings("m", [.. Enumerable.Range(0, 1024).Select(i =>
            new UserBindingsEntry(new(FormattableString.Invariant($"action-{i}"), 0, CompositePart.None, InputControl.ForKey(Scancode.Space)), null))]);
        byte[] json = bindings.ToJson();
        Assert.True(json.Length > ushort.MaxValue);

        byte[] bytes = new RecordingWriter(256 * 1024, new() { MapHash = _mapHash, Bindings = bindings }).ToRecording().ToBytes();

        Assert.Equal((uint)bytes.Length - 64 - Hash, U32(bytes, 12));
        Assert.Equal((uint)json.Length, U32(bytes, 65));
        Assert.Equal(json, bytes[69..(69 + json.Length)]);
    }

    // The header and the start block that Writer() makes, 144 bytes.
    private static byte[] Empty() =>
    [
        .. "BEINPREC"u8,
        1, 0, // version
        0, 0, // flags
        80, 0, 0, 0, // the start block's length
        .. _mapHash,
        0, 0, 0, 0, 0, 0, 0, 0, // frames
        0, 0, 0, 0, 0, 0, 0, 0, // reserved

        0, // contexts
        51, 0, 0, 0, // the bindings' length
        .. "{\n  \"version\": 1,\n  \"map\": \"m\",\n  \"overrides\": []\n}"u8,
        1, 0, 0, 0, // players, the keyboard-and-mouse player, GamepadAssignment, flags
        0, 0, 0, 0, // TextCapacityBytes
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
            Bindings = bindings,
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
            Bindings = Bindings("m"),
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
}
