using System.Globalization;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Results;

public sealed class HostFailureTests
{
    [Fact]
    public void EqualityAndText()
    {
        HostFailure failure = new(HostStep.GraphicsDevice, new EngineError(ErrorKind.Unsupported, "No Vulkan 1.3 GPU found"));
        HostFailure same = new(HostStep.GraphicsDevice, new EngineError(ErrorKind.Unsupported, "No Vulkan 1.3 GPU found"));

        Assert.Equal(HostStep.GraphicsDevice, failure.Step);
        Assert.Equal(new EngineError(ErrorKind.Unsupported, "No Vulkan 1.3 GPU found"), failure.Error);
        Assert.Equal(same, failure);
        Assert.True(failure == same);
        Assert.Equal(same.GetHashCode(), failure.GetHashCode());

        // Each field on its own makes a difference.
        Assert.NotEqual(failure, failure with { Step = HostStep.Window });
        Assert.NotEqual(failure, failure with { Error = new EngineError(ErrorKind.Unavailable, "No Vulkan 1.3 GPU found") });
        Assert.NotEqual(failure, failure with { Error = new EngineError(ErrorKind.Unsupported, "no vulkan 1.3 gpu found") });
        Assert.NotEqual(failure, failure with { Error = new EngineError(ErrorKind.Unsupported, "No Vulkan 1.3 GPU found", 1) });
        Assert.True(failure != failure with { Step = HostStep.Window });

        // The text names the step and the error kind.
        Assert.Equal("HostFailure { Step = GraphicsDevice, Error = Unsupported: No Vulkan 1.3 GPU found }", failure.ToString());
    }

    [Fact]
    public void ToString_NativeCode_FollowsTheMessage()
    {
        HostFailure failure = new(HostStep.Window, EngineError.Native(-1, "SDL_CreateWindow failed"));

        Assert.Equal("HostFailure { Step = Window, Error = Native: SDL_CreateWindow failed (native code -1) }", failure.ToString());
    }

    [Fact]
    public void ToString_Default_NamesNoStepAndUnspecifiedKind()
    {
        Assert.Equal("HostFailure { Step = None, Error = Unspecified:  }", default(HostFailure).ToString());
    }

    [Theory]
    [InlineData(-5, -7, -3, "HostFailure { Step = -5, Error = -7: lost (native code -3) }")]
    [InlineData(int.MinValue, int.MinValue, int.MinValue, "HostFailure { Step = -2147483648, Error = -2147483648: lost (native code -2147483648) }")]
    [InlineData(80, 1234567, 1234567, "HostFailure { Step = 80, Error = 1234567: lost (native code 1234567) }")]
    [InlineData(130, 4, -1234567, "HostFailure { Step = Running, Error = Unavailable: lost (native code -1234567) }")]
    public void ToString_AnyCulture_IsInvariant(int step, int kind, int nativeCode, string expected)
    {
        HostFailure failure = new((HostStep)step, new EngineError((ErrorKind)kind, "lost", nativeCode));

        Assert.Equal(expected, FormatUnderProbeCulture(failure));
        Assert.Equal(expected, failure.ToString());
    }

    // Formats under a clone of the invariant culture with every number symbol changed (no OS culture data needed), so
    // any culture-sensitive formatting, including an enum's undefined negative value, shows in the output.
    private static string FormatUnderProbeCulture(HostFailure failure)
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NumberGroupSeparator = "'";
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            // The probe culture is in effect: the current culture formats -3 with its own sign.
            Assert.Equal("~3", (-3).ToString(CultureInfo.CurrentCulture));
            return failure.ToString();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
