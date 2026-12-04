using System;

namespace BrutalEngine.Runtime.Imaging;

/// <summary>
/// The CRC-32 that PNG chunks carry (ISO 3309, polynomial 0x04C11DB7 in its reflected form 0xEDB88320, as in the PNG
/// specification's sample code). <c>System.IO.Hashing</c> isn't part of the shared framework, so Runtime keeps its own.
/// </summary>
/// <remarks>Stateless and thread-safe. Allocates nothing after its 1 KB table is built on first use.</remarks>
internal static class Crc32
{
    private const uint ReflectedPolynomial = 0xEDB8_8320;

    private static readonly uint[] _table = CreateTable();

    /// <summary>Computes the CRC-32 of <paramref name="data"/>.</summary>
    /// <param name="data">The bytes to check.</param>
    /// <returns>The CRC-32; 0 for empty data.</returns>
    public static uint Compute(ReadOnlySpan<byte> data) => Append(0, data);

    /// <summary>Continues a CRC-32 over more data.</summary>
    /// <param name="crc">The CRC-32 of the data before <paramref name="data"/> (0 for none).</param>
    /// <param name="data">The bytes that follow.</param>
    /// <returns>The CRC-32 of the earlier data followed by <paramref name="data"/>.</returns>
    public static uint Append(uint crc, ReadOnlySpan<byte> data)
    {
        uint c = ~crc;
        foreach (byte b in data)
        {
            c = _table[(byte)(c ^ b)] ^ (c >> 8);
        }

        return ~c;
    }

    private static uint[] CreateTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < table.Length; n++)
        {
            uint c = n;
            for (int bit = 0; bit < 8; bit++)
            {
                c = (c & 1) != 0 ? ReflectedPolynomial ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}
