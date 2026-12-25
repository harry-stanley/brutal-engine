using System;
using System.Diagnostics;
using System.Threading;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Streaming;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// The engine's mixer: takes the published commands and renders the voices' clips into stereo blocks, each voice from
/// exactly the frame it was asked to start at, and every change of a sounding voice as a ramp (docs/design/audio.md
/// section 3).
/// </summary>
/// <remarks>
/// <para>
/// Sound is made in blocks of <see cref="BlockFrames"/> frames. Commands are taken at the start of a block, and what a
/// call of <see cref="Render"/> doesn't use of its last block is kept for the next one, so block boundaries depend on the
/// frames asked for in total and never on how they were split into calls.
/// </para>
/// <para>
/// A play whose start frame has passed starts with the next block and skips the clip's late frames, through its repeats,
/// so it sounds as if it had started on time. A start at frame 0 or before is as soon as possible, and never late.
/// </para>
/// <para>
/// A clip plays at its own rate times the voice's pitch, whatever the output's rate (<see cref="Resampler"/>). Fades,
/// ramps and stops count output frames, at any pitch. A paused voice keeps its place to the fraction of a frame.
/// </para>
/// <para>
/// A change of volume, pan or pitch ramps over the block that takes it, to the last value it brings. A fade-in counts the
/// voice's own frames, those a late start skips included. Pausing and resuming ramp over 5 ms from the gain they find:
/// the clip plays on during the ramp down, then keeps its place. No ramp is needed where nothing is heard, so whatever
/// changes before the voice's first frame applies at once, and a pitch then counts for the frames a late start skips too.
/// A start frame that passes while the voice is paused isn't late: the voice starts with the block that takes the resume,
/// from its first frame.
/// </para>
/// <para>
/// A stream sounds as a clip of the same frames does. Its frames can only be read once and in order, so a turn of a voice
/// first copies those it needs out of the stream's ring, with the neighbours the resampler reads, and frees them behind
/// that, but for the one before the voice's place. A stream can't skip either: one that is late starts from its first
/// frame, with all of its fade-in. It isn't started before its ring holds 4,096 frames or all there are. When the ring
/// has too few for a block, the voice is silent behind them and goes on where it was once there are more. It ends behind
/// the last frame of its source, also when that has failed.
/// </para>
/// <para>
/// A stop fades out from exactly its frame, or from the next block when that has passed, and from the gain the fade-in or
/// an earlier fade-out has reached. Until its fade-out begins, a later stop replaces it; from then on, one counts only if
/// it ends sooner. A voice that makes no sound at that frame, or that a pause silences later, finishes without the rest.
/// </para>
/// <para>
/// A play for a slot that still has a voice has stolen the slot. The voice before it moves to a fade slot, where it fades
/// out over 5 ms from the gain it has, or sooner if its own fade-out ends sooner. It is dropped at once when it makes no
/// sound, and cut when no fade slot is free.
/// </para>
/// <para>
/// Each voice adds up on its bus, and the buses on the way to <c>master</c> and the output (<see cref="BusGraph"/>). There a
/// sample that is NaN or infinite becomes 0, and every other one is clamped to -1 to 1. A change of a bus's effect applies to
/// the whole of the block that takes it, and so does a new graph: its voices go on, those of a bus it hasn't got on
/// <c>master</c>.
/// </para>
/// <para>
/// Threading: <see cref="Render"/> runs on the audio thread, one call at a time, and is the command ring's one consumer.
/// The owner thread creates the mixer, reads <see cref="NextFrame"/>, and disposes it once no call can come any more.
/// </para>
/// <para>
/// Memory: one 64-byte aligned block from the allocator: the last rendered block, a second one for the voice at hand,
/// room for 9,000 stereo frames of a stream (72,000 bytes), and a <see cref="MixVoice"/> per voice slot and per fade
/// slot. Only the constructor allocates.
/// </para>
/// </remarks>
internal sealed unsafe class Mixer : IAudioRenderer, IDisposable
{
    /// <summary>The frames in one block: 5.3 ms at 48 kHz.</summary>
    internal const int BlockFrames = 256;

