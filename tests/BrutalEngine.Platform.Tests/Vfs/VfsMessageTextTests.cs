using System;
using System.Text;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Platform.Tests.Vfs;

public sealed class VfsMessageTextTests
{
    // U+1F600 as UTF-16: high surrogate D83D, low surrogate DE00.
    private const string Pair = "\U0001F600";

    // Expected values are written by hand from the rule: at most 256 characters, then "...", with control characters
    // and lone surrogates escaped as \uXXXX (upper-case hex), and a pair split by the cut leaving its high half lone.
    public static TheoryData<string, string> Cases() => new()
    {
        // Empty and plain text under the limit come back unchanged.
        { "", "" },
        { "res://a", "res://a" },
        { new string('A', 255), new string('A', 255) },

        // Exactly at the limit: unchanged, no "...".
        { new string('A', 256), new string('A', 256) },

        // One over: cut to 256 characters, then "...".
        { new string('A', 257), new string('A', 256) + "..." },
        { new string('A', 300), new string('A', 256) + "..." },

        // Control characters: C0, DEL and C1, each escaped.
        { "a\nb", "a\\u000Ab" },
        { "\u0000", "\\u0000" },
        { "a\u001Fb\u007Fc\u0085", "a\\u001Fb\\u007Fc\\u0085" },

        // A lone high surrogate at the start, in the middle and at the end.
        { "\uD800res", "\\uD800res" },
        { "re\uDBFFs", "re\\uDBFFs" },
        { "res\uD83D", "res\\uD83D" },

        // A lone low surrogate at the start, in the middle and at the end.
        { "\uDC00res", "\\uDC00res" },
        { "re\uDFFFs", "re\\uDFFFs" },
        { "res\uDE00", "res\\uDE00" },

        // Swapped halves are two lone surrogates.
        { "a\uDE00\uD83Db", "a\\uDE00\\uD83Db" },

        // A valid pair, at the start, in the middle and at the end, is kept as it is.
        { Pair + "a", Pair + "a" },
        { "re" + Pair + "s", "re" + Pair + "s" },
        { "res" + Pair, "res" + Pair },

        // A valid pair across the cut: characters 255 and 256 are its halves, so the kept 256 characters end in a lone
        // high surrogate, which is escaped, and the low half is dropped with the rest.
        { new string('A', 255) + Pair, new string('A', 255) + "\\uD83D..." },

        // Escapes don't count toward the limit: 256 control characters are all kept and escaped, the 257th is cut.
        { new string('\u0001', 257), Repeat("\\u0001", 256) + "..." },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Quote_Cases(string text, string expected)
    {
        Assert.Equal(expected, VfsMessageText.Quote(text));
    }

    [Fact]
    public void Quote_SurrogatePairAtLimit_IsNotSplit()
    {
        // Characters 254 and 255 are the halves of U+1F600, the last two the limit keeps. The pair stays whole and
        // unescaped, whether the text ends there or goes on past the cut.
        string atLimit = new string('A', 254) + Pair;
        string pastLimit = atLimit + "B";

        Assert.Equal(256, atLimit.Length);
        Assert.Equal(atLimit, VfsMessageText.Quote(atLimit));
        Assert.Equal(atLimit + "...", VfsMessageText.Quote(pastLimit));
    }

    [Fact]
    public void MaxQuotedChars_Is256()
    {
        Assert.Equal(256, VfsMessageText.MaxQuotedChars);
    }

    [Fact]
    public void Quote_Null_Throws()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => VfsMessageText.Quote(null!));

        Assert.Equal("text", exception.ParamName);
    }

    private static string Repeat(string text, int count) => new StringBuilder().Insert(0, text, count).ToString();
}
