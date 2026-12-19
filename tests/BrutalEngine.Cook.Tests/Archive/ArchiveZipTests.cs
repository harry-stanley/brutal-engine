using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using BrutalEngine.Cook.Archive;
using Xunit;

namespace BrutalEngine.Cook.Tests.Archive;

public sealed class ArchiveZipTests
{
    [Theory]
    [InlineData(4)]
    [InlineData(65536)]
    public void SetUnixVersionMadeBy_FatPlatform_BecomesUnixOnly(int count)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (int i = 0; i < count; i++)
            {
                zip.CreateEntry($"e{i}");
            }
        }

        byte[] expected = stream.ToArray();
        List<int> headers = ArchiveReader.CentralHeaderOffsets(expected);
        Assert.Equal(count, headers.Count);

        // Past 65534 entries the end record's count saturates at 65535, and the Zip64 end record holds the real one.
        Assert.Equal(count > 65534, expected.AsSpan(expected.Length - 42).StartsWith("PK\u0006\u0007"u8));
        foreach (int offset in headers)
        {
            expected[offset + 5] = 3;
            stream.GetBuffer()[offset + 5] = 0;
        }

        ArchiveZipWriter.SetUnixVersionMadeBy(stream);

        Assert.True(expected.AsSpan().SequenceEqual(stream.ToArray()));
    }
}