    /// <summary>The samples in one block, on both channels.</summary>
    internal const int BlockSamples = BlockFrames * Channels;

    private const int Channels = 2;
    private const nuint BlockAlignment = 64;

    // A block takes the most of a stream of 192,000 Hz at pitch 4 into 22,050 Hz: 34.83 frames for each of its own, so 8,882 to
    // the last one, up to 35 before the first one, which an empty ring can leave, and three for the resampler.
    private const int StreamFrames = 9_000;
    private const int StreamSamples = StreamFrames * Channels;

    // A quarter of a ring, so a stream doesn't start only to run dry at once.
    private const int StreamStartFrames = 4_096;

    private const int MinFadeSlots = 8;
    private const int VoicesPerFadeSlot = 4;

    // No fade is shorter than 1/200 s: 5 ms.
    private const int ShortestFadesPerSecond = 200;

    private readonly NativeRing<AudioCommand> _commands;
    private readonly NativeRing<AudioEventEntry> _events;
    private readonly VoiceTable _table;
    private readonly SourceTable _sources;
    private readonly EffectTable _effects;
    private BusGraph _buses;
    private readonly INativeAllocator _allocator;
    private readonly int _sampleRate;
    private readonly int _shortestFade;
    private readonly int _fadeSlots;
    private float* _memory;
    private int _fading;
    private int _unread;
    private long _nextFrame;

    /// <summary>Creates a mixer at frame 0, with no voice.</summary>
    /// <param name="commands">The ring the commands come from; borrowed.</param>
    /// <param name="events">Where it reports the underruns of streams, as the producer; borrowed.</param>
    /// <param name="table">Where the mixer reports on the voices; borrowed.</param>
    /// <param name="sources">What the voices play; borrowed.</param>
    /// <param name="effects">Where new effects and graphs come from and replaced ones go; borrowed.</param>
    /// <param name="buses">The buses they play on, until the mixer takes a new graph. The mixer doesn't dispose either.</param>
    /// <param name="sampleRate">The output's frames per second, by which the lengths of fades are counted.</param>
    /// <param name="allocator">Where the mixer's memory comes from; it must outlive the mixer.</param>
    /// <exception cref="OutOfMemoryException">The allocator failed.</exception>
    internal Mixer(
        NativeRing<AudioCommand> commands,
        NativeRing<AudioEventEntry> events,
        VoiceTable table,
        SourceTable sources,
        EffectTable effects,
        BusGraph buses,
        int sampleRate,
        INativeAllocator allocator)
    {
        _commands = commands;
        _events = events;
        _table = table;
        _sources = sources;
        _effects = effects;
        _buses = buses;
        _allocator = allocator;
        _sampleRate = sampleRate;
        _shortestFade = (sampleRate + ShortestFadesPerSecond - 1) / ShortestFadesPerSecond;

        _fadeSlots = FadeSlotsFor(table.Slots);

        // Sound: the size is two whole blocks of samples, the frames of a stream and one record per slot of both kinds, and
        // Allocate never returns null. The samples take a multiple of 64 bytes, so the records after them are aligned too.
        // Clear leaves no voice in any voice slot, and a fade slot is written before it's read.
        int records = (table.Slots + _fadeSlots) * sizeof(MixVoice);
        _memory = (float*)allocator.Allocate((nuint)((((2 * BlockSamples) + StreamSamples) * sizeof(float)) + records), BlockAlignment);
        Voices.Clear();
    }

    /// <summary>Gets the first frame of the next block, which is the number of frames mixed so far. Any thread.</summary>
    /// <value>A multiple of <see cref="BlockFrames"/>, read with acquire semantics.</value>
    internal AudioTime NextFrame => new(Volatile.Read(ref _nextFrame));

    /// <summary>
    /// Gets the number of plays whose start frame had passed when the mixer took them, those paused by then left out. Audio
    /// thread only.
    /// </summary>
    internal long LateStarts { get; private set; }

