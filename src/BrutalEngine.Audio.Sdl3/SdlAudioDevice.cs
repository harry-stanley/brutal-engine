using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Brutal.SdlApi;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Sdl3;

/// <summary>
/// The system's default playback device, opened as an SDL audio stream that pulls the renderer (docs/design/audio.md
/// section 6, "The default device and its format" and "The get-callback").
/// </summary>
/// <remarks>
/// <para>
/// <b>Threads:</b> every member belongs to the owner thread, the one that opened the device. SDL calls the renderer through
/// <see cref="OnAudio"/> on an audio thread of its own, with the stream's lock held.
/// </para>
/// <para>
/// <b>Ownership:</b> it owns the SDL stream, the handle SDL's callback finds it by and the memory the renderer writes into,
/// and borrows the renderer. Destroying the stream closes SDL's device and returns only once a running callback has, so the
/// handle and the memory are freed after it.
/// </para>
/// <para>
/// <b>Exceptions</b> never reach SDL, which can't handle them: after the renderer's first one, the device plays silence and
/// doesn't call it again. The next <see cref="Poll"/> logs it; one that no poll sees before <see cref="Dispose"/> is lost. A
/// callback allocates no managed memory once the first one on its thread is over, and takes no lock
/// of the engine's.
/// </para>
/// </remarks>
internal sealed unsafe class SdlAudioDevice : IAudioDevice
{
    private const int Channels = 2;
    private const int FallbackRate = 48_000;
    private const int MaxExceptionText = 2048;

    // The longest period asked of SDL, and the longest AudioEngineOptions allows. SDL counts the buffer's bytes in an int, which
    // wraps for a huge one, and closing a device can wait for the period to end.
    private const int MaxPeriod = 8192;

    private const string PeriodHint = Sdl.Constants.HintAudioDeviceSampleFrames;

    // SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK (SDL_audio.h). BRUTAL has no name for it.
    private const uint DefaultDevice = 0xFFFF_FFFF;

    // The renderer always gets whole blocks, the mixer's unit, and at most this many of them in one call.
    private const int BlockSamples = 256 * Channels;
    private const int BlockBytes = BlockSamples * sizeof(float);
    private const int MaxChunkBlocks = 8192 / 256;

    // A cache line, so that the renderer's vector code reads and writes aligned memory.
    private const int ScratchAlignment = 64;

    private readonly ThreadAffinity _owner = ThreadAffinity.CurrentThread();
    private readonly SdlAudioSession _session;
    private readonly LogCategory _log;
    private readonly IAudioRenderer _renderer;
    private readonly INativeAllocator _allocator;

    // The tests' seam, null otherwise: gets a call's name and whether it succeeded, and says what the device is to see.
    private readonly Func<string, bool, bool>? _outcome;

    // Room for one chunk; written on the audio thread only.
    private float* _scratch;

    // SDL's user data, for as long as the stream lives.
    private GCHandle _self;
    private SdlAudioStream _stream;
    private AudioFormat _format;
    private int _bufferFrames;
    private string _name = "";
    private bool _started;
    private bool _disposed;

    // Written in the callback, which SDL never runs twice at a time, and read by Poll: the renderer's first exception, after
    // which the device plays silence, and the chunks SDL didn't take.
    private volatile Exception? _failure;
    private int _refusedChunks;
    private bool _failureReported;
    private bool _refusalReported;

    private SdlAudioDevice(SdlAudioSession session, LogCategory log, IAudioRenderer renderer, INativeAllocator allocator, Func<string, bool, bool>? outcome)
    {
        _session = session;
        _log = log;
        _renderer = renderer;
        _allocator = allocator;
        _outcome = outcome;
    }

    /// <summary>The rate asked for, or the device's preferred one, and 2 channels; SDL converts to the hardware's.</summary>
    public AudioFormat Format => OnOwner(_format, "IAudioDevice.Format");

