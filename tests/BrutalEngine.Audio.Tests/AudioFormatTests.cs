using Xunit;

namespace BrutalEngine.Audio.Tests;

public sealed class AudioFormatTests
{
    [Theory]
    [InlineData(48_000, 2)]
    [InlineData(0, 0)]
    [InlineData(-1, 7)]
    [InlineData(int.MaxValue, int.MinValue)]
    public void Constructor_AnyValue_KeepsItUnchecked(int sampleRate, int channels)
    {
        AudioFormat format = new(sampleRate, channels);

        Assert.Equal(sampleRate, format.SampleRate);
        Assert.Equal(channels, format.Channels);
    }

    [Fact]
    public void Equality_ComparesBothFields()
    {
        AudioFormat format = new(48_000, 2);

        Assert.Equal(new AudioFormat(48_000, 2), format);
        Assert.NotEqual(new AudioFormat(44_100, 2), format);
        Assert.NotEqual(new AudioFormat(48_000, 1), format);
        Assert.Equal(new AudioFormat(0, 0), default);
    }
}