    /// <summary>
    /// Gets the number of blocks in which a playing stream's ring had too few frames, over all streams, stolen ones included.
    /// Audio thread only.
    /// </summary>
    internal long StreamUnderruns { get; private set; }

    /// <summary>Gets the graph in use. Audio thread; the owner thread only when no call of <see cref="Render"/> can come.</summary>
    internal BusGraph Buses => _buses;

    /// <summary>Gets the number of samples of the output that were NaN or infinite and became 0. Audio thread only.</summary>
    internal long NonFiniteSamples { get; private set; }

    // Sound, all five: _memory is live until Dispose, after which no member is used, and holds two blocks of samples, those of a
    // stream, then Slots records, then _fadeSlots. The second block and a stream's samples are written before they're read,
    // voice by voice.
    private Span<float> Block => new(_memory, BlockSamples);

    private Span<float> VoiceBlock => new(_memory + BlockSamples, BlockSamples);

    private Span<float> StreamBlock => new(_memory + (2 * BlockSamples), StreamSamples);

    private Span<MixVoice> Voices => new(_memory + (2 * BlockSamples) + StreamSamples, _table.Slots);

    // The first _fading of them have a voice.
    private Span<MixVoice> FadeSlots => new((MixVoice*)(_memory + (2 * BlockSamples) + StreamSamples) + _table.Slots, _fadeSlots);

    /// <summary>Gets the number of stolen voices that can fade out at once.</summary>
    /// <param name="voices">The number of voice slots.</param>
    internal static int FadeSlotsFor(int voices) => Math.Max(MinFadeSlots, voices / VoicesPerFadeSlot);

    /// <inheritdoc />
    /// <remarks>
    /// The mixer's format is stereo. Allocates nothing, takes no lock and doesn't throw. A length that isn't whole frames
    /// is a bug of the caller, which a debug build asserts; the odd sample is set to 0.
    /// </remarks>
    public void Render(Span<float> destination)
    {
        // Whole frames only: a half one would swap the sides of everything after it.
        int whole = destination.Length - (destination.Length % Channels);
        Debug.Assert(whole == destination.Length, "The device asks for whole stereo frames.");
        destination[whole..].Clear();
        destination = destination[..whole];
        while (!destination.IsEmpty)
        {
            if (_unread == 0)
            {
                RenderBlock();
            }

            ReadOnlySpan<float> unread = Block[^_unread..];
            int count = Math.Min(unread.Length, destination.Length);
            unread[..count].CopyTo(destination);
            destination = destination[count..];
            _unread -= count;
        }
    }

    /// <summary>Frees the mixer's memory. No call of <see cref="Render"/> may follow.</summary>
    public void Dispose()
    {
        // Sound: the memory came from this allocator; Free ignores the null left by an earlier Dispose.
        _allocator.Free(_memory);
        _memory = null;
    }

    private void RenderBlock()
    {
        long blockStart = _nextFrame;
        while (_commands.TryRead(out AudioCommand command))
        {
            if (command.Kind is AudioCommandKind.ConfigureEffect or AudioCommandKind.ReplaceEffect)
            {
                ChangeEffect(in command);
                continue;
            }

            if (command.Kind == AudioCommandKind.ReplaceGraph)
            {
                ReplaceGraph((int)command.Parameters[AudioCommand.EffectWord]);
                continue;
            }

            // A voice can finish before a command for it arrives, and its slot can have a new voice by then.
            ref MixVoice voice = ref Voices[(int)command.Voice.Index];
            if (command.Kind == AudioCommandKind.Play)
            {
                Play(ref voice, in command, blockStart);
            }
            else if (voice.Voice == command.Voice)
            {
                Change(ref voice, in command, blockStart);
            }
        }

        foreach (ref MixVoice voice in Voices)
        {
            if (!voice.Voice.IsNull)
            {
                Mix(ref voice, blockStart);
            }
        }

        // From the last one down: a voice that is done leaves its slot to the last one, which is mixed already.
        for (int i = _fading - 1; i >= 0; i--)
        {
            ref MixVoice voice = ref FadeSlots[i];
            Mix(ref voice, blockStart);
            if (voice.Voice.IsNull)
            {
                voice = FadeSlots[--_fading];
            }
        }

        Block.Clear();
        _buses.MixInto(Block);
        MakeSafe(Block);
        _unread = BlockSamples;
        Volatile.Write(ref _nextFrame, blockStart + BlockFrames);
    }