    /// <summary>
    /// What SDL's device took at a time when it opened, converted from the hardware's rate to frames of <see cref="Format"/>'s
    /// rate and rounded up.
    /// </summary>
    public int BufferFrames => OnOwner(_bufferFrames, "IAudioDevice.BufferFrames");

    /// <summary>The name SDL gives the device that was the system's default when this one opened.</summary>
    public string Name => OnOwner(_name, "IAudioDevice.Name");

    /// <summary>Opens the default device, paused, for a request that has been checked.</summary>
    /// <param name="session">The backend, which is told when the device closes.</param>
    /// <param name="log">Where the device logs.</param>
    /// <param name="request">
    /// The rate, or <see langword="null"/> for the device's preferred one, and the period, or <see langword="null"/> for SDL's. A
    /// period above 8,192 frames is lowered to that. A value that SDL's hint for the period has already, from the environment or
    /// another user of SDL, wins and stays.
    /// </param>
    /// <param name="renderer">What the callback calls once the device has started. Borrowed.</param>
    /// <param name="allocator">Where the memory the renderer writes into comes from. Borrowed.</param>
    /// <param name="outcome"><see langword="null"/>, or a test's judge of each SDL call, which lets one fail or throw.</param>
    /// <returns>The device; or <see cref="ErrorKind.Unavailable"/> with the SDL call that failed and SDL's message.</returns>
    /// <remarks>All or nothing: a step that fails or throws undoes the ones before it.</remarks>
    public static Result<SdlAudioDevice> Open(
        SdlAudioSession session,
        LogCategory log,
        in AudioDeviceRequest request,
        IAudioRenderer renderer,
        INativeAllocator allocator,
        Func<string, bool, bool>? outcome)
    {
        SdlAudioDevice device = new(session, log, renderer, allocator, outcome);
        bool opened = false;
        try
        {
            if (device.OpenStream(ChooseRate(request.SampleRate, PreferredRate()), request.BufferFrames).TryGetError(out EngineError error))
            {
                return new EngineError(ErrorKind.Unavailable, error.Message);
            }

            opened = true;
            return device;
        }
        finally
        {
            if (!opened)
            {
                device.Release();
            }
        }
    }

    /// <summary>The rate to open the stream with.</summary>
    /// <param name="requested">The rate asked for, or <see langword="null"/>.</param>
    /// <param name="preferred">The default device's own rate, or <see langword="null"/> when SDL couldn't tell.</param>
    /// <returns>
    /// The first of them there is; but 48,000 for a preferred rate that is missing or outside 22,050 to 192,000 Hz, which would
    /// sound dull or make the mixer do needless work.
    /// </returns>
    internal static int ChooseRate(int? requested, int? preferred) =>
        requested ?? (preferred is >= 22_050 and <= 192_000 ? preferred.Value : FallbackRate);

    /// <summary>The period to report, in frames of the stream's rate.</summary>
    /// <param name="reported">What SDL says about the open device; 0 when it doesn't know.</param>
    /// <param name="reportedRate">The hardware's rate, at which <paramref name="reported"/> counts.</param>
    /// <param name="sampleRate">The stream's rate.</param>
    /// <param name="requested">The period asked for, or <see langword="null"/>.</param>
    /// <returns>SDL's, converted and rounded up; else the one asked for, only lowered to the limit; else 0.</returns>
    internal static int ChooseBufferFrames(int reported, int reportedRate, int sampleRate, int? requested) =>
        reported > 0 && reportedRate > 0
            ? (int)Math.Min(int.MaxValue, (((long)reported * sampleRate) + reportedRate - 1) / reportedRate)
            : LowerPeriod(requested) ?? 0;

    /// <summary>The period to ask SDL for.</summary>
    /// <param name="requested">The period asked for, or <see langword="null"/>.</param>
    /// <returns>It, but at most 8,192 frames.</returns>
    private static int? LowerPeriod(int? requested) => requested > MaxPeriod ? MaxPeriod : requested;

