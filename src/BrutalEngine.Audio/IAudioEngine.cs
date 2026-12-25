using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Numerics;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Core;

namespace BrutalEngine.Audio;

/// <summary>
/// The game's audio engine: what the game and the Runtime hold to play sound (docs/design/audio.md section 1, "The
/// engine"). <see cref="AudioEngine"/> is the engine's own mixer behind it.
/// </summary>
/// <remarks>
/// <para>
/// Threading: every member, <see cref="IDisposable.Dispose"/> included, may be called only on the owner thread, the
/// thread that created the engine; a call from any other thread throws <see cref="Core.WrongThreadException"/> naming
/// the member, before any other check.
/// </para>
/// <para>
/// Custom effects: while <see cref="ApplySetup"/> runs a factory or an effect's <see cref="IAudioEffect.Prepare"/>, every
/// member, <see cref="IDisposable.Dispose"/> included, throws <see cref="InvalidOperationException"/> naming the member.
/// </para>
/// <para>
/// Voices: a voice ends on the mixer's side whenever its sound does, which a game can't predict, so a call on a voice that
/// has finished isn't an error. The calls that change a voice return <see langword="false"/> and do nothing when
/// <see cref="IsPlaying"/> is false for it: it has finished, or is <c>default(AudioVoice)</c>. A value out of range is an
/// error whatever the voice's state: it throws <see cref="ArgumentOutOfRangeException"/> and changes nothing. A handle
/// carries no engine: one that another engine issued is a finished voice here or, if a live voice of this engine has the
/// same slot and generation, that voice.
/// </para>
/// <para>
/// Buses: a bus doesn't end by itself, so a call with a handle that names no bus of this engine is an error and throws
/// <see cref="Core.StaleHandleException"/>. One that another engine issued names the bus of this engine with the same slot
/// and generation, if there is one.
/// </para>
/// <para>
/// Nothing a call asks for reaches the mixer before the next <see cref="Update"/>.
/// </para>
/// </remarks>
public interface IAudioEngine : IDisposable
{
    /// <summary>Gets the mixer's output format: 32-bit float samples, 2 channels, at the engine's rate.</summary>
    /// <value>The output format; its <see cref="AudioFormat.SampleRate"/> is in frames per second.</value>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public AudioFormat OutputFormat { get; }

    /// <summary>
    /// Gets the frames mixed so far, as the last <see cref="Update"/> read them: the first frame of the mixer's timeline
    /// that no sound has been made for yet.
    /// </summary>
    /// <value>
    /// <see cref="AudioTime.Immediate"/> before the mixer has run. It only grows, in whole blocks of the mixer, and between
    /// two updates it doesn't change. A sound played from now on can't start on a frame before it.
    /// </value>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public AudioTime Time { get; }

    /// <summary>
    /// Gets what has happened, as the last <see cref="Update"/> collected it: one event for each voice that has finished since
    /// the update before, with the reason and the frame. A rejected play and a stolen voice give one too. A stream that runs dry
    /// or fails gives one of its own, before the end of its voice.
    /// </summary>
    /// <value>
    /// The events in the order the engine found them: first what a play found or ended, in the order of the
    /// calls, then what the update found. What an update that threw had found comes before them. That needn't be the
    /// order of their times. It stays the same until the next update, and is empty before the first one, after one that
    /// found nothing and after one that threw.
    /// </value>
    /// <remarks>
    /// Read it once behind every update, and each event is seen once: an update that throws keeps what it had collected for the
    /// next one. An engine has room for a limited number of events between two updates and drops those that come later, so don't
    /// build on them alone: <see cref="IsPlaying"/> and <see cref="GetState"/> are right in any case. An update that an
    /// effect's <c>Dispose</c> calls inside another one shows no events: the outer one brings them. Reading it
    /// allocates nothing.
    /// </remarks>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public ReadOnlySpan<AudioEvent> Events { get; }

    /// <summary>Gets the <c>master</c> bus, which every other bus leads to and which feeds the output.</summary>
    /// <value>The bus that <see cref="GetBus"/> returns for <c>master</c>.</value>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public AudioBus Master { get; }

