using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Audio.Tests;

public sealed class AudioValueTests
{
    private const int Iterations = 1_000;

    [Fact]
    public void Members_DoNotAllocate()
    {
        // Warm up the exact calls first, so first-use runtime work isn't counted.
        long checksum = Exercise(1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Exercise(Iterations);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    [Fact]
    public void AudioEvent_DefaultAndEquality()
    {
        AudioEvent none = default;
        Assert.Equal(
            (AudioEventKind.None, default(AudioVoice), AudioFinishReason.None, AudioTime.Immediate, (EngineError?)null),
            (none.Kind, none.Voice, none.Reason, none.Time, none.Error));

        AudioEvent e = Event();
        Assert.Equal(e, Event());
        Assert.Equal(e.GetHashCode(), Event().GetHashCode());
        AudioEvent[] others =
        [
            none, e with { Kind = AudioEventKind.None }, e with { Voice = new AudioVoice(new Handle(3, 8)) },
            e with { Reason = AudioFinishReason.Ended }, e with { Time = new AudioTime(1_301) }, e with { Error = null },
        ];
        Assert.All(others, other => Assert.True(e != other && !e.Equals(other)));

        static AudioEvent Event() =>
            new(AudioEventKind.VoiceFinished, new AudioVoice(new Handle(3, 7)), AudioFinishReason.Failed, new AudioTime(1_300), new EngineError(ErrorKind.Unavailable, "gone"));
    }

    /// <summary>
    /// Calls every member of the value types except <c>ToString</c>, folding each result into a checksum so none is
    /// dropped. Comparisons go through a generic <see cref="IComparable{T}"/> constraint too, as sorting code calls them.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(int iterations)
    {
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            AudioTime time = AudioTime.Immediate.AddSeconds(0.5 + i, 48_000);
            AudioTime other = new(time.Frame + 1);
            checksum += time.Frame + (long)time.ToSeconds(44_100);
            checksum += time.CompareTo(other) + Compare(other, time);
            checksum += (time < other ? 1 : 0) + (time <= other ? 2 : 0) + (time > other ? 4 : 0) + (time >= other ? 8 : 0);
            checksum += time.Equals(other) ? 1 : 2;
            checksum += time == other || time != other ? time.GetHashCode() : 0;
            time.Deconstruct(out long frame);
            checksum += frame;

            AudioFormat format = new(48_000 + i, 2);
            AudioFormat copy = format with { Channels = 1 };
            checksum += format.SampleRate + format.Channels + copy.Channels;
            checksum += format.Equals(copy) ? 1 : 2;
            checksum += format == copy || format != copy ? format.GetHashCode() : 0;
            (int sampleRate, int channels) = format;
            checksum += sampleRate + channels;

            AudioEvent finished = new(AudioEventKind.VoiceFinished, new AudioVoice(new Handle(1, 2)), AudioFinishReason.Ended, time, null);
            AudioEvent moved = finished with { Time = other };
            checksum += finished.Equals(moved) ? 1 : 2;
            checksum += finished == moved || finished != moved ? finished.GetHashCode() : 0;
            (AudioEventKind kind, AudioVoice voice, AudioFinishReason reason, AudioTime at, EngineError? error) = finished;
            checksum += (int)kind + voice.Value.Index + (int)reason + at.Frame + (error is null ? 1 : 0);
        }

        return checksum;
    }

    private static int Compare<T>(T a, T b)
        where T : IComparable<T> => a.CompareTo(b);
}