    private void ChangeEffect(in AudioCommand command)
    {
        int bus = (int)command.Parameters[AudioCommand.BusWord];
        int slot = (int)command.Parameters[AudioCommand.EffectSlotWord];
        if (command.Kind == AudioCommandKind.ConfigureEffect)
        {
            _buses.Configure(bus, slot, command.GetEffectSettings());
            return;
        }

        // The replaced effect goes where the new one was, and only then may the owner thread look there.
        int place = (int)command.Parameters[AudioCommand.EffectWord];
        _buses.Replace(bus, slot, ref _effects[place]);
        _effects.Finish(place);
    }

    // Between two blocks no bus has any sound yet, so nothing but the voices, the gains and the effects has to move. The new
    // graph takes them from the one before, which is in the place by then: only after that may the owner thread look there.
    private void ReplaceGraph(int place)
    {
        ref BusGraph? graph = ref _effects.GraphAt(place);
        Debug.Assert(graph is not null, "The owner thread puts the graph in its place before it queues the command.");
        (_buses, graph) = (graph, _buses);
        _buses.TakeOver(graph);
        foreach (ref MixVoice voice in Voices)
        {
            voice.Bus = voice.Voice.IsNull ? 0 : _buses.SlotOf(voice.Bus);
        }

        foreach (ref MixVoice voice in FadeSlots[.._fading])
        {
            voice.Bus = _buses.SlotOf(voice.Bus);
        }

        _effects.Finish(place);
    }

    // A device gets nothing but finite samples from -1 to 1, however loud the clips and volumes are.
    private void MakeSafe(Span<float> output)
    {
        for (int i = 0; i < output.Length; i++)
        {
            float sample = output[i];
            if (!float.IsFinite(sample))
            {
                sample = 0f;
                NonFiniteSamples++;
            }

            output[i] = Math.Clamp(sample, -1f, 1f);
        }
    }

    // Copies all the voice needs, so only the ring of a stream is read again from the source. Its reference keeps the clip's
    // samples alive, and it the ring, until the mixer marks it done.
    private void Play(ref MixVoice voice, in AudioCommand command, long blockStart)
    {
        int place = (int)command.Parameters[AudioCommand.SourceWord];
        ref readonly VoiceSource source = ref _sources[place];
        Debug.Assert(
            (source.Clip is null) != (source.Ring is null) && source.Voice == command.Voice,
            "The owner thread fills in the source before it queues the play.");
        if (!voice.Voice.IsNull)
        {
            GiveWay(ref voice, blockStart);
        }

        float fadeIn = command.GetParameter(AudioCommand.FadeWord);
        voice = new MixVoice
        {
            Voice = command.Voice,
            Source = place,
            Bus = source.Bus,
            StartAt = Math.Max(command.Frame, 0),
            StopAt = long.MaxValue,
            EndReason = AudioFinishReason.Ended,
            Reported = AudioVoiceState.Pending,
            Volume = command.GetParameter(AudioCommand.VolumeWord),
            Pitch = command.GetParameter(AudioCommand.PitchWord),
            Pan = command.GetParameter(AudioCommand.PanWord),
            Fade = fadeIn > 0f ? new GainRamp(0f).To(1f, FadeFrames(fadeIn)) : new GainRamp(1f),
        };
        if (source.Clip is AudioClip clip)
        {
            voice.Samples = clip.SampleData;
            voice.Format = clip.SampleFormat;
            voice.Channels = clip.Format.Channels;
            voice.SampleCount = (int)clip.SampleCount;
            voice.SampleRate = clip.Format.SampleRate;
            voice.Cursor = new ClipCursor(clip.FrameCount, source.StartFrame, source.LoopStartFrame, source.Loops);
        }
        else
        {
            // The rest is known once the source has started: IsReady.
            voice.IsStream = true;
            voice.Samples = _memory + (2 * BlockSamples);
            voice.Format = AudioSampleFormat.Float32;
        }

        ChangeSides(ref voice);
        ChangePitch(ref voice);
        ChangePause(ref voice, in command, blockStart);
    }

