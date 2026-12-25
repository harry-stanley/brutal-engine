using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Audio.Tests.Mixing;
using Xunit;

namespace BrutalEngine.Audio.Tests.Streaming;

/// <summary>Streams that the engine's own thread reads.</summary>
public sealed class StreamPlayThreadTests
{
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(30);

    [Fact]
    public void Rejected_DuringAnotherRead_IsDisposedHere()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim gate = new();
        using EngineRig rig = new(startStreams: static thread => thread.Start());
        ScriptedSource held = new("a", null, 100_000)
        {
            OnRead = (before, given) =>
            {
                entered.Set();
                _ = gate.Wait(_limit, token);
                return given;
            },
        };
        _ = rig.Engine.Play(held, new AudioPlayOptions());
        try
        {
            Assert.True(entered.Wait(_limit, token), "The read didn't come.");
            List<string> calls = [];
            ScriptedSource source = new("b", calls, 100);

            Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(rig.Engine.Play(source, new AudioPlayOptions { Priority = 255 })));

            Assert.False(gate.IsSet);
            Assert.Equal(["b Dispose"], calls);
            Assert.Equal([Environment.CurrentManagedThreadId], source.Threads);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public void ThreeThreads_PlayEverySource()
    {
        // This thread plays and updates, another one renders without a pause, and the engine's own one reads. The rings run dry all
        // the time, which costs no frame: of each stream every sample is heard, and each sample is 1.
        const int Streams = 60;
        using EngineRig rig = new(maxStreams: 4, startStreams: static thread => thread.Start());
        List<ScriptedSource> sources = [];
        List<AudioVoice> voices = [];
        List<AudioEvent> events = [];
        long frames = 0;

        (double sum, long nonFinite, _) = MixerTests.RenderDuring(rig, goesOn =>
        {
            while (events.Count(e => e.Kind == AudioEventKind.VoiceFinished) < Streams && goesOn())
            {
                if (sources.Count < Streams && rig.Engine.Sources.FindStreamSlot() >= 0)
                {
                    int length = sources.Count * 977 % 20_000;
                    frames += length;
                    sources.Add(new ScriptedSource("a", null, length) { Sample = static _ => 1f });
                    voices.Add(rig.Engine.Play(sources[^1], new AudioPlayOptions()));
                }

                rig.Engine.Update();
                events.AddRange(rig.Engine.Events);
            }
        });
        rig.Engine.Dispose();

        Assert.Equal((frames, 0), ((long)sum, nonFinite));
        AudioEvent[] finished = [.. events.Where(e => e.Kind == AudioEventKind.VoiceFinished)];
        Assert.Equal(voices.OrderBy(voice => voice.Value.Generation).ThenBy(voice => voice.Value.Index), finished.Select(e => e.Voice).OrderBy(voice => voice.Value.Generation).ThenBy(voice => voice.Value.Index));
        Assert.All(finished, e => Assert.Equal(AudioFinishReason.Ended, e.Reason));
        Assert.All(sources, source => Assert.Equal(1, source.Disposals));
        Assert.NotEqual(Environment.CurrentManagedThreadId, Assert.Single(sources.SelectMany(source => source.Threads).Distinct()));
    }
}
