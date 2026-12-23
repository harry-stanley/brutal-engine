using System;
using System.Linq;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed class TextInputTests
{
    private static readonly WindowId _window = new(1);

    private static readonly InputMap _map = Parse("game: jump key:Space | chat text: send key:Return | hud: ^mark key:M");

    // A stack, then calls, each followed by the text after it. A frame is its events: text=ab is text of the input window,
    // other=ab of another one, none=ab of no window, and lost and gained are about the window's focus.
    public static TheoryData<string, string[]> Calls => new()
    {
        { "game chat", ["", "", "text=ab text=\u00E9 text=c", "ab\u00E9c", "", "", "text=\u20AC\U0001F600", "\u20AC\U0001F600", "step", "\u20AC\U0001F600"] },

        // Only for the context on top, as it is when the frame starts. A pop leaves the text of the frame.
        { "game", ["text=ab", "", "push chat", "", "text=cd", "cd", "pop chat", "cd", "text=ef", "", "push chat", ""] },
        { "game chat hud", ["text=ab", "", "pop hud", "", "text=cd", "cd", "push hud", "cd", "text=ef", ""] },
        { "", ["text=ab", ""] },

        // From the input window while it has the focus.
        { "chat", ["text=a other=b none=c", "ac"] },
        { "chat", ["text=a lost text=b none=c gained text=d", "ad", "lost", "", "text=e", "", "skip", "", "text=f", "f"] },

        // A new start, calls that are refused, and a skipped batch, which counts from the next frame on.
        { "chat", ["text=a", "a", "rebase", "", "text=b", "b"] },
        { "chat", ["text=a", "a", "setmap", "", "text=b", "b"] },
        { "chat", ["text=a", "a", "refused", "a", "refusedmap", "a", "skip", "a"] },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public void Text_OnlyForATextContext(string stack, string[] callsAndTexts)
    {
        InputService service = Create(stack);
        Assert.Equal("", Text(service));

        for (int i = 0; i < callsAndTexts.Length; i += 2)
        {
            Call(service, callsAndTexts[i]);
            Assert.Equal((i, callsAndTexts[i + 1]), (i, Text(service)));
        }

        Assert.Equal(0, service.TruncatedTextCount);
    }

    [Fact]
    public void WantsTextInput_FollowsTheTop()
    {
        InputService service = Create("game");
        Assert.False(service.WantsTextInput);

        (string Call, bool Expected)[] calls =
            [("push chat", true), ("", true), ("push hud", false), ("pop hud", true), ("pop chat", false), ("pop game", false), ("push chat", true)];
        foreach ((string call, bool expected) in calls)
        {
            Call(service, call);
            Assert.Equal((call, expected), (call, service.WantsTextInput));
        }

        // The place of the context in the map changes, and then what it is.
        service.SetMap(Parse("chat text: send key:Return | game: jump key:Space"));
        Assert.True(service.WantsTextInput);
        service.SetMap(Parse("game text: jump key:Space | chat: send key:Return"));
        Assert.False(service.WantsTextInput);
        Assert.True(Create("game chat").WantsTextInput);
    }

    // 1,024 bytes fit. The first event is a run of x, one byte each, and the others follow with | between them.
    [Theory]
    [InlineData(1024, "", "", 0)]
    [InlineData(1024, "a", "", 1)]
    [InlineData(1030, "a", "", 1)]
    [InlineData(1023, "a", "a", 0)]
    [InlineData(1020, "\U0001F600", "\U0001F600", 0)]
    [InlineData(1021, "\U0001F600", "", 1)]
    [InlineData(1022, "\U0001F600", "", 1)]
    [InlineData(1023, "\U0001F600", "", 1)]
    [InlineData(1022, "\u20AC", "", 1)]
    [InlineData(1023, "\u00E9", "", 1)]
    [InlineData(1021, "a\u00E9b", "a\u00E9", 1)]
    [InlineData(1022, "a\u00E9", "a", 1)]
    [InlineData(1021, "\U0001F600|a", "", 1)]
    [InlineData(1020, "ab|\u20AC|\U0001F600|c", "ab", 1)]
    public void Capacity_CutsAtACharacter(int run, string others, string expected, int cut)
    {
        InputService service = Create("chat", capacity: 1024);
        InputBatch batch = new InputBatch().In(_window).Text(new string('x', run));
        batch = others.Split('|').Aggregate(batch, (batch, text) => batch.Text(text));

        service.BeginFrame(batch.Events, TimeSpan.Zero);
        Assert.Equal((new string('x', Math.Min(run, 1024)) + expected, cut), (Text(service), service.TruncatedTextCount));

        // The next frame starts empty, and a frame that cuts again counts again.
        Call(service, "text=ab");
        Assert.Equal(("ab", cut), (Text(service), service.TruncatedTextCount));
        service.BeginFrame(batch.Events, TimeSpan.Zero);
        Assert.Equal(2 * cut, service.TruncatedTextCount);
        Call(service, "rebase");
        Assert.Equal(("", 2 * cut), (Text(service), service.TruncatedTextCount));
    }

    // Text that is cut, for a context that is pushed and popped, and text that nobody wants.
    [Fact]
    public void TextFrames_DoNotAllocate()
    {
        InputService service = Create("game", capacity: 1024);
        InputContextId chat = service.GetContext("chat");
        InputBatch batch = new InputBatch().In(_window).Text(new string('x', 700)).Text(new string('\u00E9', 350)).Text("z");
        _ = Exercise(4);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long sum = Exercise(1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);

        // 1,024 bytes and one wish for text in a round, and a count of the 1,004 frames that were cut.
        Assert.Equal((1000 * (1024 + 1), 1004), (sum, service.TruncatedTextCount));

        long Exercise(int rounds)
        {
            long sum = 0;
            for (int i = 0; i < rounds; i++)
            {
                service.PushContext(chat);
                service.BeginFrame(batch.Events, TimeSpan.Zero);
                sum += service.Text.Length + (service.WantsTextInput ? 1 : 0);
                service.PopContext(chat);
                service.BeginFrame(batch.Events, TimeSpan.Zero);
                sum += service.Text.Length + (service.WantsTextInput ? 1 : 0);
            }

            return sum;
        }
    }

    private static InputService Create(string stack, int capacity = 2048) => new(new()
    {
        Map = _map,
        Window = _window,
        InitialContexts = stack.Split(' ', StringSplitOptions.RemoveEmptyEntries),
        TextCapacityBytes = capacity,
    });

    private static string Text(InputService service) => System.Text.Encoding.UTF8.GetString(service.Text);

    private static void Call(InputService service, string call)
    {
        switch (call.Split(' '))
        {
            case ["push", string name]:
                service.PushContext(service.GetContext(name));
                break;
            case ["pop", string name]:
                service.PopContext(service.GetContext(name));
                break;
            case ["step"]:
                service.BeginFixedStep();
                break;
            case ["rebase"]:
                service.Rebase();
                break;
            case ["setmap"]:
                service.SetMap(_map);
                break;
            case ["skip"]:
                service.MarkBatchesSkipped();
                break;
            case ["refusedmap"]:
                // It has "jump" as an axis, and the service knows it as a button.
                _ = Assert.Throws<InvalidOperationException>(() => service.SetMap(Parse("chat text: jump mouse-wheel:Y")));
                break;
            case ["refused"]:
                _ = Assert.Throws<ArgumentOutOfRangeException>(() => service.BeginFrame(default, TimeSpan.MinValue));
                break;
            default:
                service.BeginFrame(Frame(call).Events, TimeSpan.Zero);
                break;
        }
    }

    private static InputBatch Frame(string events)
    {
        InputBatch batch = new();
        foreach (string[] parts in events.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(word => word.Split('=')))
        {
            _ = parts[0] switch
            {
                "lost" => batch.In(_window).Add(PlatformEventKind.WindowFocusLost),
                "gained" => batch.In(_window).Add(PlatformEventKind.WindowFocusGained),
                "other" => batch.In(new(2)).Text(parts[1]),
                "none" => batch.In(default).Text(parts[1]),
                _ => batch.In(_window).Text(parts[1]),
            };
        }

        return batch;
    }
}