    // Whether a voice can begin. A stream can once its ring has enough, or its source has no more to give, also because it
    // couldn't start. It takes its format then.
    private bool IsReady(ref MixVoice voice)
    {
        if (voice.IsStream && !voice.HasStarted)
        {
            StreamRing ring = _sources[voice.Source].Ring!;
            StreamState state = ring.Look(out int there);
            if (state == StreamState.Waiting || (state == StreamState.Running && there < StreamStartFrames))
            {
                return false;
            }

            (voice.SampleRate, voice.Channels) = ring.Format;
            ChangeSides(ref voice);
            ChangePitch(ref voice);
        }

        return true;
    }

    // Counts a block in which a stream was starved, and tells the owner thread of the first one of a gap. The event is
    // published at once, so that it is there before the voice's end can be. The owner thread leaves out that of a stolen
    // voice.
    private void Starve(ref MixVoice voice, long frame)
    {
        StreamUnderruns++;
        if (voice.IsStarved)
        {
            return;
        }

        if (_events.TryWrite(new AudioEventEntry { Kind = (int)AudioEventKind.StreamUnderrun, Voice = voice.Voice, Frame = frame }))
        {
            _events.Publish();
        }
        else
        {
            _events.RecordDrop();
        }
    }

    // Copies the frames of a stream that the next output frames need. Returns how many output frames they are enough for: fewer
    // than asked for when the ring has no more, or when the stream ends before that.
    private int CopyFrames(ref MixVoice voice, StreamRing ring, int count, int blockFrame)
    {
        StreamState state = ring.Look(out int there);
        bool isLast = state is StreamState.Ended or StreamState.Failed;
        voice.EndReason = state == StreamState.Failed ? AudioFinishReason.Failed : AudioFinishReason.Ended;
        voice.Cursor = voice.Cursor.In(0, isLast ? there : int.MaxValue);
        ClipCursor cursor = voice.Cursor;
        int needed = 0;
        int frames = 0;
        for (; frames < count && !cursor.HasEnded; frames++)
        {
            // Between two frames the resampler reads two more of them, or silence behind the stream's end. A place on a frame
            // behind such a one needs fewer.
            int next = (int)cursor.Frame + (cursor.Fraction == 0 ? 1 : 3);
            if (next > there && !isLast)
            {
                break;
            }

            needed = Math.Max(needed, Math.Min(next, there));
            cursor.Advance(voice.Step.At(blockFrame + frames));
        }

        voice.SampleCount = ring.Copy(StreamBlock[..(needed * voice.Channels)]) * voice.Channels;
        return frames;
    }

    // Frees the frames that the voice has passed, but for the one before its place.
    private static void TakeFrames(ref MixVoice voice, StreamRing ring)
    {
        _ = ring.Look(out int there);
        int passed = (int)Math.Clamp(voice.Cursor.Frame - 1, 0, there);
        ring.Take(passed);
        voice.Cursor = voice.Cursor.In(passed, int.MaxValue);
    }

    // The voice's slot goes to another one, whose record the caller writes over this one.
    private void GiveWay(ref MixVoice voice, long blockStart)
    {
        if (!voice.IsHeard || _fading == _fadeSlots)
        {
            _sources.Finish(voice.Source);
            return;
        }

        voice.IsStolen = true;
        Stop(ref voice, blockStart, _shortestFade, AudioFinishReason.Stolen);
        FadeSlots[_fading++] = voice;
    }