    /// <summary>Resumes the stream, which opened paused.</summary>
    /// <remarks>If SDL can't, the device stays silent and the reason is logged at <c>Error</c>.</remarks>
    public void Start()
    {
        ThrowIfUnusable("IAudioDevice.Start");
        if (_started)
        {
            throw new InvalidOperationException("The device has already started.");
        }

        _started = true;
        if (Check(Sdl.PInvoke.ResumeAudioStreamDevice(_stream) != 0, "SDL_ResumeAudioStreamDevice").TryGetError(out EngineError error))
        {
            _log.Error($"The audio device '{_name}' didn't start, so it plays nothing: {error.Message}");
        }
    }

    /// <summary>
    /// Logs what went wrong on the audio thread, each once at <c>Error</c>: the exception that silenced the device, with at most
    /// 2,048 characters of its text, and the number of chunks SDL had refused by then.
    /// </summary>
    /// <returns>
    /// <see cref="AudioDevicePoll.Unchanged"/>, always: SDL itself moves the stream when the system's default device changes.
    /// </returns>
    public AudioDevicePoll Poll()
    {
        ThrowIfUnusable("IAudioDevice.Poll");
        if (!_failureReported && _failure is { } failure)
        {
            _log.Error($"The audio device '{_name}' plays silence from now on, because the renderer threw: {Describe(failure)}");
            _failureReported = true;
        }

        int refusedChunks = Volatile.Read(ref _refusedChunks);
        if (!_refusalReported && refusedChunks > 0)
        {
            _log.Error($"SDL refused {refusedChunks} chunks of sound for the audio device '{_name}', which played silence instead.");
            _refusalReported = true;
        }

        return AudioDevicePoll.Unchanged;
    }