    /// <summary>
    /// Gets the mixer setup with every change of <see cref="SetBusEffect"/>, as soon as that returns: the mixer gets to it later.
    /// </summary>
    /// <value>
    /// The object the engine was last given, at its creation or by <see cref="ApplySetup"/>, until an effect changes, then a
    /// new one: a valid setup, in which only the effects of the changed buses differ, each at its slot, with
    /// <see cref="AudioEffectKind.None"/> in an empty slot before another effect. A built-in bus the given setup left out is
    /// added at the end when it is changed. Between two changes every read returns the same object; the first read after a
    /// change allocates it.
    /// </value>
    /// <remarks>
    /// It holds the lists of the setup the engine was given: change none of them afterwards, or this shows what isn't played.
    /// </remarks>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public AudioMixerSetup Setup { get; }

    /// <summary>
    /// Hands the calls made since the last update to the mixer, together and in the order they were made, then lets go of
    /// the voices that have finished: their slots are free for new voices, and their clips are no longer referenced. A stolen
    /// voice reads finished at once, but its clip stays referenced until the mixer is done with its fade: the first update
    /// after that lets go of it, unless a play already has. Then the stream thread disposes the source of a stream, and the
    /// first update that finds it disposed frees the stream's memory, again unless a play already has. <see cref="Events"/>
    /// then lists what ended. The update also disposes the effects that <see cref="SetBusEffect"/> replaced, and the buses and effects
    /// that <see cref="ApplySetup"/> replaced, once the mixer has let go of them.
    /// </summary>
    /// <remarks>
    /// Call it once per frame. Calls that don't fit the mixer's queue wait, in order, for a later update; none is lost. A
    /// voice whose clip was disposed since the last update is stopped here, over 5 ms.
    /// </remarks>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="OutOfMemoryException">
    /// The stops of disposed clips were more than the queue holds, and it couldn't grow. The calls made before are handed to
    /// the mixer all the same. The next update stops the voices that are left, and until then the finished voices keep
    /// their slots and clips, and <see cref="Time"/> stays as it was. Or a custom effect threw, and a sink of the logger had no
    /// memory left for that: the update is done all the same, and the next one logs it. In both cases <see cref="Events"/> is
    /// empty, and the next update brings the events.
    /// </exception>
    public void Update();

    /// <summary>Plays <paramref name="clip"/> on a new voice, from the next <see cref="Update"/> on.</summary>
    /// <param name="clip">
    /// The clip, which any number of voices can play at once. The caller still owns it. Each voice holds its own reference
    /// on the clip's samples until the mixer is done with them and an <see cref="Update"/>, or a play that finds every voice
    /// in use, has seen that; or until the engine's disposal. So disposing the clip while it plays is safe: the next
    /// <see cref="Update"/> stops its voices with a fade of 5 ms (<see cref="AudioFinishReason.ClipDisposed"/>), and its
    /// samples are freed with the last reference.
    /// </param>
    /// <param name="options">
    /// How to play it; start from <c>new AudioPlayOptions()</c>. <see cref="AudioPlayOptions.Scope"/> is neither checked nor
    /// used yet.
    /// </param>
    /// <returns>
    /// The voice, never <c>default(AudioVoice)</c>. A rejected one is <see cref="AudioVoiceState.Finished"/> from the start:
    /// nothing was queued, and the clip isn't referenced.
    /// </returns>
    /// <remarks>
    /// <para>
    /// When all <see cref="AudioEngineOptions.MaxVoices"/> are in use, a voice that has finished since the last
    /// <see cref="Update"/> makes room first. Otherwise the new voice steals the slot of the live voice with the lowest
    /// <see cref="AudioPlayOptions.Priority"/>, the one played first among equals, whether that one has started or not. The
    /// stolen voice is <see cref="AudioVoiceState.Finished"/> at once, and what is heard of it fades out over 5 ms from the
    /// block of the mixer that takes the new voice, or is cut when too many others are fading out. When every live voice has
    /// a higher priority, the new one is rejected; so it is when the mixer has fallen behind and still has to finish as many
    /// stolen voices as <see cref="AudioEngineOptions.MaxVoices"/> and a quarter of that, at least 8, together: 80 with the
    /// default of 64. Streams that are over count among those until their sources are disposed.
    /// </para>
    /// <para>
    /// The checks run in the order the exceptions are listed, before anything changes: a call that throws leaves no voice,
    /// no reference on the clip and nothing queued, and steals nothing.
    /// </para>
    /// </remarks>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="clip"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="clip"/> is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// An option is outside the range its docs give, or is NaN; or <see cref="AudioPlayOptions.LoopStartFrame"/>, then
    /// <see cref="AudioPlayOptions.StartFrame"/>, isn't less than <see cref="AudioClip.FrameCount"/>. The message names the
    /// option.
    /// </exception>
    /// <exception cref="Core.StaleHandleException">
    /// <see cref="AudioPlayOptions.Bus"/> names no bus of this engine. None at all isn't an error, but <c>sfx</c>.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The call was one more than the queue holds, and it couldn't grow.</exception>
    public AudioVoice Play(AudioClip clip, in AudioPlayOptions options);

