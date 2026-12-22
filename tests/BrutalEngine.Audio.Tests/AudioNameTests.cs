using System.Text;
using BrutalEngine.Audio.Internal;
using Xunit;

namespace BrutalEngine.Audio.Tests;

public sealed class AudioNameTests
{
    // [a-z0-9._-]{1,64}: each row is a text and how often it is repeated.
    [Theory]
    [InlineData("a", 1, true)]
    [InlineData("a", 64, true)]
    [InlineData("a", 65, false)]
    [InlineData("a", 0, false)]
    [InlineData("z", 1, true)]
    [InlineData("0", 1, true)]
    [InlineData("9", 1, true)]
    [InlineData(".", 1, true)]
    [InlineData("_", 1, true)]
    [InlineData("-", 1, true)]
    [InlineData("game.bit_crush-2", 1, true)]
    [InlineData("A", 1, false)]
    [InlineData("aZ", 1, false)]
    [InlineData("Za", 1, false)]
    [InlineData("a b", 1, false)]
    [InlineData("a/b", 1, false)]
    [InlineData("a\n", 1, false)]
    [InlineData("\u00E9", 1, false)] // é, a lower-case letter outside ASCII
    [InlineData("\u0663", 1, false)] // the Arabic-Indic digit three
    [InlineData("`", 1, false)] // the neighbours of a-z and 0-9 ('/' is above)
    [InlineData("{", 1, false)]
    [InlineData(":", 1, false)]
    public void IsValid_FollowsTheGrammar(string text, int count, bool valid)
    {
        string name = new StringBuilder().Insert(0, text, count).ToString();

        Assert.Equal(valid, AudioName.IsValid(name));
    }
}
