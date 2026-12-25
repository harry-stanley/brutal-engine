using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Tests.Mixing;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using CsCheck;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;

namespace BrutalEngine.Audio.Tests.Engine;

/// <summary>
/// The events of the engine: one for each voice that ended, with its reason and the first frame without it, in the update
/// that finds it. <see cref="VoiceTests.AudioSideOnAnotherThread_EveryVoiceFinishes"/> reads them from a whole engine.
/// </summary>
public sealed class AudioEventTests
{
    [Theory]
    [InlineData("clip ends", 100, AudioFinishReason.Ended, 3, 612)]
    [InlineData("stopped", 3_000, AudioFinishReason.Stopped, 4, 1_008)]
    [InlineData("clip disposed", 3_000, AudioFinishReason.ClipDisposed, 4, 1_008)]
    [InlineData("starts past its end", 100, AudioFinishReason.Ended, 3, 512)]
    public void EachEnd_IsReportedOnce(string what, int frames, AudioFinishReason reason, int update, long time)
    {
        // Update i comes right before block i. The third one, number 2, brings the play, for the block from frame 512 on, and
        // the next one the stop, for the block from 768 on. The other voice plays all the time.
        using EngineRig rig = new(maxVoices: 4);
        AudioVoice other = rig.Engine.Play(rig.Clip(), new AudioPlayOptions { Loops = -1 });
        AudioClip clip = rig.Clip(frames);
        AudioVoice voice = default;
        List<AudioEvent[]> updates = [];
        for (int i = 0; i < 8; i++)
        {
            if (i == 2)
            {
                voice = rig.Engine.Play(clip, new AudioPlayOptions { StartAt = new AudioTime(what == "starts past its end" ? 1 : 0) });
            }
            else if (i == 3 && what == "stopped")
            {
                Assert.True(rig.Engine.Stop(voice));
            }
            else if (i == 3 && what == "clip disposed")
            {
                clip.Dispose();
            }

            rig.Engine.Update();
            updates.Add(rig.Engine.Events.ToArray());
            _ = rig.Render(BlockFrames);
        }

        AudioEvent expected = new(AudioEventKind.VoiceFinished, voice, reason, new AudioTime(time), null);
        Assert.All(updates, (events, i) => Assert.Equal(i == update ? [expected] : [], events));
        Assert.Equal((AudioVoiceState.Finished, true), (rig.Engine.GetState(voice), rig.Engine.IsPlaying(other)));
    }

    // What happens to a clip that starts at frame 1,000, its frames, and the first frame without it. A ramp to 0 has its last
    // frame at 0 already, so the one two before is the last that can be heard in every row.
    [Theory]
    [InlineData("nothing", 300, 1_300)]
    [InlineData("nothing", 280, 1_280)]                      // the end of a block
    [InlineData("nothing", 281, 1_281)]
    [InlineData("pitch 2", 300, 1_150)]
    [InlineData("pitch 2 from 1,280 on", 480, 1_434)]        // 280 frames, then 200 more while the pitch ramps up
    [InlineData("pitch 2 from 1,280 on, a stop", 480, 1_434)]    // the same, and the fade from 1,300 on isn't over
    [InlineData("44,100 Hz", 300, 1_327)]
    [InlineData("repeats from 100", 300, 1_700)]             // 300 frames and twice 200
    [InlineData("starts at 100, too late", 1_300, 1_400)]    // the mixer takes it at 1,024, and it skips 924 frames
    [InlineData("fades from 1,100", 3_000, 1_580)]           // over 480 frames
    [InlineData("fades from 1,100", 300, 1_300)]             // and the clip ends sooner
    [InlineData("stopped at 1,290", 535, 1_530)]             // over 240 frames, 5 before the clip ends in the same block
    [InlineData("paused in its fade", 3_000, 1_776)]         // from 1,536 on, over 240 frames
    [InlineData("stopped while paused", 3_000, 1_400)]
    [InlineData("stopped before its start", 3_000, 900)]
    public void Time_IsTheLastFrame(string what, int frames, int time)
    {
        using EngineRig rig = new(maxVoices: 2);
        AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(2, Ones(frames)), what == "44,100 Hz" ? 44_100 : null);
        bool late = what == "starts at 100, too late";
        AudioPlayOptions options = new()
        {
            StartAt = new AudioTime(late ? 100 : 1_000),
            Pitch = what == "pitch 2" ? 2f : 1f,
            Loops = what == "repeats from 100" ? 2 : 0,
            LoopStartFrame = 100,
            StartPaused = what == "stopped while paused",
        };
        (long at, float seconds) = what switch
        {
            "fades from 1,100" => (1_100, 0.01f),
            "pitch 2 from 1,280 on, a stop" => (1_300, 0f),
            "stopped at 1,290" => (1_290, 0f),
            "paused in its fade" => (1_290, 1f),
            "stopped while paused" => (1_400, 1f),
            "stopped before its start" => (900, 1f),
            _ => (long.MaxValue, 0f),
        };
        AudioVoice voice = default;
        List<AudioEvent> events = [];
        List<float> samples = [];
        for (int block = 0; block < 10; block++)
        {
            if (block == (late ? 4 : 0))
            {
                voice = rig.Engine.Play(clip, options);
                Assert.True(at == long.MaxValue || rig.Engine.Stop(voice, new AudioTime(at), seconds));
            }
            else if (block == 5 && what.StartsWith("pitch 2 from", StringComparison.Ordinal))
            {
                Assert.True(rig.Engine.SetPitch(voice, 2f));
            }
            else if (block == 6 && what == "paused in its fade")
            {
                Assert.True(rig.Engine.SetPaused(voice, true));
            }

            rig.Engine.Update();
            events.AddRange(rig.Engine.Events);
            samples.AddRange(rig.Render(BlockFrames));
        }