    /// <summary>
    /// Plays a stream on a new voice, from the next <see cref="Update"/> on: as a clip of the same frames would sound, read a
    /// little ahead by a thread of the engine.
    /// </summary>
    /// <param name="source">
    /// The source, which plays once. It is the engine's when this returns, and the engine disposes it: on its stream thread when
    /// the voice is over and an <see cref="Update"/>, or a play that needs room, has seen that, at the latest in the engine's
    /// own disposal; or at once, on this thread and without any other call, when the voice is rejected. If this throws, the
    /// source is still the caller's.
    /// </param>
    /// <param name="options">
    /// How to play it; start from <c>new AudioPlayOptions()</c>. The source is given <see cref="AudioPlayOptions.StartFrame"/>,
    /// <see cref="AudioPlayOptions.Loops"/> and <see cref="AudioPlayOptions.LoopStartFrame"/>, and makes the whole sequence
    /// itself. <see cref="AudioPlayOptions.Scope"/> is neither checked nor used yet.
    /// </param>
    /// <returns>
    /// The voice, never <c>default(AudioVoice)</c>. A rejected one is <see cref="AudioVoiceState.Finished"/> from the start.
    /// </returns>
    /// <remarks>
    /// <para>
    /// The voice starts once the stream thread has read 4,096 frames, or all there are; <see cref="AudioPlayOptions.StartPaused"/>
    /// lets it read ahead of a start that has to be on time. A stream that is late, for that reason or because its
    /// <see cref="AudioPlayOptions.StartAt"/> had passed, skips nothing: it starts with its first frame and with all of its
    /// fade-in. When the source is too slow later on, the voice is silent until there are more frames, and goes on where it was;
    /// an event of the kind <see cref="AudioEventKind.StreamUnderrun"/> tells of each such gap.
    /// </para>
    /// <para>
    /// The voice finishes as <see cref="AudioFinishReason.Ended"/> behind the source's last frame. When the source fails, it
    /// plays the frames given before that and finishes as <see cref="AudioFinishReason.Failed"/>, and an event of the kind
    /// <see cref="AudioEventKind.StreamFailed"/> has the error, unless the voice is gone by then or too many events wait. A
    /// voice that fades out after a stop finishes for the stop's reason in any case.
    /// </para>
    /// <para>
    /// <see cref="AudioEngineOptions.MaxStreams"/> streams fit, whatever their priority: one more is rejected, because even a
    /// stolen stream fades out first. A stream counts until its source is disposed and an <see cref="Update"/>, or a play that
    /// finds no room, has seen that. For the voice itself the same holds as for a clip's, and a clip and a stream can take the slot
    /// of either.
    /// </para>
    /// <para>
    /// Allocates the stream's memory, 128 KiB, and the first call starts the thread. The checks run in the order the
    /// exceptions are listed, before anything changes: a call that throws leaves no voice and nothing queued, steals nothing and
    /// has called no member of the source. An exception from the disposal of a rejected source is logged at <c>Error</c>.
    /// </para>
    /// </remarks>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// This engine already plays <paramref name="source"/>, or its voice is over and it isn't disposed yet. Or
    /// <see cref="OpenStream"/> of another engine made it: only that one can play it.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// An option is outside the range its docs give, or is NaN; the message names it. Only the source can check the two frames
    /// against its length, and fails when they are outside.
    /// </exception>
    /// <exception cref="Core.StaleHandleException">
    /// <see cref="AudioPlayOptions.Bus"/> names no bus of this engine. None at all isn't an error, but <c>music</c>.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// There was no memory for the stream or its thread, or the call was one more than the queue holds and it couldn't grow.
    /// </exception>
    /// <exception cref="System.Threading.ThreadStartException">The thread couldn't be started.</exception>
    public AudioVoice Play(IAudioStreamSource source, in AudioPlayOptions options);