    private void Change(ref MixVoice voice, in AudioCommand command, long blockStart)
    {
        switch (command.Kind)
        {
            case AudioCommandKind.Stop:
                Stop(ref voice, in command, blockStart);
                break;
            case AudioCommandKind.SetPaused:
                ChangePause(ref voice, in command, blockStart);
                break;
            case AudioCommandKind.SetVolume:
                voice.Volume = command.GetParameter(AudioCommand.VolumeWord);
                ChangeSides(ref voice);
                break;
            case AudioCommandKind.SetPan:
                voice.Pan = command.GetParameter(AudioCommand.PanWord);
                ChangeSides(ref voice);
                break;
            case AudioCommandKind.SetPitch:
                voice.Pitch = command.GetParameter(AudioCommand.PitchWord);
                ChangePitch(ref voice);
                break;
            default:
                break;
        }
    }

    private void Stop(ref MixVoice voice, in AudioCommand command, long blockStart)
    {
        // Low enough for the sums that follow, and no voice gets that far.
        int frames = FadeFrames(command.GetParameter(AudioCommand.FadeWord));
        long at = Math.Clamp(command.Frame, blockStart, long.MaxValue - frames);
        uint reason = command.Parameters[AudioCommand.ReasonWord];
        Stop(ref voice, at, frames, reason == 0 ? AudioFinishReason.Stopped : (AudioFinishReason)reason);
    }

    // A disposed clip's stop holds like a fade-out that has begun: the clip's memory waits for the voice, so no later stop
    // of the block can put it off.
    private static void Stop(ref MixVoice voice, long at, int frames, AudioFinishReason reason)
    {
        if ((voice.IsStopping || voice.StopReason == AudioFinishReason.ClipDisposed) && at + frames >= voice.StopAt + voice.StopFrames)
        {
            return;
        }

        voice.StopAt = at;
        voice.StopFrames = frames;
        voice.StopReason = reason;
    }

    private static void ChangeSides(ref MixVoice voice)
    {
        (float left, float right) = PanGains(voice.Channels, voice.Pan);
        voice.Change(ref voice.Left, voice.Volume * left, BlockFrames);
        voice.Change(ref voice.Right, voice.Volume * right, BlockFrames);
    }

    private void ChangePitch(ref MixVoice voice) => voice.ChangeStep(Resampler.Step(voice.SampleRate, _sampleRate, voice.Pitch));

    // Only a change starts a ramp: asked again and again to pause, a voice still falls silent. A pause that finds the voice
    // silent, right behind a resume in the same block, has nothing to ramp down, so the clip doesn't move.
    private void ChangePause(ref MixVoice voice, in AudioCommand command, long blockStart)
    {
        bool paused = command.Parameters[AudioCommand.PausedWord] != 0;
        if (voice.IsPaused && !paused && voice.StartAt < blockStart)
        {
            // It passed during the pause, so the voice isn't late.
            voice.StartAt = 0;
        }

        if (paused != voice.IsPaused || !voice.HasStarted)
        {
            voice.IsPaused = paused;
            voice.Change(ref voice.Pause, paused ? 0f : 1f, paused && voice.Pause.Current == 0f ? 0 : _shortestFade);
        }
    }