        AudioFinishReason reason = at == long.MaxValue ? AudioFinishReason.Ended : AudioFinishReason.Stopped;
        Assert.Equal([new AudioEvent(AudioEventKind.VoiceFinished, voice, reason, new AudioTime(time), null)], events);
        Assert.DoesNotContain(samples[(time * 2)..], sample => sample != 0f);
        Assert.Equal(what is not ("stopped while paused" or "stopped before its start"), samples[(time - 2) * 2] != 0f);
    }

    [Fact]
    public void Time_IsReadWithItsOwnEnd()
    {
        // The other thread ends one voice after the other, and this one does nothing but look for the end, so it reads the frame
        // right when the word arrives. With 16 slots the frames are two cache lines behind the words, so a frame that is written
        // too late arrives too late as well. A busy machine can be slow at this, so two seconds are enough.
        const int Voices = 1_000_000;
        const ulong Stop = ulong.MaxValue;
        TrackingAllocator memory = new(new HeapAllocator(), nameof(AudioEventTests));
        var clip = AudioClip.Create([0f], new AudioFormat(48_000, 1), memory);
        VoiceTable table = new(slots: 16, memory);
        EventList events = new(room: 1);
        ulong next = 0;
        Thread audio = new(() =>
        {
            ulong last = 0;
            for (uint i = 1; last != Stop; i++)
            {
                ulong voice = Volatile.Read(ref next);
                if (voice != last && voice != Stop)
                {
                    table.Report(new Handle((uint)voice, (uint)(voice >> 32)), AudioVoiceState.Finished, AudioFinishReason.Ended, (long)voice);
                }
                else if (i % 64 == 0)
                {
                    _ = Thread.Yield();
                }

                last = voice;
            }
        });
        audio.Start();
        using NativeRing<AudioEventEntry> underruns = new(2, new HeapAllocator());
        ManagedRing<StreamEventEntry> failures = new(2);
        int seen = 0;
        int wrong = 0;
        var watch = Stopwatch.StartNew();
        while (seen < Voices && watch.Elapsed < TimeSpan.FromSeconds(2))
        {
            Handle voice = table.Add(new VoiceEntry { Clip = clip });
            ulong bits = ((ulong)voice.Generation << 32) | voice.Index;
            Volatile.Write(ref next, bits);
            for (uint i = 1; table.LiveCount > 0 && (i % 64 != 0 || watch.Elapsed < TimeSpan.FromSeconds(30)); i++)
            {
                table.CollectFinished(events, underruns, failures, default);
                if (i % 64 == 0)
                {
                    _ = Thread.Yield();
                }
            }

            events.Swap();
            seen += events.Current.Length;
            wrong += events.Current is [var e] && e == Ended(new AudioVoice(voice), (long)bits) ? 0 : 1;
        }

        Volatile.Write(ref next, Stop);
        Assert.True(audio.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish.");
        table.Dispose();
        clip.Dispose();
        memory.ThrowIfLeaks();
        Assert.Equal(0, wrong);
        Assert.True(seen > 0, "No voice ended.");
    }

    [Fact]
    public void Events_LastOneUpdate()
    {
        using EngineRig rig = new(maxVoices: 2);
        AudioVoice first = Play(rig, 100);
        AudioVoice second = Play(rig, 300);
        Assert.True(rig.Engine.Events.IsEmpty);
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        Assert.True(rig.Engine.Events.IsEmpty);
        rig.Engine.Update();
        ReadOnlySpan<AudioEvent> events = rig.Engine.Events;
        Assert.Equal([Ended(first, 100)], events);

        // The second voice ends, and the fourth play needs its slot, but the game goes on reading what the update collected.
        _ = rig.Render(BlockFrames);
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(second));
        _ = Play(rig, 3_000);
        _ = Play(rig, 3_000);
        Assert.Equal([Ended(first, 100)], rig.Engine.Events);
        Assert.Equal([Ended(first, 100)], events);

        rig.Engine.Update();
        events = rig.Engine.Events;
        Assert.Equal([Ended(second, 300)], events);
        rig.Engine.Update();
        Assert.True(rig.Engine.Events.IsEmpty);

        // Managed memory, so a span the game still has is no danger, not even behind the engine's end.
        rig.Engine.Dispose();
        Assert.Equal([Ended(second, 300)], events);
    }

    [Fact]
    public void RejectedAndStolen_InCallOrder()
    {
        // All calls come after the update that reads 256, and the mixer goes on meanwhile. The first voice loses its slot before
        // its clip ends in that block, so it was stolen and nothing else. The third one ends there too, and the last play finds it.
        using EngineRig rig = new(maxVoices: 3);
        AudioVoice first = Play(rig, 300);
        AudioVoice second = Play(rig, 3_000);
        AudioVoice third = rig.Engine.Play(rig.Clip(400), new AudioPlayOptions { Priority = 200 });
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        rig.Engine.Update();
        AudioClip clip = rig.Clip(9_000);
        AudioVoice refused = rig.Engine.Play(clip, new AudioPlayOptions { Priority = 1 });
        AudioVoice high = rig.Engine.Play(clip, new AudioPlayOptions { Priority = 200 });
        _ = rig.Render(BlockFrames);
        AudioVoice alsoHigh = rig.Engine.Play(clip, new AudioPlayOptions { Priority = 199 });
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(third));
        Assert.True(rig.Engine.Events.IsEmpty);

        rig.Engine.Update();

        Assert.Equal(
            [Finished(refused, AudioFinishReason.Rejected, 256), Finished(first, AudioFinishReason.Stolen, 256), Ended(third, 400)],
            rig.Engine.Events);

        // The play that found the third voice over took its slot, and the second voice kept its own. It is stolen now, a block
        // after the time the engine knows, and gives no other event when its fade is over.
        Assert.True(rig.Engine.IsPlaying(second));
        _ = rig.Render(BlockFrames);
        _ = rig.Engine.Play(clip, new AudioPlayOptions { Priority = 128 });
        rig.Engine.Update();
        Assert.Equal([Finished(second, AudioFinishReason.Stolen, 512)], rig.Engine.Events);
        for (int i = 0; i < 4; i++)
        {
            _ = rig.Render(BlockFrames);
            rig.Engine.Update();
            Assert.True(rig.Engine.Events.IsEmpty);
        }

        Assert.True(rig.Engine.IsPlaying(high) && rig.Engine.IsPlaying(alsoHigh));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlayThatThrows_GivesNoEvent(bool clipIsDisposed)
    {
        // It would have stolen the first voice, but the queue can't grow, or it grows and the clip is disposed meanwhile, as
        // another thread can do.
        using EngineRig rig = new(maxVoices: 256, commandCapacity: 256);
        AudioVoice[] voices = rig.PlayMany(rig.Clip(), 256);
        AudioClip clip = rig.Clip();
        rig.Allocator.FailAfter = clipIsDisposed ? -1 : 0;
        rig.Allocator.BeforeNext = clipIsDisposed ? clip.Dispose : null;
        Exception? thrown = Record.Exception(() => rig.Engine.Play(clip, new AudioPlayOptions()));

        rig.Engine.Update();

        Assert.Equal(clipIsDisposed ? typeof(ObjectDisposedException) : typeof(InsufficientMemoryException), thrown?.GetType());
        Assert.True(rig.Engine.Events.IsEmpty);
        Assert.All(voices, voice => Assert.True(rig.Engine.IsPlaying(voice)));
    }

    [Fact]
    public void EndsBetweenUpdates_AreKept()
    {
        // Both voices are over before an update has seen that, and the next play finds them because it needs a slot. They come
        // in the order of their slots, not of their ends; the one that ends later comes behind them.
        using EngineRig rig = new(maxVoices: 2);
        AudioVoice first = Play(rig, 200);
        AudioVoice second = Play(rig, 100);
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        AudioVoice third = Play(rig, 50);
        Assert.Equal(1, rig.Engine.LiveVoices);
        Finish(rig, third, 7);

        rig.Engine.Update();

        Assert.Equal([Ended(first, 200), Ended(second, 100), Ended(third, 7)], rig.Engine.Events);
        rig.Engine.Update();
        Assert.True(rig.Engine.Events.IsEmpty);
    }

    [Theory]
    [InlineData("no room for a stop")]
    [InlineData("no room in the log")]
    public void UpdateThatThrows_KeepsTheEvents(string why)
    {
        // The first voice ends in block 0 and the second in block 1, in which a custom effect throws as well.
        using EngineRig rig = new(maxVoices: 2);
        Dictionary<string, Func<IAudioEffect>> factories = new() { ["echo"] = () => new GameEffect("echo", [], "Process") };
        Assert.True(rig.Apply(SetBusEffectTests.Music(AudioEffectSettings.Custom("echo")), factories).IsSuccess);
        AudioVoice first = Play(rig, 100);
        AudioVoice second = Play(rig, 300);
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        rig.Engine.Update();
        Assert.Equal([Ended(first, 100)], rig.Engine.Events);
        _ = rig.Render(BlockFrames);
        if (why == "no room in the log")
        {
            rig.LogIsFull = true;
        }
        else
        {
            // The second play finds the voice that is over. The stop of its disposed clip is one call more than the queue has
            // room for, and the update throws before it looks for voices that are over.
            _ = Play(rig, 3_000);
            AudioClip clip = rig.Clip();
            AudioVoice last = rig.Engine.Play(clip, new AudioPlayOptions());
            while (rig.Engine.StagedCommands < rig.Engine.StagingCapacity)
            {
                Assert.True(rig.Engine.SetVolume(last, 1f));
            }

            clip.Dispose();
            rig.Allocator.FailAfter = 0;
        }

        _ = Assert.Throws<InsufficientMemoryException>(rig.Engine.Update);

        // Whoever reads the events after every update, whether it threw or not, gets each one once.
        Assert.True(rig.Engine.Events.IsEmpty);
        rig.LogIsFull = false;
        rig.Engine.Update();
        Assert.Equal([Ended(second, 300)], rig.Engine.Events);
        rig.Engine.Update();
        Assert.True(rig.Engine.Events.IsEmpty);
    }

    [Fact]
    public void UpdateInAnUpdate_LosesNoEvent()
    {
        // The voice ends in the block that takes the effect out, and the effect calls an update when the next one disposes it.
        using EngineRig rig = new(maxVoices: 1);
        int inside = -1;
        GameEffect effect = new("echo", [])
        {
            InDispose = () =>
            {
                rig.Engine.Update();
                inside = rig.Engine.Events.Length;
            },
        };
        Assert.True(rig.Apply(SetBusEffectTests.Music(AudioEffectSettings.Custom("echo")), new Dictionary<string, Func<IAudioEffect>> { ["echo"] = () => effect }).IsSuccess);
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        Assert.True(rig.Apply(new AudioMixerSetup()).IsSuccess);
        AudioVoice voice = Play(rig, 100);
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);

        rig.Engine.Update();

        Assert.Equal((1, 0), (effect.Disposals, inside));
        Assert.Equal([Ended(voice, BlockFrames + 100)], rig.Engine.Events);
        rig.Engine.Update();
        Assert.True(rig.Engine.Events.IsEmpty);
    }

    [Fact]
    public void FullList_CountsDrops()
    {
        // 4 x 1 + 64 events fit. Each play finds the voice before it over, so 70 end with no update between them.
        using EngineRig rig = new(maxVoices: 1);
        var voices = new AudioVoice[70];
        for (int i = 0; i < voices.Length; i++)
        {
            voices[i] = Play(rig, 100);
            Assert.True(rig.Engine.IsPlaying(voices[i]));
            Finish(rig, voices[i], i);
        }

        Assert.Equal(1, rig.Engine.DroppedEvents);
        rig.Engine.Update();

        Assert.Equal([.. voices.Take(68).Select((voice, i) => Ended(voice, i))], rig.Engine.Events);
        Assert.Equal(2, rig.Engine.DroppedEvents);
        Assert.All(voices, voice => Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(voice)));
        Assert.Equal(0, rig.Engine.LiveVoices);

        // The next update has all the room again.
        AudioVoice next = Play(rig, 100);
        Finish(rig, next, 70);
        rig.Engine.Update();
        Assert.Equal([Ended(next, 70)], rig.Engine.Events);
        Assert.Equal(2, rig.Engine.DroppedEvents);

        // Rejected plays take room as well, and then a voice ends without an event.
        next = Play(rig, 100);
        for (int i = 0; i < 68; i++)
        {
            Assert.False(rig.Engine.IsPlaying(rig.Engine.Play(rig.Clip(), new AudioPlayOptions { Priority = 1 })));
        }

        Finish(rig, next, 71);
        rig.Engine.Update();
        Assert.Equal((68, 3), (rig.Engine.Events.Length, rig.Engine.DroppedEvents));
        Assert.DoesNotContain(rig.Engine.Events.ToArray(), e => e.Voice == next);
        Assert.Equal((AudioVoiceState.Finished, 0), (rig.Engine.GetState(next), rig.Engine.LiveVoices));
    }

    [Fact]
    public void Updates_DoNotAllocate()
    {
        const int Passes = 1_000;
        using EngineRig rig = new(maxVoices: 4);
        AudioClip clip = rig.Clip(frames: 100);
        float[] block = new float[BlockFrames * 2];

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        int events = Run(20);
        long before = GC.GetAllocatedBytesForCurrentThread();
        events += Run(Passes);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(2 * (Passes + 20), events);

        // Two voices end in each pass, one found by the last play and one by the update.
        int Run(int passes)
        {
            int events = 0;
            for (int i = 0; i < passes; i++)
            {
                _ = rig.Engine.Play(clip, new AudioPlayOptions());
                _ = rig.Engine.Play(clip, new AudioPlayOptions());
                rig.Engine.Update();
                rig.RenderInto(block);
                rig.Engine.Update();
                foreach (AudioEvent e in rig.Engine.Events)
                {
                    events += e.Reason == AudioFinishReason.Ended ? 1 : 0;
                }
            }

            return events;
        }
    }

    [Fact]
    public void RandomVoices_MatchModel()
    {
        Dictionary<AudioFinishReason, int> reasons = [];

        // What a step does, and a number that picks its values.
        Gen.Select(Gen.Int[0, 9], Gen.Int[0, 9_999]).Array[150].Sample(
            steps =>
            {
                using EngineRig rig = new(maxVoices: 3);
                AudioClip[] clips = [rig.Clip(100), rig.Clip(600), rig.Clip(3_000)];

                // The voices with no event yet, and the events of the next update.
                List<Voice> voices = [];
                List<AudioEvent> expected = [];
                foreach ((int step, int number) in steps)
                {
                    if (step < 4)
                    {
                        Play(clips[number % 3], (byte)(number / 3 % 3 * 127));
                    }
                    else if (step < 6 && voices.Count > 0)
                    {
                        Voice voice = voices[number % voices.Count];
                        voice.IsStopped |= rig.Engine.Stop(voice.Handle);
                    }
                    else if (step < 8)
                    {
                        Update();
                    }
                    else
                    {
                        long block = rig.Engine.Mixer.NextFrame.Frame;
                        _ = rig.Render(BlockFrames);
                        voices.ForEach(voice => voice.Mix(block));
                    }
                }

                Update();
                Assert.Equal(0, rig.Engine.DroppedEvents);

                void Play(AudioClip clip, byte priority)
                {
                    long time = rig.Engine.Time.Frame;
                    Voice[] before = [.. voices.Where(voice => rig.Engine.IsPlaying(voice.Handle))];
                    AudioVoice handle = rig.Engine.Play(clip, new AudioPlayOptions { Priority = priority });
                    if (!rig.Engine.IsPlaying(handle))
                    {
                        expected.Add(Finished(handle, AudioFinishReason.Rejected, time));
                        return;
                    }

                    // The play has stolen a voice if one that played before it doesn't any more.
                    foreach (Voice stolen in before.Where(voice => !rig.Engine.IsPlaying(voice.Handle)))
                    {
                        expected.Add(Finished(stolen.Handle, AudioFinishReason.Stolen, time));
                        _ = voices.Remove(stolen);
                    }

                    voices.Add(new Voice(handle, clip.FrameCount));
                }

                void Update()
                {
                    rig.Engine.Update();
                    voices.ForEach(voice => (voice.IsPublished, voice.StopIsPublished) = (true, voice.IsStopped));
                    expected.AddRange(voices.Where(voice => voice.End is not null).Select(voice => voice.End!.Value));
                    _ = voices.RemoveAll(voice => voice.End is not null);
                    Assert.Equal(expected.OrderBy(Order), rig.Engine.Events.ToArray().OrderBy(Order));
                    expected.ForEach(e => reasons[e.Reason] = reasons.GetValueOrDefault(e.Reason) + 1);
                    expected.Clear();
                }

                static (uint Slot, uint Generation) Order(AudioEvent e) => (e.Voice.Value.Index, e.Voice.Value.Generation);
            },
            iter: 300,
            threads: 1);

        Assert.All(
            (AudioFinishReason[])[AudioFinishReason.Ended, AudioFinishReason.Stopped, AudioFinishReason.Stolen, AudioFinishReason.Rejected],
            reason => Assert.True(reasons.GetValueOrDefault(reason) > 300, $"Only {reasons.GetValueOrDefault(reason)} voices were {reason}."));
    }

    private static AudioVoice Play(EngineRig rig, int frames) => rig.Engine.Play(rig.Clip(frames), new AudioPlayOptions());

    // Ends a voice in the mixer's place.
    private static void Finish(EngineRig rig, AudioVoice voice, long frame)
    {
        rig.Engine.Sources.Finish(rig.SourceOf(voice));
        rig.Engine.ReportVoice(voice.Value, AudioVoiceState.Finished, AudioFinishReason.Ended, frame);
    }

    private static AudioEvent Ended(AudioVoice voice, long frame) => Finished(voice, AudioFinishReason.Ended, frame);

    private static AudioEvent Finished(AudioVoice voice, AudioFinishReason reason, long frame) =>
        new(AudioEventKind.VoiceFinished, voice, reason, new AudioTime(frame), null);

    /// <summary>A voice of the model, which starts with the first block that knows of it.</summary>
    private sealed class Voice(AudioVoice handle, long frames)
    {
        private long? _start;
        private long? _stop;

        public AudioVoice Handle { get; } = handle;

        public bool IsStopped { get; set; }

        /// <summary>Whether the mixer has been told of the play, and of the stop.</summary>
        public bool IsPublished { get; set; }

        public bool StopIsPublished { get; set; }

        /// <summary>Its event, once a block has ended it.</summary>
        public AudioEvent? End { get; private set; }

        public void Mix(long block)
        {
            if (!IsPublished || End is not null)
            {
                return;
            }

            // A stop fades over 240 frames, unless it comes with the play: then the voice is never heard.
            _start ??= block;
            if (StopIsPublished)
            {
                _stop ??= block;
            }

            long silent = _stop is null ? long.MaxValue : _stop == _start ? block : _stop.Value + 240;
            long end = Math.Min(_start.Value + frames, silent);
            if (end <= block + BlockFrames)
            {
                End = Finished(Handle, _stop is null ? AudioFinishReason.Ended : AudioFinishReason.Stopped, end);
            }
        }
    }
}