    /// <summary>Closes the device. A second call does nothing.</summary>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("IAudioDevice.Dispose");
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Release();
        _session.OnDeviceClosed();
    }

    // Called by SDL on its audio thread. An exception that left this method would end the process, so everything is inside
    // the try, and the catch only stores the exception.
    // Sound: userdata is the handle OpenStream made. It is freed only after SDL_DestroyAudioStream has returned, and SDL makes
    // no call after that.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnAudio(void* userdata, SdlAudioStream stream, int additional, int total)
    {
        SdlAudioDevice? device = null;
        try
        {
            device = (SdlAudioDevice?)GCHandle.FromIntPtr((nint)userdata).Target;
            device?.RenderInto(stream, additional);
        }
#pragma warning disable CA1031 // Any exception, whatever its type, would end the process here.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            if (device is not null)
            {
                device._failure = exception;
            }
        }
    }

    // The text is the renderer's code too, so it can be missing or throw; the exception's type has to do then.
    private static string Describe(Exception exception)
    {
        string? text;
        try
        {
            text = exception.ToString();
        }
#pragma warning disable CA1031 // The text is only for a log line, and any exception from it would hide the one it describes.
        catch (Exception)
#pragma warning restore CA1031
        {
            text = null;
        }

        if (string.IsNullOrEmpty(text))
        {
            text = exception.GetType().ToString();
        }

        return text.Length <= MaxExceptionText ? text : text[..MaxExceptionText];
    }

    // Gives the stream at least the bytes SDL asks for, in whole blocks; what is left over serves its next request. SDL plays
    // silence for whatever it doesn't get.
    private void RenderInto(SdlAudioStream stream, int additional)
    {
        if (_failure is not null)
        {
            return;
        }

        for (long blocks = ((long)additional + BlockBytes - 1) / BlockBytes; blocks > 0; blocks -= MaxChunkBlocks)
        {
            int part = (int)Math.Min(blocks, MaxChunkBlocks);

            // Sound: the memory holds MaxChunkBlocks blocks and lives as long as the stream; SDL copies the bytes.
            _renderer.Render(new Span<float>(_scratch, part * BlockSamples));
            if (!Succeeded(Sdl.PInvoke.PutAudioStreamData(stream, _scratch, part * BlockBytes) != 0, "SDL_PutAudioStreamData"))
            {
                // Only counted, because the audio thread can't log.
                Volatile.Write(ref _refusedChunks, _refusedChunks + 1);
            }
        }
    }

    // Null when SDL can't tell; the caller then has a rate of its own, so it's no error.
    private static int? PreferredRate()
    {
        // Sound: SDL fills in the spec, a local of this frame, during the call, and takes NULL for the period.
        SdlAudioSpec spec = default;
        return Sdl.PInvoke.GetAudioDeviceFormat(DefaultDevice, &spec, null) != 0 ? spec.freq : null;
    }

    private Result OpenStream(int sampleRate, int? requestedFrames)
    {
        _scratch = (float*)_allocator.Allocate(MaxChunkBlocks * BlockBytes, ScratchAlignment);
        _self = GCHandle.Alloc(this);

        // Sound: SDL copies the spec during the call and fills it in during the second one; it is a local of this frame.
        SdlAudioSpec spec = new() { format = SdlAudioFormat.F32, channels = Channels, freq = sampleRate };
        if (OpenWithPeriod(&spec, LowerPeriod(requestedFrames)?.ToString(CultureInfo.InvariantCulture)).TryGetError(out EngineError error))
        {
            return error;
        }

        uint device = Sdl.PInvoke.GetAudioStreamDevice(_stream);
        if (Check(device != 0, "SDL_GetAudioStreamDevice").TryGetError(out error))
        {
            return error;
        }

        int bufferFrames = 0;
        if (Check(Sdl.PInvoke.GetAudioDeviceFormat(device, &spec, &bufferFrames) != 0, "SDL_GetAudioDeviceFormat").TryGetError(out error))
        {
            return error;
        }

        string? name = Sdl.PInvoke.GetAudioDeviceName(device);
        if (Check(name is not null, "SDL_GetAudioDeviceName").TryGetError(out error))
        {
            return error;
        }

        _format = new AudioFormat(sampleRate, Channels);
        _bufferFrames = ChooseBufferFrames(bufferFrames, spec.freq, sampleRate, requestedFrames);
        _name = name!;
        return Result.Success;
    }

    // SDL reads the period from a hint, and only while it opens a device. The hint is the whole process's: a value that is
    // there already stays, and ours is gone again when this returns or throws.
    private Result OpenWithPeriod(SdlAudioSpec* spec, string? period)
    {
        bool isSet = period is not null && Sdl.PInvoke.GetHint(PeriodHint) is null && Sdl.PInvoke.SetHint(PeriodHint, period) != 0;
        try
        {
            _stream = Sdl.PInvoke.OpenAudioDeviceStream(DefaultDevice, spec, &OnAudio, (void*)GCHandle.ToIntPtr(_self));
            return Check(!_stream.IsNull(), "SDL_OpenAudioDeviceStream");
        }
        finally
        {
            if (isSet)
            {
                SdlAudioSession.ResetHint(PeriodHint, period!);
            }
        }
    }

    // Undoes what OpenStream did, however far it got, the last step first: no callback runs once the stream is destroyed.
    private void Release()
    {
        if (!_stream.IsNull())
        {
            Sdl.PInvoke.DestroyAudioStream(_stream);
            _stream = default;
        }

        if (_self.IsAllocated)
        {
            _self.Free();
        }

        _allocator.Free(_scratch);
        _scratch = null;
    }

    private Result Check(bool succeeded, string call) => SdlAudioCheck.Check(Succeeded(succeeded, call) ? (byte)1 : (byte)0, call);

    private bool Succeeded(bool succeeded, string call) => _outcome is null ? succeeded : _outcome(call, succeeded);

    private T OnOwner<T>(T value, string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        return value;
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
