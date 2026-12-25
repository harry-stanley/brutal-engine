using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BrutalEngine.Core;

namespace BrutalEngine.Input.Recording;

/// <summary>
/// Checks the bytes of a file that is to be an <see cref="InputRecording"/>, from its start to its end
/// (docs/design/input.md, section 7). The file can come from anyone, so nothing in it is believed: every value is read
/// inside the part that it belongs to, and a length or a count is compared with the bytes that are left before it is used.
/// </summary>
/// <remarks>
/// The first failure is kept, and nothing is read after it: from then on a value reads as 0 and a check does nothing. So a
/// check needs no branch of its own, and only a loop has to look. Allocates only the message of a failure and what
/// <see cref="UserBindings.FromJson"/> does. The time grows with the number of bytes.
/// </remarks>
internal ref struct RecordingChecker
{
    // Of the start block's flags: bit 0 focused, bit 1 in the window, bit 2 GamepadsWhileUnfocused.
    private const int StartFlags = 0b111;
    private const int GamepadsWhileUnfocused = 0b100;

    private readonly ReadOnlySpan<byte> _bytes;

    // Where the next value is, and where the part ends that it has to be in.
    private int _next;
    private int _end;

    // The value that was read last, for the message.
    private string _field = "";
    private int _at;
    private EngineError? _error;

    private RecordingChecker(ReadOnlySpan<byte> bytes)
    {
        _bytes = bytes;
        _end = bytes.Length;
    }

    /// <summary>Checks a whole file.</summary>
    /// <param name="bytes">The file's bytes.</param>
    /// <returns>
    /// The first failure, as <see cref="InputRecording.Read"/> documents it, or <see langword="null"/> when the bytes are a
    /// recording that this version can replay.
    /// </returns>
    internal static EngineError? FirstError(ReadOnlySpan<byte> bytes)
    {
        RecordingChecker checker = new(bytes);
        checker.CheckHeader();
        checker.CheckStart();
        checker.CheckNoFrames();
        return checker._error;
    }

    private void CheckHeader()
    {
        _ = Fits(RecordingFormat.HeaderSize + RecordingFormat.HashSize, "header and hash");
        Require(Take(RecordingFormat.Magic.Length, "magic").SequenceEqual(RecordingFormat.Magic), "expected BEINPREC");
        ushort version = UInt16("version");
        RequireKnown(version <= RecordingFormat.Version, version);
        RequireEqual(version, RecordingFormat.Version);
        RequireZero(sizeof(ushort), "header flags");
        _next = RecordingFormat.FrameCountOffset + sizeof(ulong);
        RequireZero(sizeof(ulong), "reserved byte");
        if (_error is not null)
        {
            return;
        }

        // Not a guard against an attacker, who can work the hash out too: it tells a damaged file from one that is wrong.
        Span<byte> hash = stackalloc byte[RecordingFormat.HashSize];
        _next = _end - RecordingFormat.HashSize;
        _ = SHA256.HashData(_bytes[.._next], hash);
        Require(Take(RecordingFormat.HashSize, "hash").SequenceEqual(hash), "not that of the bytes before it, so the file is damaged");
    }

    private void CheckStart()
    {
        _end = _bytes.Length - RecordingFormat.HashSize;
        _next = RecordingFormat.StartSizeOffset;
        uint size = UInt32("start block length");
        RequireAtMost(size, _end - RecordingFormat.HeaderSize);
        if (_error is not null)
        {
            return;
        }

        _next = RecordingFormat.HeaderSize;
        _end = _next + (int)size;
        CheckContexts();
        uint length = UInt32("bindings length");
        RequireAtMost(length, _end - _next);
        ReadOnlySpan<byte> json = Take(length, "bindings");
        if (_error is null && UserBindings.FromJson(json) is { IsSuccess: false } refused)
        {
            Fail(refused.Error.Kind, refused.Error.Message);
        }

        CheckOptions();
        CheckHeldKeys();
        byte buttons = Byte("held buttons");
        Require((buttons & ~(int)RecordingFormat.AllButtons) == 0, buttons, "bits of buttons with a member only");
        byte gamepads = Byte("gamepad count");
        RequireKnown(gamepads == 0, gamepads);
        byte customControls = Byte("custom control count");
        RequireKnown(customControls == 0, customControls);

        // The length is judged once the content is known, and before the padding that it decides about.
        int content = _next;
        _next = RecordingFormat.StartSizeOffset;
        RequireEqual(UInt32("start block length"), (uint)RecordingFormat.Pad(content - RecordingFormat.HeaderSize));
        _next = content;
        RequireZero(_end - content, "padding");
    }

    private void CheckContexts()
    {
        byte count = Byte("context count");
        RequireAtMost(count, InputService.MaxContextDepth);
        Span<Range> earlier = stackalloc Range[InputService.MaxContextDepth];
        Span<char> name = stackalloc char[byte.MaxValue];
        for (int i = 0; i < count && _error is null; i++)
        {
            byte length = Byte("context name length");
            RequireAtMost(length, _end - _next);
            ReadOnlySpan<byte> bytes = Take(length, "context name");

            // A character for each byte: one outside ASCII isn't in the grammar, whatever it would mean in UTF-8.
            _ = Encoding.Latin1.GetChars(bytes, name);
            Require(InputMapRules.IsName(name[..bytes.Length]), "expected " + InputMapRules.NameGrammar);
            for (int j = 0; j < i; j++)
            {
                Require(!_bytes[earlier[j]].SequenceEqual(bytes), "there twice, expected each context once");
            }

            earlier[i] = _at.._next;
        }
    }

    private void CheckOptions()
    {
        byte players = Byte("player count");
        Require(players is >= 1 and <= RecordingFormat.MaxPlayers, players, "1 to 8");
        RequireKnown(players == 1, players);
        byte keyboardPlayer = Byte("keyboard player");
        Require(keyboardPlayer < players, keyboardPlayer, "a number below the player count");
        byte assignment = Byte("gamepad assignment");
        RequireAtMost(assignment, 1);
        RequireKnown(assignment == 0, assignment);
        byte flags = Byte("start flags");
        Require((flags & ~StartFlags) == 0, flags, "bits 0 to 2 only");
        RequireKnown((flags & GamepadsWhileUnfocused) == 0, flags);
        uint textCapacity = UInt32("text capacity");
        Require(textCapacity is >= 1024 and <= 1_048_576, textCapacity, "1024 to 1048576");
        float x = Single("mouse x");
        Require(float.IsFinite(x), x, "a finite number");
        float y = Single("mouse y");
        Require(float.IsFinite(y), y, "a finite number");
    }

    private void CheckHeldKeys()
    {
        ushort count = UInt16("held key count");
        RequireAtMost(count, (_end - _next) / RecordingFormat.HeldKeySize);
        Span<bool> held = stackalloc bool[InputDevices.ScancodeCount];
        for (int i = 0; i < count && _error is null; i++)
        {
            ushort scancode = UInt16("held scancode");
            Require(scancode is >= 1 and < InputDevices.ScancodeCount, scancode, "1 to 511");
            ref bool isHeld = ref held[scancode % InputDevices.ScancodeCount]; // so that a refused one is in the array too
            Require(!isHeld, scancode, "each key once");
            isHeld = true;
            RequireZero(sizeof(ushort), "unused byte");
            _ = UInt32("held keycode"); // any
        }
    }

    // The frames aren't read yet.
    private void CheckNoFrames()
    {
        _end = _bytes.Length - RecordingFormat.HashSize;
        int left = _end - _next;
        _next = RecordingFormat.FrameCountOffset;
        ulong frames = UInt64("frame count");
        RequireKnown(frames == 0, frames);
        Require(left == 0, frames, "the number of frames");
    }

    // Starts the next value, and refuses it when its part ends too early for it.
    private bool Fits(long count, string field)
    {
        if (_error is not null)
        {
            return false;
        }

        _field = field;
        _at = _next;
        if (count > _end - _next)
        {
            Fail(ErrorKind.InvalidData, FormattableString.Invariant($"{_end - _next} bytes left, expected {count}"));
        }

        return _error is null;
    }

    // Empty after a failure.
    private ReadOnlySpan<byte> Take(long count, string field)
    {
        if (!Fits(count, field))
        {
            return default;
        }

        _next += (int)count;
        return _bytes[_at.._next];
    }

    private byte Byte(string field) => Take(sizeof(byte), field) is [byte value] ? value : (byte)0;

    private ushort UInt16(string field)
    {
        _ = BinaryPrimitives.TryReadUInt16LittleEndian(Take(sizeof(ushort), field), out ushort value);
        return value;
    }

    private uint UInt32(string field)
    {
        _ = BinaryPrimitives.TryReadUInt32LittleEndian(Take(sizeof(uint), field), out uint value);
        return value;
    }

    private ulong UInt64(string field)
    {
        _ = BinaryPrimitives.TryReadUInt64LittleEndian(Take(sizeof(ulong), field), out ulong value);
        return value;
    }

    private float Single(string field) => BitConverter.UInt32BitsToSingle(UInt32(field));

    private void Require(bool isValid, string problem)
    {
        if (!isValid)
        {
            Fail(ErrorKind.InvalidData, problem);
        }
    }

    private void Require<T>(bool isValid, T value, string expected)
    {
        if (!isValid)
        {
            Fail(ErrorKind.InvalidData, FormattableString.Invariant($"{value}, expected {expected}"));
        }
    }

    private void RequireEqual<T>(T value, T expected)
        where T : IEquatable<T>
    {
        if (!value.Equals(expected))
        {
            Fail(ErrorKind.InvalidData, FormattableString.Invariant($"{value}, expected {expected}"));
        }
    }

    private void RequireAtMost(long value, long most)
    {
        if (value > most)
        {
            Fail(ErrorKind.InvalidData, FormattableString.Invariant($"{value}, expected at most {most}"));
        }
    }

    // Names the first byte that isn't 0.
    private void RequireZero(long count, string field)
    {
        int used = Take(count, field).IndexOfAnyExcept((byte)0);
        if (used >= 0)
        {
            _at += used;
            Require(false, _bytes[_at], "0");
        }
    }

    // For what the format has and this version can't replay.
    private void RequireKnown<T>(bool isKnown, T value)
    {
        if (!isKnown)
        {
            Fail(ErrorKind.Unsupported, FormattableString.Invariant($"{value}, recorded by a newer engine"));
        }
    }

    private void Fail(ErrorKind kind, string problem) =>
        _error ??= new(kind, string.Create(CultureInfo.InvariantCulture, $"input recording: {_field} at offset {_at}: {problem}"));
}
