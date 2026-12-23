using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BrutalEngine.Rendering2D.Tests.Materials;

/// <summary>
/// Cooked shader payloads (<c>SHDR</c>) for the tests, written from the tables in docs/design/asset-pipeline.md, section 3.
/// It shares nothing with the readers under test. It writes any value that fits its field, valid or not, and throws for one
/// that doesn't. A new one is a small valid payload: one fragment entry point, nothing else.
/// </summary>
internal sealed record ShaderPayloadBuilder
{
    // Throws for text that has no UTF-8 form.
    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The shortest code: SPIR-V's header of five words. Magic, version 1.6, generator, bound and schema.</summary>
    public static IReadOnlyList<byte> ShortestCode { get; } =
        [0x03, 0x02, 0x23, 0x07, 0x00, 0x06, 0x01, 0x00, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0];

    public ushort PushConstantSize { get; init; }

    /// <summary>1 vertex, 2 fragment, 4 compute, added up.</summary>
    public ushort PushConstantStages { get; init; }

    /// <summary>0 column-major, 1 row-major.</summary>
    public ushort MatrixLayout { get; init; }

    /// <summary>The first 16 bytes of the source's hash.</summary>
    public IReadOnlyList<byte> SourceHash { get; init; } = [.. Enumerable.Range(0xA0, 16).Select(i => (byte)i)];

    public string CompilerTag { get; init; } = "v2026.21";

    /// <summary>The entry points. The stage is 1 vertex, 2 fragment or 4 compute; only compute has a thread group.</summary>
    public IReadOnlyList<(string Name, ushort Stage, ushort X, ushort Y, ushort Z, IReadOnlyList<byte> Code)> EntryPoints { get; init; } =
        [("main", 2, 0, 0, 0, ShortestCode)];

    /// <summary>The bindings, ascending by set, then binding. The type is a <c>BindingType</c>'s value.</summary>
    public IReadOnlyList<(string Name, ushort Set, ushort Binding, byte Type, ushort Count, ushort Visibility)> Bindings { get; init; } = [];

    /// <summary>The vertex inputs, ascending by location. The format is a <c>VertexFormat</c>'s value.</summary>
    public IReadOnlyList<(string Name, ushort Location, byte Format)> VertexInputs { get; init; } = [];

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

    /// <summary>The payload: header, tables, code, strings.</summary>
    /// <exception cref="OverflowException">A count or a length in bytes is above 65,535.</exception>
    /// <exception cref="EncoderFallbackException">A name or the tag has no UTF-8 form.</exception>
    /// <exception cref="InvalidOperationException">The source's hash isn't 16 bytes long.</exception>
    public byte[] Build()
    {
        if (SourceHash.Count != 16)
        {
            throw new InvalidOperationException($"The source's hash has {SourceHash.Count} bytes, not 16.");
        }

        List<byte> strings = [];
        List<byte> tables = [];
        (int tagOffset, int tagLength) = AddString(CompilerTag);

        int codeOffset = 48 + (24 * EntryPoints.Count) + (16 * Bindings.Count) + (12 * VertexInputs.Count);
        foreach ((string name, ushort stage, ushort x, ushort y, ushort z, IReadOnlyList<byte> code) in EntryPoints)
        {
            (int nameOffset, int nameLength) = AddString(name);
            AddU16(tables, stage, x, y, z);
            AddU32(tables, nameOffset);
            AddU16(tables, nameLength, 0);
            AddU32(tables, codeOffset, code.Count);
            codeOffset += code.Count;
        }

        foreach ((string name, ushort set, ushort binding, byte type, ushort count, ushort visibility) in Bindings)
        {
            (int nameOffset, int nameLength) = AddString(name);
            AddU16(tables, set, binding, type, count, visibility, nameLength);
            AddU32(tables, nameOffset);
        }

        foreach ((string name, ushort location, byte format) in VertexInputs)
        {
            (int nameOffset, int nameLength) = AddString(name);
            AddU16(tables, location, format);
            AddU32(tables, nameOffset);
            AddU16(tables, nameLength, 0);
        }

        List<byte> payload = [];
        AddU16(payload, 1, 0, EntryPoints.Count, Bindings.Count, VertexInputs.Count, PushConstantSize, PushConstantStages, MatrixLayout);
        AddU32(payload, codeOffset, strings.Count);
        payload.AddRange(SourceHash);
        AddU32(payload, tagOffset);
        AddU16(payload, tagLength, 0);
        return [.. payload, .. tables, .. EntryPoints.SelectMany(entryPoint => entryPoint.Code), .. strings];

        (int Offset, int Length) AddString(string text)
        {
            int offset = strings.Count;
            strings.AddRange(_utf8.GetBytes(text));
            return (offset, strings.Count - offset);
        }

        static void AddU16(List<byte> bytes, params ReadOnlySpan<int> values)
        {
            foreach (int value in values)
            {
                ushort field = checked((ushort)value);
                bytes.AddRange([(byte)field, (byte)(field >> 8)]);
            }
        }

        static void AddU32(List<byte> bytes, params ReadOnlySpan<int> values)
        {
            foreach (int value in values)
            {
                byte[] four = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(four, value);
                bytes.AddRange(four);
            }
        }
    }
}
