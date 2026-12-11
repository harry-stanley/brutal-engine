using System;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.Runtime.Splash;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Splash;

/// <summary>The host's validation of <see cref="SplashOptions"/> (docs/design/runtime.md section 5).</summary>
public sealed class SplashOptionsTests
{
    private const long Second = TimeSpan.TicksPerSecond;

    // Each row: the shape of the options, the two durations in ticks, and the expected rejection (null: accepted).
    // Durations: the BRUTAL logo at least 2 s; a game logo more than zero and at most the BRUTAL logo's.
    [Theory]
    [InlineData("durations", 2 * Second, 2 * Second, null)]
    [InlineData("durations", (2 * Second) - 1, Second, "EngineOptions.Splash.BrutalLogoDuration must be at least 2 s.")]
    [InlineData("durations", long.MinValue, Second, "EngineOptions.Splash.BrutalLogoDuration must be at least 2 s.")]
    [InlineData("durations", 3 * Second, 1, null)]
    [InlineData("durations", 3 * Second, 0, "EngineOptions.Splash.GameLogoDuration must be more than zero and at most EngineOptions.Splash.BrutalLogoDuration.")]
    [InlineData("durations", 3 * Second, -1, "EngineOptions.Splash.GameLogoDuration must be more than zero and at most EngineOptions.Splash.BrutalLogoDuration.")]
    [InlineData("durations", 3 * Second, 3 * Second, null)]
    [InlineData("durations", 3 * Second, (3 * Second) + 1, "EngineOptions.Splash.GameLogoDuration must be more than zero and at most EngineOptions.Splash.BrutalLogoDuration.")]
    [InlineData("disabled", Second, Second, "EngineOptions.Splash.BrutalLogoDuration must be at least 2 s.")]
    [InlineData("null splash", 2 * Second, 2 * Second, "EngineOptions.Splash must not be null.")]
    [InlineData("null logos", 2 * Second, 2 * Second, "EngineOptions.Splash.GameLogos must not be null.")]
    [InlineData("null entry", 2 * Second, 2 * Second, "EngineOptions.Splash.GameLogos[1] must not be null.")]
    [InlineData("logos", 2 * Second, 2 * Second, null)]
    public void Validation(string shape, long brutalTicks, long gameTicks, string? error)
    {
        var logo = SplashLogo.FromRgba(1, 1, [255, 255, 255, 255]);
        SplashOptions splash = new()
        {
            Enabled = shape != "disabled",
            BrutalLogoDuration = TimeSpan.FromTicks(brutalTicks),
            GameLogoDuration = TimeSpan.FromTicks(gameTicks),
            GameLogos = shape switch
            {
                "null logos" => null!,
                "null entry" => [logo, null!],
                "logos" => [logo, logo],
                _ => [],
            },
        };
        EngineOptions options = new() { Organization = "Acme", Application = "Rocket", Splash = shape == "null splash" ? null! : splash };

        if (error is null)
        {
            OptionsValidator.Validate(options);
            return;
        }

        // A duration is a range (ArgumentOutOfRangeException); a null is ArgumentException itself.
        ArgumentException thrown = shape is "durations" or "disabled"
            ? Assert.Throws<ArgumentOutOfRangeException>(() => OptionsValidator.Validate(options))
            : Assert.Throws<ArgumentException>(() => OptionsValidator.Validate(options));
        Assert.Contains(error, thrown.Message, StringComparison.Ordinal);
        Assert.Equal("options", thrown.ParamName);
    }
}
