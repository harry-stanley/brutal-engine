using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace BrutalEngine.Rendering2D.Tests.Materials;

/// <summary>
/// Cooked material payloads (<c>MATL</c>) for the tests, written from the table in docs/design/rendering2d-materials.md,
/// section 4. It shares nothing with the readers under test. It writes any value that fits its field, valid or not, and
/// throws for one that doesn't. A new one is the note's worked example.
/// </summary>
internal sealed record MaterialPayloadBuilder
{
    // Throws for text that has no UTF-8 form.
    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>0 custom, 1 bitmap text, 2 SDF text.</summary>
    public byte Kind { get; init; }

    /// <summary>0 premultiplied alpha, 1 additive, 2 opaque.</summary>
    public byte Blend { get; init; }

    /// <summary>0 nearest, 1 linear.</summary>
    public byte Filter { get; init; } = 1;

    /// <summary>The shader's id in its text form, whose order is that of the payload's bytes.</summary>
    public string Shader { get; init; } = "5d6a0c3e-1f2b-4c8d-9e7a-0b1c2d3e4f50";

    public string EntryPoint { get; init; } = "dissolve";

    /// <summary>The parameters. The type is 0 to 4: float, float2, float4, colour, int. The value has four numbers.</summary>
    public IReadOnlyList<(string Name, byte Type, float[] Value, float Min, float Max)> Parameters { get; init; } =
        [("amount", 0, [0.5f, 0f, 0f, 0f], 0f, 1f)];

    /// <summary>The textures, with their ids in text form.</summary>
    public IReadOnlyList<(string Name, string Id)> Textures { get; init; } = [("noise", "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d")];

    /// <summary>A material of a built-in kind, without parameters.</summary>
    public static MaterialPayloadBuilder BuiltIn(byte kind) =>
        new() { Kind = kind, Shader = Guid.Empty.ToString(), EntryPoint = "", Parameters = [], Textures = [] };

    /// <summary>Replaces bytes of a payload.</summary>
    /// <param name="payload">The payload to change.</param>
    /// <param name="offset">Where the value starts.</param>
    /// <param name="size">How many of its bytes to write, 1 to 4, the lowest first.</param>
    /// <param name="value">The value.</param>
    /// <exception cref="ArgumentOutOfRangeException">The value needs more bytes.</exception>
    public static void Replace(byte[] payload, int offset, int size, uint value)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual((ulong)value >> (8 * size), 0ul, nameof(value));
        for (int i = 0; i < size; i++)
        {
            payload[offset + i] = (byte)(value >> (8 * i));
        }
    }

    /// <summary>The payload, in the order of the table.</summary>
    /// <exception cref="OverflowException">A count, or the length of a name in bytes, doesn't fit its field.</exception>
    /// <exception cref="EncoderFallbackException">A name has no UTF-8 form.</exception>
    /// <exception cref="InvalidOperationException">A value doesn't have four numbers, or an id 16 bytes.</exception>
    public byte[] Build()
    {
        byte[] entryPoint = _utf8.GetBytes(EntryPoint);
        List<byte> strings = [.. entryPoint];
        List<byte> payload = [];
        AddU16(1);
        payload.AddRange([Kind, Blend, Filter, checked((byte)Parameters.Count), checked((byte)Textures.Count), 0]);
        AddId(Shader);
        AddU16(entryPoint.Length);
        AddU16(0);
        AddU32(0); // the size of the strings, known at the end

        foreach ((string name, byte type, float[] value, float min, float max) in Parameters)
        {
            Require(value.Length == 4, $"The value of {name} has {value.Length} numbers, not 4.");
            AddName(name);
            payload.AddRange([type, 0, 0]);
            foreach (float number in (float[])[.. value, min, max])
            {
                AddU32(BitConverter.SingleToInt32Bits(number));
            }
        }

        foreach ((string name, string id) in Textures)
        {
            AddName(name);
            payload.AddRange([0, 0, 0]);
            AddId(id);
        }

        byte[] built = [.. payload, .. strings];
        Replace(built, 28, 4, (uint)strings.Count);
        return built;

        void AddName(string name)
        {
            byte[] bytes = _utf8.GetBytes(name);
            AddU32(strings.Count);
            payload.Add(checked((byte)bytes.Length));
            strings.AddRange(bytes);
        }

        void AddU16(int value)
        {
            ushort field = checked((ushort)value);
            payload.AddRange([(byte)field, (byte)(field >> 8)]);
        }

        void AddU32(int value)
        {
            byte[] bytes = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
            payload.AddRange(bytes);
        }

        void AddId(string id)
        {
            byte[] bytes = Convert.FromHexString(id.Replace("-", "", StringComparison.Ordinal));
            Require(bytes.Length == 16, $"The id {id} has {bytes.Length} bytes, not 16.");
            payload.AddRange(bytes);
        }

        static void Require(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
    }
}
