using System;
using Xunit;

namespace BrutalEngine.Assets.Tests.Packs;

public sealed class ReferencePackWriterTests
{
    [Fact]
    public void Header_WorkedExampleFields_MatchesNoteBytes()
    {
        // The header of the design note's worked example (docs/design/assets.md, section 6, "A worked example"),
        // bytes 0000-003f of its dump.
        byte[] expected = Convert.FromHexString(
            "894245504B0D0A1A0100000000000000" +
            "05010000000000000200000001000000" +
            "14000000638C66B7F000000000000000" +
            "000000000000000000000000D7753464");

        byte[] header = ReferencePackWriter.Header(new PackHeaderFields
        {
            FileLength = 261,
            EntryCount = 2,
            DependencyCount = 1,
            PathTableLength = 20,
            TocCrc32 = 0xB766_8C63,
            DataStart = 240,
        });

        Assert.Equal(expected, header);
    }
}