    /// <summary>
    /// Makes the source of a cooked stream, the form that long sounds have in a game's assets, for
    /// <see cref="Play(IAudioStreamSource, in AudioPlayOptions)"/> (docs/design/audio.md section 5, "The cooked stream payload").
    /// </summary>
    /// <param name="payload">
    /// The payload, from the stream's position to its end, for example a file. The stream is the source's when this returns, and
    /// the source disposes it. If this throws, it is still the caller's. It needn't be able to seek, but then a damaged length
    /// can cost up to 128 MiB of memory while the payload is read.
    /// </param>
    /// <returns>
    /// The source, for one play, on this engine. One that is never played is the caller's to dispose, which disposes the stream,
    /// on any thread and also when the engine is gone.
    /// </returns>
    /// <remarks>
    /// <para>
    /// This returns at once and reads nothing. When the source plays, the stream thread reads the whole payload into memory of the
    /// engine's allocator, disposes the stream, and has the backend make a decoder. The memory is freed when the sound fails or
    /// its source is disposed. While the payload is read, no other stream is.
    /// </para>
    /// <para>
    /// What is wrong with a payload shows only then: the voice finishes as <see cref="AudioFinishReason.Failed"/>, and an event of
    /// the kind <see cref="AudioEventKind.StreamFailed"/> has the error. It is <see cref="ErrorKind.InvalidData"/> for a payload
    /// that is damaged, cut short or too long, for a start or loop frame that isn't in the sound, and for a sound that ends before
    /// its length; <see cref="ErrorKind.Unsupported"/> for a newer version, and for a codec, a channel count or a sample rate that
    /// can't be played; and <see cref="ErrorKind.Io"/> with the exception's message for whatever the stream throws. A decoder can
    /// add errors of its own.
    /// </para>
    /// <para>
    /// The codecs are those of <see cref="Backend.IAudioBackend.Codecs"/>, which this call reads. An engine without a backend has none, so
    /// every cooked stream fails there; a source that a game makes itself plays.
    /// </para>
    /// </remarks>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="payload"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="payload"/> can't be read, for example because it is disposed.</exception>
    public IAudioStreamSource OpenStream(Stream payload);

    /// <summary>Stops a voice as soon as possible, with the shortest fade-out: 5 ms, which avoids a click.</summary>
    /// <param name="voice">The voice.</param>
    /// <returns><see langword="false"/> when the voice has finished or is <c>default</c>; nothing happens then.</returns>
    /// <remarks>The same as <see cref="Stop(AudioVoice, AudioTime, float)"/> at <see cref="AudioTime.Immediate"/> over 0 s.</remarks>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="OutOfMemoryException">The call was one more than the queue holds, and it couldn't grow.</exception>
    [SuppressMessage(
        "Naming",
        "CA1716:Identifiers should not match keywords",
        Justification = "The audio design note's name. Stop is a keyword only in Visual Basic, which can still implement the member as [Stop].")]
    public bool Stop(AudioVoice voice);

