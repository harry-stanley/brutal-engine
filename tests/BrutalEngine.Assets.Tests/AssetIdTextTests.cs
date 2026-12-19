using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using CsCheck;
using Xunit;

namespace BrutalEngine.Assets.Tests;

public sealed class AssetIdTextTests
{
    // The design note's example id. Its digits include 0-9 and a-f, so a lower-case check has letters to look at.
    private const string KnownText = "0f8fad5b-d9cb-469f-a165-70867728950e";

    // The all-zero id. It has no letters, so its upper- and lower-case forms are the same text.
    private const string ZeroText = "00000000-0000-0000-0000-000000000000";

    private const int TextLength = 36;

    // Iterations for the allocation window: enough that one stray allocation per call can't hide in rounding.
    private const int AllocationIterations = 1_000;

    // Where the text form has its hyphens.
    private static int[] HyphenIndices => [8, 13, 18, 23];

    // The characters just outside each ASCII hexadecimal range: '/' and ':' around 0-9, '@' and 'G' around A-F,
    // '`' and 'g' around a-f.
    private const string JustOutsideHex = "/:@G`g";

    // Formats other than null, empty and "D": other Guid formats, the lower-case "d" (the format is matched exactly),
    // and "D" with something around it.
    private static string[] RejectedFormats => ["N", "d", "X", "B", "DD", " D", "D "];

    /// <summary>The text writers under test, so each format rule runs through all three.</summary>
    public enum Writer
    {
        /// <summary><see cref="AssetId.ToString(string?, IFormatProvider?)"/>.</summary>
        ToStringWithFormat,

        /// <summary>The UTF-16 <c>TryFormat</c>.</summary>
        TryFormatChars,

        /// <summary>The UTF-8 <c>TryFormat</c>.</summary>
        TryFormatBytes,
    }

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

    public static TheoryData<Writer, string?> AcceptedFormatRows
    {
        get
        {
            TheoryData<Writer, string?> rows = [];
            foreach (Writer writer in Enum.GetValues<Writer>())
            {
                rows.Add(writer, null);
                rows.Add(writer, string.Empty);
                rows.Add(writer, "D");
            }

            return rows;
        }
    }

