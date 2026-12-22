using System.Linq;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class InputMessageTextTests
{
    // U+1F600 as UTF-16: high surrogate D83D, low surrogate DE00.
    private const string Pair = "\U0001F600";

    // Written by hand from the rule: at most 256 characters, then "...", with control characters and lone surrogates as
    // \uXXXX in upper-case hex.
    public static TheoryData<string, string> Cases => new()
    {
        { "", "" },
        { "key:Space é", "key:Space é" },

        // At the limit and one past it. Escapes don't count toward it.
        { new string('a', 256), new string('a', 256) },
        { new string('a', 257), new string('a', 256) + "..." },
        { new string('\n', 257), string.Concat(Enumerable.Repeat("\\u000A", 256)) + "..." },

        // Control characters: C0, DEL and C1.
        { "a\nb\r\0", "a\\u000Ab\\u000D\\u0000" },
        { "\u001F\u007F\u0085", "\\u001F\\u007F\\u0085" },

        // Lone surrogates at the start, in the middle and at the end; swapped halves are two of them.
        { "\uD800a", "\\uD800a" },
        { "a\uDFFFb", "a\\uDFFFb" },
        { "a\uDBFF", "a\\uDBFF" },
        { "\uDE00\uD83D", "\\uDE00\\uD83D" },

        // A pair stays whole, up to the limit; one that the cut splits leaves its high half lone.
        { Pair + "a" + Pair, Pair + "a" + Pair },
        { new string('a', 254) + Pair + "b", new string('a', 254) + Pair + "..." },
        { new string('a', 255) + Pair, new string('a', 255) + "\\uD83D..." },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Quote_Cases(string text, string expected)
    {
        Assert.Equal(expected, InputMessageText.Quote(text));
    }
}
