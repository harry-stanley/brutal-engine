using System;

namespace BrutalEngine.Assets.Packs;

/// <summary>
/// The CRC-32 that packs carry: the zlib and PNG polynomial (reflected <c>0xEDB88320</c>, initial value and final XOR
/// <c>0xFFFFFFFF</c>), so <c>"123456789"</c> gives <c>0xCBF43926</c>. <c>System.IO.Hashing</c> isn't part of the
/// shared framework, so Assets keeps its own table-driven copy.
/// </summary>
/// <remarks>Stateless and thread-safe.</remarks>
internal static class Crc32
{
    private const uint ReflectedPolynomial = 0xEDB8_8320;

    // Never written after it is built, so a reload can't observe stale state.
    private static readonly uint[] _table = CreateTable();

    /// <summary>Computes the CRC-32 of <paramref name="data"/>.</summary>
    /// <param name="data">The bytes to check.</param>
    /// <returns>The CRC-32; 0 for empty data.</returns>
    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFF;
        foreach (byte b in data)
        {
            crc = _table[(byte)(crc ^ b)] ^ (crc >> 8);
        }

        return ~crc;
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