    public static TheoryData<Writer, string> RejectedFormatRows
    {
        get
        {
            TheoryData<Writer, string> rows = [];
            foreach (Writer writer in Enum.GetValues<Writer>())
            {
                foreach (string format in RejectedFormats)
                {
                    rows.Add(writer, format);
                }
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

            char[] written = new char[TextLength];
            Assert.True(id.TryFormat(written, out int charsWritten, "D", provider: null));
            Assert.Equal(TextLength, charsWritten);
            Assert.True(AssetId.TryParse(written, out AssetId reparsed));
            Assert.Equal(id, reparsed);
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

    [Theory]
    [MemberData(nameof(AcceptedFormatRows))]
    public void Format_Accepted(Writer writer, string? format)
    {
        // Parsed from upper case, so lower-case output is the writer's doing.
        var id = AssetId.Parse(KnownText.ToUpperInvariant());

        Assert.Equal(KnownText, Write(id, writer, format, new UnusedProvider()));
    }

    [Theory]
    [MemberData(nameof(RejectedFormatRows))]
    public void Format_Rejected(Writer writer, string format)
    {
        var id = AssetId.Parse(KnownText);

        FormatException exception = Assert.Throws<FormatException>(() => Write(id, writer, format, provider: null));

        Assert.Contains($"\"{format}\"", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TryFormat_InvalidFormatAndShortDestination_ThrowsFormatException()
    {
        var id = AssetId.Parse(KnownText);

        _ = Assert.Throws<FormatException>(() => id.TryFormat(new char[1], out _, "N", provider: null));
        _ = Assert.Throws<FormatException>(() => id.TryFormat(new byte[1], out _, "N", provider: null));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(35, false)]
    [InlineData(36, false)]
    [InlineData(37, false)]
    [InlineData(64, false)]
    [InlineData(0, true)]
    [InlineData(35, true)]
    [InlineData(36, true)]
    [InlineData(37, true)]
    [InlineData(64, true)]
    public void TryFormat_DestinationLengths(int length, bool utf8)
    {
        var id = AssetId.Parse(KnownText);
        bool fits = length >= TextLength;

        if (utf8)
        {
            const byte sentinel = 0xAA;
            byte[] destination = new byte[length];
            Array.Fill(destination, sentinel);

            bool written = id.TryFormat(destination, out int bytesWritten, "D", provider: null);

            Assert.Equal(fits, written);
            Assert.Equal(fits ? TextLength : 0, bytesWritten);
            int expectedPrefix = fits ? TextLength : 0;
            Assert.Equal(Encoding.ASCII.GetBytes(KnownText)[..expectedPrefix], destination[..expectedPrefix]);
            Assert.All(destination[expectedPrefix..], b => Assert.Equal(sentinel, b));
        }
        else
        {
            const char sentinel = '*';
            char[] destination = new char[length];
            Array.Fill(destination, sentinel);

            bool written = id.TryFormat(destination, out int charsWritten, "D", provider: null);

            Assert.Equal(fits, written);
            Assert.Equal(fits ? TextLength : 0, charsWritten);
            int expectedPrefix = fits ? TextLength : 0;
            Assert.Equal(KnownText[..expectedPrefix], new string(destination, 0, expectedPrefix));
            Assert.All(destination[expectedPrefix..], c => Assert.Equal(sentinel, c));
        }
    }

    [Fact]
    public void TryFormat_RandomIds_MatchGuidD()
    {
        Gen.Guid.Sample(guid =>
        {
            var id = AssetId.FromGuid(guid);
            string expected = guid.ToString("D", CultureInfo.InvariantCulture);

            Assert.Equal(expected, Write(id, Writer.ToStringWithFormat, "D", provider: null));
            Assert.Equal(expected, Write(id, Writer.TryFormatChars, "D", provider: null));
            Assert.Equal(expected, Write(id, Writer.TryFormatBytes, "D", provider: null));
        });
    }

    [Fact]
    public void Interpolation_WritesTextForm()
    {
        var id = AssetId.Parse(KnownText);
        byte[] utf8 = new byte[64];

        Assert.Equal($"<{KnownText}>", $"<{id}>");
        Assert.Equal(KnownText, $"{id:D}");
        _ = Assert.Throws<FormatException>(() => $"{id:N}");
        Assert.True(Utf8.TryWrite(utf8, $"<{id}>", out int bytesWritten));
        Assert.Equal(Encoding.ASCII.GetBytes($"<{KnownText}>"), utf8[..bytesWritten]);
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
        char[] chars = new char[TextLength];
        byte[] bytes = new byte[TextLength];

        // Warm up every measured call, so first-use runtime work stays out of the window.
        long checksum = Exercise(valid, upper, badLength, badCharacter, badHyphen, zero, chars, bytes);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < AllocationIterations; i++)
        {
            checksum += Exercise(valid, upper, badLength, badCharacter, badHyphen, zero, chars, bytes);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(
        string valid, string upper, string badLength, string badCharacter, string badHyphen, string zero, char[] chars, byte[] bytes)
    {
        var parsed = AssetId.Parse(valid);
        bool upperParsed = AssetId.TryParse(upper, out AssetId upperId);
        bool lengthParsed = AssetId.TryParse(badLength, out _);
        bool characterParsed = AssetId.TryParse(badCharacter, out _);
        bool hyphenParsed = AssetId.TryParse(badHyphen, out _);
        bool zeroParsed = AssetId.TryParse(zero, out _);
        bool charsFormatted = parsed.TryFormat(chars, out int charsWritten, "D", provider: null);
        bool emptyFormatted = upperId.TryFormat(chars, out int emptyWritten, default, provider: null);
        bool bytesFormatted = parsed.TryFormat(bytes, out int bytesWritten, "D", provider: null);
        bool shortChars = parsed.TryFormat(chars.AsSpan(0, TextLength - 1), out int shortCharsWritten, "D", provider: null);
        bool shortBytes = parsed.TryFormat(bytes.AsSpan(0, TextLength - 1), out int shortBytesWritten, "D", provider: null);

        long sum = parsed.GetHashCode() + chars[35] + bytes[0];
        sum += upperParsed ? 1 : 2;
        sum += lengthParsed || characterParsed || hyphenParsed || zeroParsed ? 4 : 8;
        sum += charsFormatted && emptyFormatted && bytesFormatted ? 16 : 32;
        sum += shortChars || shortBytes ? 64 : 128;
        sum += charsWritten + emptyWritten + bytesWritten + shortCharsWritten + shortBytesWritten;
        return sum;
    }

    private static string Write(AssetId id, Writer writer, string? format, IFormatProvider? provider) => writer switch
    {
        Writer.ToStringWithFormat => id.ToString(format, provider),
        Writer.TryFormatChars => WriteChars(id, format, provider),
        Writer.TryFormatBytes => WriteUtf8(id, format, provider),
        _ => throw new ArgumentOutOfRangeException(nameof(writer), writer, "Unknown writer."),
    };

    private static string WriteChars(AssetId id, string? format, IFormatProvider? provider)
    {
        char[] destination = new char[TextLength];
        Assert.True(id.TryFormat(destination, out int charsWritten, format, provider));
        return new string(destination, 0, charsWritten);
    }

    private static string WriteUtf8(AssetId id, string? format, IFormatProvider? provider)
    {
        byte[] destination = new byte[TextLength];
        Assert.True(id.TryFormat(destination, out int bytesWritten, format, provider));
        return Encoding.UTF8.GetString(destination, 0, bytesWritten);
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

    // A provider that fails the test if a writer consults it: the format members ignore the provider.
    private sealed class UnusedProvider : IFormatProvider
    {
        public object? GetFormat(Type? formatType) =>
            throw new InvalidOperationException($"The provider was asked for {formatType}.");
    }
}
