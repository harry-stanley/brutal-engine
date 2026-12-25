using System;
using System.Globalization;
using BrutalEngine.Audio.Effects;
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
    public void AudioVoiceState_Values_MatchTheNote()
    {
        // Written from docs/design/audio.md section 1: None = 0, Pending, Playing, Paused, Stopping, Finished.
        AssertMembers<AudioVoiceState>(
            [("None", 0), ("Pending", 1), ("Playing", 2), ("Paused", 3), ("Stopping", 4), ("Finished", 5)]);
    }

    [Fact]
    public void AudioFinishReason_Values_MatchTheNote()
    {
        // Written from docs/design/audio.md section 1:
        // None = 0, Ended, Stopped, Stolen, Rejected, ScopeStopped, ClipDisposed, Failed.
        AssertMembers<AudioFinishReason>(
        [
            ("None", 0), ("Ended", 1), ("Stopped", 2), ("Stolen", 3), ("Rejected", 4), ("ScopeStopped", 5),
            ("ClipDisposed", 6), ("Failed", 7),
        ]);
    }

    [Fact]
    public void AudioEffectKind_Values_MatchTheNote()
    {
        // Written from docs/design/audio.md section 1, "Mixer setup and effects":
        // None = 0, LowPass, HighPass, Reverb, Compressor, Limiter, Custom.
        AssertMembers<AudioEffectKind>(
        [
            ("None", 0), ("LowPass", 1), ("HighPass", 2), ("Reverb", 3), ("Compressor", 4), ("Limiter", 5), ("Custom", 6),
        ]);
    }

    [Fact]
    public void EventKind_MatchesTable()
    {
        // Written from docs/design/audio.md section 1, "Events, levels and statistics": the kinds that something raises.
        AssertMembers<AudioEventKind>([("None", 0), ("VoiceFinished", 1), ("StreamFailed", 2), ("StreamUnderrun", 3)]);
    }

    [Fact]
    public void Flags_OnlyAudioCodecs()
    {
        Assert.True(Attribute.IsDefined(typeof(AudioCodecs), typeof(FlagsAttribute)));
        Assert.False(Attribute.IsDefined(typeof(AudioCodec), typeof(FlagsAttribute)));
        Assert.False(Attribute.IsDefined(typeof(AudioSampleFormat), typeof(FlagsAttribute)));
        Assert.False(Attribute.IsDefined(typeof(AudioVoiceState), typeof(FlagsAttribute)));
        Assert.False(Attribute.IsDefined(typeof(AudioFinishReason), typeof(FlagsAttribute)));
        Assert.False(Attribute.IsDefined(typeof(AudioEffectKind), typeof(FlagsAttribute)));
        Assert.False(Attribute.IsDefined(typeof(AudioEventKind), typeof(FlagsAttribute)));
    }

    [Fact]
    public void AudioCodecs_EachFlagHasItsCodecsValue()
    {
        foreach (AudioCodec codec in Enum.GetValues<AudioCodec>())
        {
            Assert.Equal(codec.ToString(), ((AudioCodecs)(int)codec).ToString());
            Assert.True(int.IsPow2((int)codec), $"{codec} isn't a flag of its own.");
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