    // Adds a voice's part of the block to its bus, and reports its state when that has changed.
    private void Mix(ref MixVoice voice, long blockStart)
    {
        // A late start is known only here, with all of the block's commands taken: one behind the play can have paused it, or
        // changed the speed it starts with. A stream loses nothing by it.
        long startAt = IsReady(ref voice) ? voice.StartAt : blockStart + BlockFrames;
        if (!voice.HasStarted && !voice.IsPaused && startAt > 0 && startAt < blockStart)
        {
            LateStarts++;
            if (!voice.IsStream)
            {
                voice.Skip(blockStart - startAt);
                if (voice.Cursor.HasEnded)
                {
                    Finish(ref voice, blockStart);
                    return;
                }
            }
        }

        // Each turn goes up to the frame where something changes: the voice's start or stop, the silence of a pause or the
        // block's end. The clip's repeats go on inside a turn, and its end cuts one short.
        bool hasPlayed = false;
        bool isStarved = false;
        for (int done = 0; done < BlockFrames;)
        {
            long now = blockStart + done;
            if (now == voice.StopAt && !voice.FadeOut())
            {
                Finish(ref voice, now);
                return;
            }

            long count = Math.Min(BlockFrames - done, voice.StopAt > now ? voice.StopAt - now : BlockFrames);
            if (now < startAt)
            {
                count = Math.Min(count, startAt - now);
            }
            else if (!voice.IsHeld)
            {
                voice.HasStarted = true;
                count = Math.Min(count, voice.FramesInARow);
                StreamRing? ring = voice.IsStream ? _sources[voice.Source].Ring : null;
                int frames = ring is null ? (int)count : CopyFrames(ref voice, ring, (int)count, done);
                ClipCursor start = voice.Cursor;
                voice.AddTo(_buses.Open(voice.Bus).Slice(done * Channels, (int)count * Channels), VoiceBlock[..(frames * Channels)], done);
                hasPlayed = true;
                if (frames < count && !voice.Cursor.HasEnded && !isStarved)
                {
                    isStarved = true;
                    Starve(ref voice, now + frames);
                }

                if (voice.Cursor.HasEnded || voice.HasFadedOut)
                {
                    // A turn isn't cut where a fade-out ends: the voice goes on without a sound, and its clip can end there too.
                    long end = now + (voice.Cursor.HasEnded ? FramesToEnd(start, voice.Step, done) : count);
                    Finish(ref voice, voice.IsStopping ? Math.Min(end, voice.StopAt + voice.StopFrames) : end);
                    return;
                }

                if (ring is not null)
                {
                    TakeFrames(ref voice, ring);
                }
            }

            done += (int)count;
        }

        // A pause doesn't end a gap.
        voice.IsStarved = hasPlayed ? isStarved : voice.IsStarved;
        voice.Left.Advance(BlockFrames);
        voice.Right.Advance(BlockFrames);
        voice.Step = new StepRamp(voice.Step.Last);
        if (voice.State != voice.Reported && !voice.IsStolen)
        {
            voice.Reported = voice.State;
            _table.Report(voice.Voice, voice.State, AudioFinishReason.None);
        }
    }

    // How many frames a clip has played from a place to its end, by the steps that have just taken it there: a block's at most.
    private static int FramesToEnd(ClipCursor cursor, StepRamp step, int blockFrame)
    {
        int frames = 0;
        for (; !cursor.HasEnded; frames++)
        {
            cursor.Advance(step.At(blockFrame + frames));
        }

        return frames;
    }

    // The frame is the first one without the voice. Nothing reads the clip or the ring behind the done word: the owner thread may
    // free them as soon as it sees that. The report comes second, so whoever reads it finds the source done too.
    private void Finish(ref MixVoice voice, long frame)
    {
        _sources.Finish(voice.Source);
        if (!voice.IsStolen)
        {
            _table.Report(voice.Voice, AudioVoiceState.Finished, voice.IsStopping ? voice.StopReason : voice.EndReason, frame);
        }

        voice = default;
    }

    /// <summary>Gets what each side of a stereo sound, a clip's or a bus's, is turned down to.</summary>
    /// <param name="pan">Its pan, from -1 to 1.</param>
    internal static (float Left, float Right) Balance(float pan) => (pan > 0f ? 1f - pan : 1f, pan < 0f ? 1f + pan : 1f);

    private int FadeFrames(float seconds) =>
        Math.Max(_shortestFade, (int)Math.Round((double)seconds * _sampleRate, MidpointRounding.AwayFromZero));

    // A mono clip pans with constant power (left^2 + right^2 is 1), a stereo one with a balance, which only turns a side
    // down. SinCosPi takes the angle in half turns: it gives exactly 0 and 1 at both ends, and the same on every OS.
    private static (float Left, float Right) PanGains(int channels, float pan)
    {
        if (channels == 1)
        {
            (double sin, double cos) = double.SinCosPi((pan + 1.0) / 4.0);
            return ((float)cos, (float)sin);
        }

        return Balance(pan);
    }
}
