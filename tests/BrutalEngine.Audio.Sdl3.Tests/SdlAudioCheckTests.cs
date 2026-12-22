using Brutal.SdlApi;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Audio.Sdl3.Tests;

[Collection(SdlNativeTests.Name)]
public sealed class SdlAudioCheckTests
{
    [Fact]
    public void Failure_IsNativeWithSdlText()
    {
        // A NULL environment is an invalid parameter: SDL returns false and sets its error text, with no SDL_Init.
        byte status = Sdl.PInvoke.SetEnvironmentVariable(0, "BRUTALENGINE_TEST", "1", 1);
        string? text = Sdl.PInvoke.GetError();

        Assert.Equal(0, status);
        Assert.False(string.IsNullOrEmpty(text));
        EngineError expected = new(ErrorKind.Native, "MIX_Example failed: " + text);
        Assert.Equal(expected, SdlAudioCheck.Check(status, "MIX_Example").Error);
        Assert.Equal(expected, SdlAudioCheck.NotNull(0, "MIX_Example").Error);
    }

    [Fact]
    public void Failure_NoSdlText_NamesTheCall()
    {
        Assert.NotEqual(0, Sdl.PInvoke.ClearError());

        Assert.Equal(new EngineError(ErrorKind.Native, "MIX_Example failed"), SdlAudioCheck.Check(0, "MIX_Example").Error);
    }

    [Fact]
    public void Success_ReturnsNoError()
    {
        Assert.True(SdlAudioCheck.Check(1, "MIX_Example").IsSuccess);
        Assert.True(SdlAudioCheck.Check(255, "MIX_Example").IsSuccess);
        Assert.Equal(-1, SdlAudioCheck.NotNull(-1, "MIX_Example").Value);
        Assert.Equal(0x1000, SdlAudioCheck.NotNull(0x1000, "MIX_Example").Value);
    }
}
