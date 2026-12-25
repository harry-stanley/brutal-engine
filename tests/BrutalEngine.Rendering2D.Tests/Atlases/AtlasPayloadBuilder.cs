using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;

namespace BrutalEngine.Rendering2D.Tests.Atlases;

/// <summary>
/// Cooked atlas payloads (<c>ATLS</c>) for the tests: the reference writer, written from the tables in
/// docs/design/rendering2d.md, section 5. It shares nothing with the readers under test. A new one is the note's worked
/// example.
/// </summary>
/// <remarks>
/// It works out the counts, the names' places and the regions' keys, and writes every other value as given, so a test can
/// give a wrong one. A name that its length field can't hold or that isn't valid UTF-16 throws. The names stand in the
/// string table one after another, the regions' first.
/// </remarks>
internal sealed record AtlasPayloadBuilder
{
    /// <summary>An id that is none.</summary>
    public const string NoId = "00000000-0000-0000-0000-000000000000";

    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The pages. Ids are in their text form, whose order is that of the payload's bytes.</summary>
    public IReadOnlyList<(string Texture, uint Width, uint Height)> Pages { get; init; } = [("0f8fad5b-d9cb-469f-a165-70867728950e", 16, 16)];

    public IReadOnlyList<PackedRegion> Regions { get; init; } =
    [
        new("hero")
        {
            Texels = (2, 1, 12, 14),
            Offset = (2, 1),
            Source = (16, 16),
            Pivot = new Vector2(8f, 16f),
            Member = "3e2a91c4-7b0d-4f52-8a61-b093d417e825",
        },
    ];

    public IReadOnlyList<PackedTag> Tags { get; init; } = [];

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

    /// <summary>The payload, in the order of the note's table.</summary>
    public byte[] Build()
    {
        List<byte> payload = [];
        List<byte> strings = [];
        AddU16(1, 0);
        AddU32((uint)Pages.Count, (uint)Regions.Count, (uint)Tags.Count);
        AddU32((uint)Regions.Select(region => region.Name).Concat(Tags.Select(tag => tag.Name)).Sum(name => _strictUtf8.GetByteCount(name)), 0, 0, 0);

        foreach ((string texture, uint width, uint height) in Pages)
        {
            AddId(texture);
            AddU32(width, height);
        }

        foreach (PackedRegion region in Regions)
        {
            byte[] name = _strictUtf8.GetBytes(region.Name);
            AddU32(name.Aggregate(0x811C_9DC5u, (hash, value) => unchecked((hash ^ value) * 0x0100_0193u)), (uint)strings.Count);
            payload.AddRange([checked((byte)name.Length), region.Kind]);
            AddU16(region.Page);
            AddU16(region.Texels.X, region.Texels.Y, region.Texels.Width, region.Texels.Height);
            AddU16(region.Offset.X, region.Offset.Y, region.Source.Width, region.Source.Height);
            AddU32(BitConverter.SingleToUInt32Bits(region.Pivot.X), BitConverter.SingleToUInt32Bits(region.Pivot.Y));
            AddU16(region.Slice.X, region.Slice.Y, region.Slice.Width, region.Slice.Height);
            AddU32(region.DurationMs);
            AddId(region.Member);
            strings.AddRange(name);
        }

        foreach (PackedTag tag in Tags)
        {
            byte[] name = _strictUtf8.GetBytes(tag.Name);
            AddU32((uint)strings.Count);
            AddU16(checked((ushort)name.Length));
            payload.AddRange([tag.Direction, 0]);
            AddU16(tag.From, tag.To, tag.Repeat, 0);
            strings.AddRange(name);
        }

        return [.. payload, .. strings];

        void AddU16(params ReadOnlySpan<ushort> values)
        {
            foreach (ushort value in values)
            {
                payload.AddRange([(byte)value, (byte)(value >> 8)]);
            }
        }

        void AddU32(params ReadOnlySpan<uint> values)
        {
            foreach (uint value in values)
            {
                AddU16((ushort)value, (ushort)(value >> 16));
            }
        }

        void AddId(string id) => payload.AddRange(Guid.ParseExact(id, "D").ToByteArray(bigEndian: true));
    }
}

internal sealed record PackedRegion(string Name)
{
    /// <summary>0 an atlas member, 1 an Aseprite frame, 2 an Aseprite slice.</summary>
    public byte Kind { get; init; }

    public ushort Page { get; init; }

    /// <summary>The trimmed rectangle in the page.</summary>
    public (ushort X, ushort Y, ushort Width, ushort Height) Texels { get; init; }

    /// <summary>The trimmed rectangle's place in the source frame.</summary>
    public (ushort X, ushort Y) Offset { get; init; }

    public (ushort Width, ushort Height) Source { get; init; } = (1, 1);

    public Vector2 Pivot { get; init; }

    /// <summary>The slice's centre in the source frame; all 0 for none.</summary>
    public (ushort X, ushort Y, ushort Width, ushort Height) Slice { get; init; }

    public uint DurationMs { get; init; }

    /// <summary>The member's id for kind 0, else none.</summary>
    public string Member { get; init; } = AtlasPayloadBuilder.NoId;
}

/// <summary>The direction is 0 to 3: forward, reverse, ping-pong, ping-pong reverse.</summary>
internal sealed record PackedTag(string Name, ushort From, ushort To, byte Direction = 0, ushort Repeat = 0);