    /// <summary>Stops a voice at a frame: it fades out from there and has finished when the fade ends.</summary>
    /// <param name="voice">The voice.</param>
    /// <param name="at">
    /// The frame of the mixer's timeline the fade starts at. One in the past, a negative one included, means as soon as
    /// possible, as <see cref="AudioTime.Immediate"/> does.
    /// </param>
    /// <param name="fadeSeconds">The length of the fade in seconds, from 0 to 60. No fade of the mixer is shorter than 5 ms.</param>
    /// <returns><see langword="false"/> when the voice has finished or is <c>default</c>; nothing happens then.</returns>
    /// <remarks>
    /// Until the fade-out has begun, a later stop replaces this one. Then, or once the voice's clip is disposed, a stop counts
    /// only if it ends sooner. A voice that makes no sound at that frame, because it's paused or hasn't started before it,
    /// finishes there without a fade, and so does one that is paused during its fade-out, as soon as it's silent.
    /// </remarks>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="fadeSeconds"/> is NaN or outside 0 to 60.</exception>
    /// <exception cref="OutOfMemoryException">The call was one more than the queue holds, and it couldn't grow.</exception>
    [SuppressMessage(
        "Naming",
        "CA1716:Identifiers should not match keywords",
        Justification = "The audio design note's name. Stop is a keyword only in Visual Basic, which can still implement the member as [Stop].")]
    public bool Stop(AudioVoice voice, AudioTime at, float fadeSeconds);

    /// <summary>Pauses a voice, which keeps its position, or resumes it.</summary>
    /// <param name="voice">The voice.</param>
    /// <param name="paused"><see langword="true"/> to pause it, <see langword="false"/> to resume it.</param>
    /// <returns><see langword="false"/> when the voice has finished or is <c>default</c>; nothing happens then.</returns>
    /// <remarks>
    /// Both ramp over 5 ms from the volume they find, so neither clicks: a voice plays on while it falls silent, and goes on
    /// from there when it's resumed. A voice that hasn't made a sound yet has nothing to ramp. Paused, it waits even when its
    /// <see cref="AudioPlayOptions.StartAt"/> passes; it then starts as soon as it's resumed, and skips nothing.
    /// </remarks>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="OutOfMemoryException">The call was one more than the queue holds, and it couldn't grow.</exception>
    public bool SetPaused(AudioVoice voice, bool paused);

    /// <summary>Sets a voice's volume, which a playing voice reaches in an even ramp over the mixer's next 256 frames.</summary>
    /// <param name="voice">The voice.</param>
    /// <param name="volume">A linear gain from 0 (silent) to 4 (about +12 dB); 1 leaves the sound as it is.</param>
    /// <returns><see langword="false"/> when the voice has finished or is <c>default</c>; nothing happens then.</returns>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="volume"/> is NaN or outside 0 to 4.</exception>
    /// <exception cref="OutOfMemoryException">The call was one more than the queue holds, and it couldn't grow.</exception>
    public bool SetVolume(AudioVoice voice, float volume);

    /// <summary>
    /// Sets a voice's playback speed, which moves its pitch with it. A playing voice reaches it in an even ramp over the
    /// mixer's next 256 frames.
    /// </summary>
    /// <param name="voice">The voice.</param>
    /// <param name="pitch">The speed as a factor from 0.25 to 4: 2 is twice as fast, an octave up.</param>
    /// <returns><see langword="false"/> when the voice has finished or is <c>default</c>; nothing happens then.</returns>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pitch"/> is NaN or outside 0.25 to 4.</exception>
    /// <exception cref="OutOfMemoryException">The call was one more than the queue holds, and it couldn't grow.</exception>
    public bool SetPitch(AudioVoice voice, float pitch);

    /// <summary>
    /// Sets a voice's place between the speakers, which a playing voice reaches in an even ramp over the mixer's next 256
    /// frames.
    /// </summary>
    /// <param name="voice">The voice.</param>
    /// <param name="pan">From -1 (left) through 0 (the centre) to 1 (right).</param>
    /// <returns><see langword="false"/> when the voice has finished or is <c>default</c>; nothing happens then.</returns>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pan"/> is NaN or outside -1 to 1.</exception>
    /// <exception cref="OutOfMemoryException">The call was one more than the queue holds, and it couldn't grow.</exception>
    public bool SetPan(AudioVoice voice, float pan);

