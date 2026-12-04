using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Runtime.Imaging;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Runtime.Tests.Imaging;

/// <summary>
/// Property test of the container reader over untrusted bytes (docs/design/runtime.md section 5, "Decoding"): raw
/// random bytes, random chunk lists, and near-valid containers with one chunk added, removed, truncated or flipped.
/// The samples run in a fixed sequence on this one thread, so each one's allocation is measured exactly; the run goes
/// on until the coverage guard holds.
/// </summary>
public sealed class PngContainerProperties
{
    private const int MinIterations = 2_000;
    private const int MaxIterations = 50_000;
    private const ulong Seed = 0x0375_5EED_0000_0001;

    private static readonly Gen<uint> _side = Gen.Frequency(
        (8, Gen.UInt[1, 16]),
        (1, Gen.OneOf(0u, 8192u, 8193u, 0x8000_0000u, uint.MaxValue)));

    private static readonly Gen<byte[]> _ihdrData =
        from width in _side
        from height in _side
        from bitDepth in Gen.Frequency((9, Gen.Const((byte)8)), (1, Gen.Byte))
        from colourType in Gen.Frequency((9, Gen.OneOf((byte)2, (byte)6)), (1, Gen.Byte))
        from methods in Gen.Frequency((9, Gen.Const(0)), (1, Gen.Int[1, 7]))
        select PngBuilder.IhdrData(width, height, bitDepth, colourType, (byte)(methods & 1), (byte)((methods >> 1) & 1), (byte)(methods >> 2));

    private static readonly Gen<(string Type, byte[] Data, bool BadCrc)> _anyChunk =
        from type in Gen.OneOf("IHDR", "PLTE", "IDAT", "IEND", "tRNS", "skIp", "QUUX", "sk@p")
        from data in type switch
        {
            "IHDR" => Gen.Frequency((9, _ihdrData), (1, Gen.Byte.Array[12, 14])),
            "tRNS" => Gen.Byte.Array[5, 7],
            _ => Gen.Byte.Array[0, 6],
        }
        from badCrc in Gen.Frequency((19, Gen.Const(false)), (1, Gen.Const(true)))
        select (type, data, badCrc);

    private static readonly Gen<List<(string Type, byte[] Data, bool BadCrc)>> _nearValid =
        from ihdr in _ihdrData
        from trns in Gen.Byte.Array[6].Array[0, 1]
        from idats in Gen.Byte.Array[0, 6].Array[1, 3]
        from edit in Gen.Int[0, 2]
        from position in Gen.Int[0, 7]
        from chunk in _anyChunk
        select Edit([("IHDR", ihdr, false), .. Chunks("tRNS", trns), .. Chunks("IDAT", idats), ("IEND", [], false)], edit, position, chunk);

    private static readonly Gen<byte[]> _inputs = Gen.Frequency(
        (1, Gen.Byte.Array[0, 64]),
        (2, _anyChunk.List[0, 6].Select(Serialise)),
        (7, from chunks in _nearValid
            from damage in Gen.Int[0, 5]
            from at in Gen.Int[0, 1_000]
            from value in Gen.Byte
            select Damage(Serialise(chunks), damage, at, value)));

    [Fact]
    public void RandomBytes_NeverThrowWithinBound()
    {
        var messages = new HashSet<string>(StringComparer.Ordinal);
        int successes = 0;
        _ = PngContainer.Read(PngBuilder.Minimal());
        _ = PngContainer.Read([]);

        uint stream = 0;
        for (; stream < MaxIterations && (stream < MinIterations || successes < 50 || messages.Count < 26); stream++)
        {
            byte[] png = _inputs.Generate(new PCG(stream, Seed), null, out _);
            try
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                Result<PngContainer> result = PngContainer.Read(png);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

                Assert.Equal(0, allocated);
                if (result.TryGetValue(out PngContainer container))
                {
                    successes++;
                    Assert.InRange(container.IdatStart, 33, container.IdatEnd - 12);
                    Assert.InRange(container.IdatEnd, container.IdatStart + 12, png.Length - 12);
                    Assert.InRange((long)container.Header.Width * container.Header.Height, 1, 16_777_216);
                }
                else
                {
                    Assert.True(result.Error.Kind is ErrorKind.InvalidData or ErrorKind.Unsupported, result.Error.ToString());
                    _ = messages.Add(result.Error.Message);
                }
            }
            catch (Exception exception)
            {
                throw new XunitException($"Sample {stream} (PCG stream {stream}, seed 0x{Seed:X}) failed: {Convert.ToHexString(png)}", exception);
            }
        }

        // The rules have 27 failure messages; every one but the 64 MiB limit's (these inputs are small) must be reached.
        Assert.True(successes >= 50 && messages.Count == 26, $"After {stream} samples: {successes} valid, {messages.Count} distinct messages.");
    }

    private static IEnumerable<(string Type, byte[] Data, bool BadCrc)> Chunks(string type, byte[][] datas)
    {
        foreach (byte[] data in datas)
        {
            yield return (type, data, false);
        }
    }

    /// <summary>Edit 0 keeps the chunks, 1 inserts <paramref name="chunk"/> and 2 removes one.</summary>
    private static List<(string Type, byte[] Data, bool BadCrc)> Edit(
        List<(string Type, byte[] Data, bool BadCrc)> chunks, int edit, int position, (string Type, byte[] Data, bool BadCrc) chunk)
    {
        if (edit == 1)
        {
            chunks.Insert(position % (chunks.Count + 1), chunk);
        }
        else if (edit == 2)
        {
            chunks.RemoveAt(position % chunks.Count);
        }

        return chunks;
    }

    private static byte[] Serialise(List<(string Type, byte[] Data, bool BadCrc)> chunks)
    {
        var builder = PngBuilder.WithSignature();
        foreach ((string type, byte[] data, bool badCrc) in chunks)
        {
            _ = builder.Chunk(type, data, crcXor: badCrc ? 1u : 0u);
        }

        return builder.ToArray();
    }

    /// <summary>Damage 0 to 2 keeps the bytes, 3 truncates them, 4 overwrites a byte and 5 appends one.</summary>
    private static byte[] Damage(byte[] png, int damage, int at, byte value)
    {
        switch (damage)
        {
            case 3:
                return png[..(at % png.Length)];
            case 4:
                png[at % png.Length] = value;
                return png;
            case 5:
                return [.. png, value];
            default:
                return png;
        }
    }
}
