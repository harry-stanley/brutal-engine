using System;
using System.Collections.Generic;

namespace BrutalEngine.Cook.Tests.Archive;

/// <summary>Reads archives' raw header fields.</summary>
internal static class ArchiveReader
{
    /// <summary>The offset of every central directory header signature in a zip whose data can't hold one.</summary>
    public static List<int> CentralHeaderOffsets(byte[] zip)
    {
        var offsets = new List<int>();
        for (int i = zip.AsSpan().IndexOf("PK\u0001\u0002"u8); i >= 0;)
        {
            offsets.Add(i);
            int next = zip.AsSpan(i + 4).IndexOf("PK\u0001\u0002"u8);
            i = next < 0 ? -1 : i + 4 + next;
        }

        return offsets;
    }
}
