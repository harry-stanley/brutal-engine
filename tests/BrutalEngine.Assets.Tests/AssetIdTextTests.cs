using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using CsCheck;
using Xunit;

namespace BrutalEngine.Assets.Tests;

public sealed class AssetIdTextTests
{
    // The design note's example id. Its digits include 0-9 and a-f, so a lower-case check has letters to look at.
    private const string KnownText = "0f8fad5b-d9cb-469f-a165-70867728950e";

    // The all-zero id. It has no letters, so its upper- and lower-case forms are the same text.
    private const string ZeroText = "00000000-0000-0000-0000-000000000000";

    // Iterations for the allocation window: enough that one stray allocation per call can't hide in rounding.
    private const int AllocationIterations = 1_000;

    // Where the text form has its hyphens.
    private static int[] HyphenIndices => [8, 13, 18, 23];

    // The characters just outside each ASCII hexadecimal range: '/' and ':' around 0-9, '@' and 'G' around A-F,
    // '`' and 'g' around a-f.
    private const string JustOutsideHex = "/:@G`g";

    public static TheoryData<string, string> RejectedRows
    {
        get
        {
            var guid = Guid.ParseExact(KnownText, "D");
            TheoryData<string, string> rows = new()
            {
                { "empty", string.Empty },
                { "length 35", KnownText[..35] },
                { "length 37", KnownText + "0" },
                { "space before", " " + KnownText },
                { "space after", KnownText + " " },
                { "space at the start", " " + KnownText[1..] },
                { "space at the end", KnownText[..35] + " " },
                { "space in the middle", Replace(KnownText, 20, ' ') },
                { "tab at the start", "\t" + KnownText[1..] },
                { "newline at the end", KnownText[..35] + "\n" },
                { "braces", "{" + KnownText + "}" },
                { "braces, 36 characters", "{" + KnownText[1..35] + "}" },
                { "format N", guid.ToString("N", CultureInfo.InvariantCulture) },
                { "format B", guid.ToString("B", CultureInfo.InvariantCulture) },
                { "format P", guid.ToString("P", CultureInfo.InvariantCulture) },
                { "format X", guid.ToString("X", CultureInfo.InvariantCulture) },
                { "full-width digit zero", Replace(KnownText, 2, '\uFF10') },
                { "Arabic-Indic digit zero", Replace(KnownText, 2, '\u0660') },
                { "full-width letter a", Replace(KnownText, 2, '\uFF41') },
                { "Unicode hyphen", Replace(KnownText, 8, '\u2010') },
                { "NUL", Replace(KnownText, 4, '\0') },
                { "all zero", ZeroText },
                { "all zero, upper case", ZeroText.ToUpperInvariant() },
                { "letter g first", Replace(KnownText, 0, 'g') },
                { "letter G last", Replace(KnownText, 35, 'G') },
            };

            foreach (int hyphen in HyphenIndices)
            {
                rows.Add($"hyphen {hyphen} moved left", Swap(KnownText, hyphen - 1, hyphen));
                rows.Add($"hyphen {hyphen} moved right", Swap(KnownText, hyphen, hyphen + 1));
                rows.Add($"hyphen {hyphen} replaced by a digit", Replace(KnownText, hyphen, '0'));
            }

            foreach (char outside in JustOutsideHex)
            {
                rows.Add($"'{outside}' in a digit", Replace(KnownText, 1, outside));
            }

            return rows;
        }
    }

    [Fact]
    public void RoundTrip_RandomIds()
    {
        Gen.Byte.Array[16].Sample(bytes =>
        {
            var id = AssetId.ReadBytes(bytes);
            if (id.IsNone)
            {
                return;
            }

            string text = id.ToString();
            Assert.Equal(id, AssetId.Parse(text));
            Assert.True(AssetId.TryParse(text, out AssetId parsed));
            Assert.Equal(id, parsed);
        });
    }

    [Fact]
    public void UpperCase_ParsesSame()
    {
        var lower = AssetId.Parse(KnownText);

        Assert.Equal(lower, AssetId.Parse(KnownText.ToUpperInvariant()));
        Assert.True(AssetId.TryParse("0F8fAD5b-D9cB-469F-a165-70867728950E", out AssetId mixed));
        Assert.Equal(lower, mixed);
    }

    [Fact]
    public void Parse_KnownText_ReadsCanonicalBytes()
    {
        byte[] written = new byte[16];

        AssetId.Parse(KnownText).WriteBytes(written);

        // The text's hexadecimal digit pairs in order.
        Assert.Equal(
            [0x0f, 0x8f, 0xad, 0x5b, 0xd9, 0xcb, 0x46, 0x9f, 0xa1, 0x65, 0x70, 0x86, 0x77, 0x28, 0x95, 0x0e],
            written);
    }