    /// <summary>Moves a spatial voice. No voice is spatial yet, so for now this does nothing.</summary>
    /// <param name="voice">The voice.</param>
    /// <param name="position">The position in world units; not checked yet.</param>
    /// <returns><see langword="false"/>, for every voice.</returns>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public bool SetPosition(AudioVoice voice, Vector2 position);

    /// <summary>Gets whether a voice is still in play: pending, playing, paused or fading out.</summary>
    /// <param name="voice">The voice.</param>
    /// <returns><see langword="false"/> when the voice has finished or is <c>default</c>.</returns>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public bool IsPlaying(AudioVoice voice);

    /// <summary>Gets where a voice is in its life, as the mixer last reported it.</summary>
    /// <param name="voice">The voice.</param>
    /// <returns>
    /// <see cref="AudioVoiceState.Pending"/> from the play until the mixer reports another state, and again for a
    /// voice resumed before its start; <see cref="AudioVoiceState.Paused"/> once a paused voice is silent;
    /// <see cref="AudioVoiceState.Finished"/> for good once it has finished; <see cref="AudioVoiceState.None"/> only for
    /// <c>default(AudioVoice)</c>.
    /// </returns>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    public AudioVoiceState GetState(AudioVoice voice);

    /// <summary>Finds a bus of the mixer's setup by its name.</summary>
    /// <param name="name">
    /// The exact name, in lower case as every bus's: one of the setup's or of the built-in buses <c>master</c>, <c>music</c>,
    /// <c>sfx</c>, <c>ui</c> and <c>voice</c>, which every setup has.
    /// </param>
    /// <returns>
    /// The bus. Its handle stays the same until an <see cref="ApplySetup"/> removes the bus, so look it up once and keep it. A
    /// bus that a later setup brings back has a new handle.
    /// </returns>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// There is no such bus. The message quotes the first 64 characters of the name, with everything but printable ASCII
    /// written as <c>\uXXXX</c>.
    /// </exception>
    public AudioBus GetBus(string name);

    /// <summary>Finds a bus of the mixer's setup by its name, if there is one.</summary>
    /// <param name="name">The exact name, as for <see cref="GetBus"/>.</param>
    /// <param name="bus">The bus; <c>default(AudioBus)</c> when there is none.</param>
    /// <returns>Whether there is one.</returns>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public bool TryGetBus(string name, out AudioBus bus);

    /// <summary>
    /// Sets, changes or clears an effect of a bus, from the first block of 256 frames the mixer makes after the next
    /// <see cref="Update"/>.
    /// </summary>
    /// <param name="bus">The bus.</param>
    /// <param name="slot">
    /// The effect's slot, from 0 to 3, in which order the bus's effects run. The effects of the mixer setup are in the slots
    /// from 0 on: in slot 0 of <c>master</c>, the default setup has its limiter.
    /// </param>
    /// <param name="settings">
    /// The effect with its settings. <c>default(AudioEffectSettings)</c> clears the slot, and the other effects keep theirs.
    /// </param>
    /// <returns>
    /// Success, or an error, with which nothing changes: <see cref="ErrorKind.Unsupported"/> for a
    /// <see cref="AudioEffectKind.Custom"/> effect, and for now for a <see cref="AudioEffectKind.Reverb"/>;
    /// <see cref="ErrorKind.Unavailable"/> when 512 changes of effects and setups are waiting for the mixer, until it has
    /// taken some and an <see cref="Update"/> has seen that.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Settings of the kind that was last set in the slot change the effect that is there. It keeps what it remembers of past
    /// sound, so a filter can be moved in every frame, and the call allocates nothing. Low-pass and high-pass are different
    /// kinds.
    /// </para>
    /// <para>
    /// An effect of another kind starts as if silence had come before it, and the one it replaces is gone with its tail, so
    /// this can be heard as a jump while the bus sounds. A limiter delays its bus by 1 ms, and so the sound also jumps by that
    /// much when one comes in or goes. The call allocates the effect. The replaced one is disposed by the first
    /// <see cref="Update"/> after the mixer has let go of it.
    /// </para>
    /// <para>
    /// A bus with an effect is mixed all the time, on silence too, which costs time and lets a tail end; one without is left
    /// out while nothing plays on it. The checks run in the order the exceptions are listed, before anything changes.
    /// </para>
    /// </remarks>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="Core.StaleHandleException"><paramref name="bus"/> names no bus of this engine.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="slot"/> is outside 0 to 3; or a setting is NaN or outside the range its docs give, or a custom effect's
    /// name breaks the grammar of a bus's name. The message names the setting.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// There was no memory for the effect, or the call was one more than the queue holds and it couldn't grow. Nothing changes.
    /// </exception>
    public Result SetBusEffect(AudioBus bus, int slot, in AudioEffectSettings settings);

