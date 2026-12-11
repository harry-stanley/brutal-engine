using System;
using Xunit;

namespace HelloWindow.Tests;

/// <summary>The sample's own options: what it takes out of the command line, and what it leaves for the engine.</summary>
public sealed class SampleOptionsTests
{
    // Arguments, then the expected error text (null: accepted), --exercise-resize, --require-driver and the engine's share.
    public static TheoryData<string[], string?, bool, string?, string[]> Cases => new()
    {
        { [], null, false, null, [] },

        // Each sample option is taken out; --require-cpu becomes the engine's --gpu type:cpu where it stood.
        { ["--exercise-resize", "--frames", "300"], null, true, null, ["--frames", "300"] },
        { ["--frames", "300", "--exercise-resize"], null, true, null, ["--frames", "300"] },
        { ["--require-cpu"], null, false, null, ["--gpu", "type:cpu"] },
        { ["--validation", "--require-cpu", "--headless"], null, false, null, ["--validation", "--gpu", "type:cpu", "--headless"] },
        { ["--require-driver", "MesaLlvmpipe", "--validation"], null, false, "MesaLlvmpipe", ["--validation"] },
        { ["--require-driver", "--validation"], null, false, "--validation", [] },
        {
            ["--headless", "--frames", "240", "--validation", "--require-cpu", "--exercise-resize", "--require-driver", "Fake"],
            null, true, "Fake", ["--headless", "--frames", "240", "--validation", "--gpu", "type:cpu"]
        },

        // Everything else is the engine's, in order, including options it rejects and the removed --inject-validation-error.
        { ["--gpu", "index:1", "--bogus"], null, false, null, ["--gpu", "index:1", "--bogus"] },
        { ["--inject-validation-error"], null, false, null, ["--inject-validation-error"] },

        // Bad values and combinations.
        { ["--require-driver"], "Option '--require-driver' needs a driver name", false, null, [] },
        { ["--require-driver", ""], "Option '--require-driver' needs a driver name", false, null, [] },
        { ["--exercise-resize"], "Option '--exercise-resize' needs --frames", false, null, [] },
        { ["--exercise-resize", "--validation"], "Option '--exercise-resize' needs --frames", false, null, [] },
        { ["--require-cpu", "--gpu", "auto"], "Option '--require-cpu' can't be combined with '--gpu'", false, null, [] },
        { ["--gpu", "auto", "--require-cpu"], "Option '--require-cpu' can't be combined with '--gpu'", false, null, [] },
        { ["--exercise-resize", "--frames", "9", "--exercise-resize"], "Option '--exercise-resize' appears more than once.", false, null, [] },
        { ["--require-cpu", "--require-cpu"], "Option '--require-cpu' appears more than once.", false, null, [] },
        { ["--require-driver", "a", "--require-driver", "b"], "Option '--require-driver' appears more than once.", false, null, [] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Parse_Cases(string[] args, string? error, bool exerciseResize, string? requireDriver, string[] engineArguments)
    {
        bool parsed = SampleOptions.TryParse(args, out SampleOptions? options, out string? message);

        if (error is not null)
        {
            Assert.False(parsed);
            Assert.Null(options);
            Assert.NotNull(message);
            Assert.StartsWith(error, message, StringComparison.Ordinal);
            return;
        }

        Assert.True(parsed, message);
        Assert.Null(message);
        Assert.NotNull(options);
        Assert.Equal((exerciseResize, requireDriver), (options.ExerciseResize, options.RequireDriver));
        Assert.Equal(engineArguments, options.EngineArguments);
    }

    [Fact]
    public void Parse_NullArguments_Throws()
    {
        Assert.Throws<ArgumentNullException>("args", () => SampleOptions.TryParse(null!, out _, out _));
    }
}
