using System;
using System.Globalization;
using BrutalEngine.Audio.Backend;
using Xunit;

namespace BrutalEngine.Audio.Tests.Backend;

public sealed class BackendEnumTests
{
    [Fact]
    public void AudioDevicePoll_Values_MatchTheNote()
    {
        // Written from docs/design/audio.md section 2: "enum AudioDevicePoll { Unchanged = 0, FormatChanged, Lost }".
        (string Name, int Value)[] expected = [("Unchanged", 0), ("FormatChanged", 1), ("Lost", 2)];

        Assert.Equal(typeof(int), Enum.GetUnderlyingType(typeof(AudioDevicePoll)));
        Assert.False(Attribute.IsDefined(typeof(AudioDevicePoll), typeof(FlagsAttribute)));
        AudioDevicePoll[] values = Enum.GetValues<AudioDevicePoll>();
        var actual = new (string, int)[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            actual[i] = (values[i].ToString(), Convert.ToInt32(values[i], CultureInfo.InvariantCulture));
        }

        Assert.Equal(expected, actual);
        Assert.Equal(AudioDevicePoll.Unchanged, default);
    }
}
