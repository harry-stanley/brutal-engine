using System.Text;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Input;

public sealed class TextInputTests
{
    // Each event's text and the scalars ImGui must queue, written out by hand: U+0061 (1 byte in UTF-8), U+00E9 (2),
    // U+20AC (3), U+1F600 (4).
    public static TheoryData<string[], uint[]> Texts => new()
    {
        { ["a"], [0x61] },
        { ["\u00E9"], [0xE9] },
        { ["\u20AC"], [0x20AC] },
        { ["\U0001F600"], [0x1F600] },
        { ["a\u00E9\u20AC\U0001F600z"], [0x61, 0xE9, 0x20AC, 0x1F600, 0x7A] },
        { ["\U0001F600a", "\u20AC\u00E9"], [0x1F600, 0x61, 0x20AC, 0xE9] },
    };

    [Theory]
    [MemberData(nameof(Texts))]
    public void TextInput_FeedsEachScalarInOrder(string[] texts, uint[] expected)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        foreach (string text in texts)
        {
            fixture.Platform.EnqueueText(fixture.FakeWindow.Id, 1, Encoding.UTF8.GetBytes(text));
        }

        fixture.Frame(overlay);

        Assert.Equal(expected, QueuedCharacters(overlay));
    }

    internal static uint[] QueuedCharacters(Overlay overlay) => OverlayFixture.ReadIO(overlay, io => io.InputQueueCharacters.Span.ToArray());
}