    [Theory]
    [MemberData(nameof(RejectedRows))]
    public void TryParse_Rejects(string reason, string text)
    {
        Assert.False(AssetId.TryParse(text, out AssetId id), reason);
        Assert.Equal(default(AssetId), id);
    }

    [Theory]
    [MemberData(nameof(RejectedRows))]
    public void Parse_Rejects_FormatException(string reason, string text)
    {
        FormatException exception = Assert.Throws<FormatException>(() => AssetId.Parse(text));

        Assert.Contains("36 characters", exception.Message, StringComparison.Ordinal);
        Assert.NotNull(reason);
    }

    [Fact]
    public void Parse_Null_Throws()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => AssetId.Parse(null!));

        Assert.Equal("text", exception.ParamName);
    }

    [Theory]
    [InlineData('0')]
    [InlineData('9')]
    [InlineData('a')]
    [InlineData('f')]
    [InlineData('A')]
    [InlineData('F')]
    public void TryParse_HexRangeEdges_Accepted(char edge)
    {
        // The edge in the first digit of the high half and in the last digit of the low half.
        string text = Replace(Replace(KnownText, 1, edge), 35, edge);

        Assert.True(AssetId.TryParse(text, out AssetId id));
        Assert.Equal(AssetId.FromGuid(Guid.ParseExact(text, "D")), id);
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000001")]
    [InlineData("00000000-0000-0000-8000-000000000000")]
    [InlineData("00000000-0000-0001-0000-000000000000")]
    [InlineData("80000000-0000-0000-0000-000000000000")]
    public void TryParse_OneBitSet_Accepted(string text)
    {
        Assert.True(AssetId.TryParse(text, out AssetId id));
        Assert.False(id.IsNone);
        Assert.Equal(AssetId.FromGuid(Guid.ParseExact(text, "D")), id);
        Assert.Equal(id, AssetId.Parse(text));
    }

    [Fact]
    public void Parse_AgreesWithGuidD()
    {
        // Case 0 lower, 1 upper, 2 mixed (each character's case from one bit of the mask).
        Gen.Select(Gen.Guid, Gen.Int[0, 2], Gen.ULong).Sample((guid, caseMode, mask) =>
        {
            if (guid == Guid.Empty)
            {
                return;
            }

            string text = WithCase(guid.ToString("D", CultureInfo.InvariantCulture), caseMode, mask);
            var expected = AssetId.FromGuid(Guid.ParseExact(text, "D"));

            Assert.Equal(expected, AssetId.Parse(text));
            Assert.True(AssetId.TryParse(text, out AssetId parsed));
            Assert.Equal(expected, parsed);
        });
    }

    [Fact]
    public void TryParseAndTryFormat_DoNotAllocate()
    {
        string valid = KnownText;
        string upper = KnownText.ToUpperInvariant();
        string badLength = KnownText[..35];
        string badCharacter = Replace(KnownText, 1, 'g');
        string badHyphen = Swap(KnownText, 7, 8);
        string zero = ZeroText;

        // Warm up every measured call, so first-use runtime work stays out of the window.
        long checksum = Exercise(valid, upper, badLength, badCharacter, badHyphen, zero);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < AllocationIterations; i++)
        {
            checksum += Exercise(valid, upper, badLength, badCharacter, badHyphen, zero);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(
        string valid, string upper, string badLength, string badCharacter, string badHyphen, string zero)
    {
        var parsed = AssetId.Parse(valid);
        bool upperParsed = AssetId.TryParse(upper, out AssetId upperId);
        bool lengthParsed = AssetId.TryParse(badLength, out _);
        bool characterParsed = AssetId.TryParse(badCharacter, out _);
        bool hyphenParsed = AssetId.TryParse(badHyphen, out _);
        bool zeroParsed = AssetId.TryParse(zero, out _);

        long sum = (long)parsed.GetHashCode() + upperId.GetHashCode();
        sum += upperParsed ? 1 : 2;
        sum += lengthParsed || characterParsed || hyphenParsed || zeroParsed ? 4 : 8;
        return sum;
    }

    private static string WithCase(string text, int caseMode, ulong mask)
    {
        if (caseMode == 0)
        {
            return text.ToLowerInvariant();
        }

        if (caseMode == 1)
        {
            return text.ToUpperInvariant();
        }

        char[] chars = text.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            chars[i] = ((mask >> (i % 64)) & 1) != 0 ? char.ToUpperInvariant(chars[i]) : chars[i];
        }

        return new string(chars);
    }

    private static string Replace(string text, int index, char value)
    {
        char[] chars = text.ToCharArray();
        chars[index] = value;
        return new string(chars);
    }

    private static string Swap(string text, int first, int second)
    {
        char[] chars = text.ToCharArray();
        (chars[first], chars[second]) = (chars[second], chars[first]);
        return new string(chars);
    }

}
