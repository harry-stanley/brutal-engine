using System;
using System.Globalization;
using Xunit;

namespace BrutalEngine.Audio.Tests;

public sealed class AudioEnumTests
{
    [Fact]
    public void Values_MatchTheNote()
    {
        // Written from docs/design/audio.md section 1, "Handles, time and formats".
        AssertMembers<AudioSampleFormat>([("Int16", 1), ("Float32", 2)]);
        AssertMembers<AudioCodec>([("Vorbis", 1)]);
        AssertMembers<AudioCodecs>([("None", 0), ("Vorbis", 1)]);
    }

    [Fact]
    public void Flags_OnlyAudioCodecs()
    {
        Assert.True(Attribute.IsDefined(typeof(AudioCodecs), typeof(FlagsAttribute)));
        Assert.False(Attribute.IsDefined(typeof(AudioCodec), typeof(FlagsAttribute)));
        Assert.False(Attribute.IsDefined(typeof(AudioSampleFormat), typeof(FlagsAttribute)));
    }

    [Fact]
    public void AudioCodecs_EachFlagHasItsCodecsValue()
    {
        foreach (AudioCodec codec in Enum.GetValues<AudioCodec>())
        {
            Assert.Equal(codec.ToString(), ((AudioCodecs)(int)codec).ToString());
        }
    }

    private static void AssertMembers<T>((string Name, int Value)[] expected)
        where T : struct, Enum
    {
        Assert.Equal(typeof(int), Enum.GetUnderlyingType(typeof(T)));
        T[] values = Enum.GetValues<T>();
        var actual = new (string, int)[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            actual[i] = (values[i].ToString(), Convert.ToInt32(values[i], CultureInfo.InvariantCulture));
        }

        Assert.Equal(expected, actual);
    }
}
