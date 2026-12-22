using System;
using System.Diagnostics;
using System.Threading;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// The engine's mixer: takes the published play commands and renders their clips into stereo blocks, each voice from
/// exactly the frame it was asked to start at (docs/design/audio.md section 3).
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
/// What it doesn't do yet: every command but <see cref="AudioCommandKind.Play"/> is taken and dropped, and so are a play's
/// pitch, fade-in and paused flag. A clip advances one of its frames per output frame, whatever its rate. The voices add
/// up straight into the output, which isn't clamped.
/// </para>
/// <para>
/// Threading: <see cref="Render"/> runs on the audio thread, one call at a time, and is the command ring's one consumer.
/// The owner thread creates the mixer, reads <see cref="NextFrame"/>, and disposes it once no call can come any more.
/// </para>
/// <para>
/// Memory: one 64-byte aligned block from the allocator, the last rendered block followed by a <see cref="MixVoice"/> per
/// voice slot. Only the constructor allocates.
/// </para>
/// </remarks>
internal sealed unsafe class Mixer : IAudioRenderer, IDisposable
{
    /// <summary>The frames in one block: 5.3 ms at 48 kHz.</summary>
    internal const int BlockFrames = 256;

    private const int Channels = 2;
    private const int BlockSamples = BlockFrames * Channels;
    private const nuint BlockAlignment = 64;

    private readonly NativeRing<AudioCommand> _commands;
    private readonly VoiceTable _table;
    private readonly INativeAllocator _allocator;
    private float* _memory;
    private int _unread;
    private long _nextFrame;

    /// <summary>Creates a mixer at frame 0, with no voice.</summary>
    /// <param name="commands">The ring the play commands come from; borrowed.</param>
    /// <param name="table">What the voices play, and where the mixer reports on them; borrowed.</param>
    /// <param name="allocator">Where the mixer's memory comes from; it must outlive the mixer.</param>
    /// <exception cref="OutOfMemoryException">The allocator failed.</exception>
    internal Mixer(NativeRing<AudioCommand> commands, VoiceTable table, INativeAllocator allocator)
    {
        _commands = commands;
        _table = table;
        _allocator = allocator;

        // Sound: the size is a whole block of samples and one record per slot, and Allocate never returns null. The
        // samples take a multiple of 64 bytes, so the records after them are aligned too. Clear leaves no voice in any slot.
        _memory = (float*)allocator.Allocate((nuint)((BlockSamples * sizeof(float)) + (table.Slots * sizeof(MixVoice))), BlockAlignment);
        Voices.Clear();
    }

    /// <summary>Gets the first frame of the next block, which is the number of frames mixed so far. Any thread.</summary>
    /// <value>A multiple of <see cref="BlockFrames"/>, read with acquire semantics.</value>
    internal AudioTime NextFrame => new(Volatile.Read(ref _nextFrame));

    /// <summary>Gets the number of plays whose start frame had passed when the mixer took them. Audio thread only.</summary>
    internal long LateStarts { get; private set; }

    // Sound, both: _memory is live until Dispose, after which no member is used, and holds a block of samples, then
    // Slots records.
    private Span<float> Block => new(_memory, BlockSamples);

    private Span<MixVoice> Voices => new(_memory + BlockSamples, _table.Slots);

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
            if (command.Kind == AudioCommandKind.Play)
            {
                Play(in command, blockStart);
            }
        }

        Block.Clear();
        foreach (ref MixVoice voice in Voices)
        {
            if (!voice.Voice.IsNull)
            {
                Mix(ref voice, blockStart);
            }
        }

        _unread = BlockSamples;
        Volatile.Write(ref _nextFrame, blockStart + BlockFrames);
    }

    // Copies all the voice needs, so the entry isn't read again. The voice's reference keeps the clip's samples alive
    // until it is reported finished.
    private void Play(in AudioCommand command, long blockStart)
    {
        ref readonly VoiceEntry entry = ref _table[command.Voice];
        ref MixVoice voice = ref Voices[(int)command.Voice.Index];
        AudioClip? clip = entry.Clip;
        Debug.Assert(clip is not null, "The owner thread fills in the entry before it queues the play command.");
        Debug.Assert(voice.Voice.IsNull, "The owner thread reuses a slot only once its voice was reported finished.");
        int channels = clip.Format.Channels;
        (float left, float right) = PanGains(channels, BitConverter.UInt32BitsToSingle(command.Parameters[AudioCommand.PanWord]));
        float volume = BitConverter.UInt32BitsToSingle(command.Parameters[AudioCommand.VolumeWord]);
        voice = new MixVoice
        {
            Voice = command.Voice,
            Samples = clip.SampleData,
            Format = clip.SampleFormat,
            Channels = channels,
            FrameCount = clip.FrameCount,
            LoopStartFrame = entry.LoopStartFrame,
            LoopsLeft = entry.Loops,
            Position = entry.StartFrame,
            StartAt = Math.Max(command.Frame, blockStart),
            LeftGain = volume * left,
            RightGain = volume * right,
        };
        if (command.Frame > 0 && command.Frame < blockStart)
        {
            LateStarts++;
            if (!voice.Advance(blockStart - command.Frame))
            {
                Finish(ref voice);
            }
        }
    }

    // Adds a voice's part of the block, and reports when it starts and when it has ended.
    private void Mix(ref MixVoice voice, long blockStart)
    {
        long wait = voice.StartAt - blockStart;
        if (wait >= BlockFrames)
        {
            return;
        }

        int done = 0;
        if (wait >= 0)
        {
            done = (int)wait;
            _table.Report(voice.Voice, AudioVoiceState.Playing, AudioFinishReason.None);
        }

        // Each turn plays up to the clip's end or the block's; a repeat goes on right behind the end.
        bool playing = true;
        while (playing && done < BlockFrames)
        {
            int count = (int)Math.Min(BlockFrames - done, voice.FrameCount - voice.Position);
            voice.AddTo(Block.Slice(done * Channels, count * Channels));
            done += count;
            playing = voice.Advance(count);
        }

        if (!playing)
        {
            Finish(ref voice);
        }
    }

    // The mixer is done with the clip before it reports: the owner thread may free the samples as soon as it reads that.
    private void Finish(ref MixVoice voice)
    {
        _table.Report(voice.Voice, AudioVoiceState.Finished, AudioFinishReason.Ended);
        voice = default;
    }

    // A mono clip pans with constant power (left^2 + right^2 is 1), a stereo one with a balance, which only turns a side
    // down. SinCosPi takes the angle in half turns: it gives exactly 0 and 1 at both ends, and the same on every OS.
    private static (float Left, float Right) PanGains(int channels, float pan)
    {
        if (channels == 1)
        {
            (double sin, double cos) = double.SinCosPi((pan + 1.0) / 4.0);
            return ((float)cos, (float)sin);
        }

        return (pan > 0f ? 1f - pan : 1f, pan < 0f ? 1f + pan : 1f);
    }
}