    /// <summary>
    /// Replaces the whole mixer setup while the voices play on, from the first block of 256 frames the mixer makes after the
    /// next <see cref="Update"/>. In order with the calls around it: what was played before still plays on the bus it named.
    /// </summary>
    /// <param name="setup">The new setup. <see cref="Setup"/> returns it from now on, until an effect changes.</param>
    /// <param name="customEffects">
    /// Makes the custom effects that the setup names: for each name a factory, which returns a new effect at every call.
    /// They are called before anything changes, in the order of the setup's buses and their slots, and neither they nor the
    /// dictionary are kept. While one runs, every member of the engine throws <see cref="InvalidOperationException"/>. For a
    /// name without a factory, and with <see langword="null"/> for any name, each slot that has it logs a <c>Warning</c> and
    /// passes the sound through.
    /// </param>
    /// <returns>
    /// Success, or an error, with which nothing changes: <see cref="ErrorKind.InvalidData"/> for a setup that breaks a rule,
    /// with the message <see cref="AudioMixerSetup.FromJson"/> gives for such a file; <see cref="ErrorKind.Unavailable"/> when
    /// 512 changes of effects and setups are waiting for the mixer, until it has taken some and an <see cref="Update"/> has
    /// seen that.
    /// </returns>
    /// <remarks>
    /// <para>
    /// A bus whose name the new setup has too is the same bus: it keeps its handle and its sound. Its volume, pan, mute and solo
    /// ramp to the new values over that block. A new parent applies at once. A built-in bus that the setup leaves out is kept,
    /// with the values of <see cref="AudioBusSetup"/>'s defaults.
    /// </para>
    /// <para>
    /// The handle of a removed bus is stale when this returns. Its voices go on, on <c>master</c>, and its effects are gone with
    /// their tails.
    /// </para>
    /// <para>
    /// An effect goes on with the new settings if its bus had one of the same kind in the same slot. It keeps what it remembers
    /// of past sound, unless its bus has another parent. Every other effect starts as if silence had come before it. A custom
    /// effect is always made again, because the code behind its name may be another by now.
    /// </para>
    /// <para>
    /// The engine owns the custom effects that the factories return. When one throws on the audio thread, its slot gives silence
    /// for that block, though the effects behind it can still be heard with a tail. After that the slot passes the sound through
    /// until the next call. The next <see cref="Update"/> logs the exception at <c>Error</c>, and so is one logged that an
    /// effect throws when it is disposed.
    /// </para>
    /// <para>
    /// Allocates the new buses and effects. The first <see cref="Update"/> after the mixer has let go of the old ones disposes
    /// them.
    /// </para>
    /// </remarks>
    /// <exception cref="Core.WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The engine is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="setup"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// A factory returned <see langword="null"/>; the message names the effect. Or a factory or
    /// <see cref="IAudioEffect.Prepare"/> called this or another member of the engine; the message names that. This, and whatever
    /// else they throw, reaches the caller. Nothing changes, and the effects made so far are disposed.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// There was no memory for the buses or an effect, or the call was one more than the queue holds and it couldn't grow.
    /// Nothing changes, and the effects made so far are disposed.
    /// </exception>
    public Result ApplySetup(AudioMixerSetup setup, IReadOnlyDictionary<string, Func<IAudioEffect>>? customEffects);
}
