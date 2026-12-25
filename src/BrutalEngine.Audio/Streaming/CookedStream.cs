using System;
using System.Globalization;
using System.IO;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Streaming;

/// <summary>
/// The source of a cooked stream payload: loads its encoded bytes, and gives what a decoder of the backend makes of them
/// (docs/design/audio.md section 5, "The cooked stream payload").
/// </summary>
/// <remarks>
/// One call at a time, as <see cref="IAudioStreamSource"/> says. A failed start or read frees what the source has at once, and
/// what goes wrong in that is lost: the error before it counts.
/// </remarks>
internal sealed unsafe class CookedStream : IAudioStreamSource
{
    private const nuint BlockAlignment = 16;

    // A stream that knows only arrays rents one as large as what it is asked for.
    private const int MaxReadBytes = 65_536;

    private readonly IAudioBackend? _backend;
    private readonly AudioCodecs _codecs;
    private readonly INativeAllocator _allocator;

    // Until the start, which takes it whatever comes of it.
    private Stream? _payload;

    // The encoded bytes, which the decoder reads until it is disposed.
    private void* _block;
    private IAudioDecoder? _decoder;

    // In frames over all passes. 2^31 passes of 2^63 frames are 2^94, so nothing overflows, and the largest value stands for a
    // sound that loops without end.
    private Int128 _length;
    private Int128 _given;

    /// <summary>Takes a payload over. Calls none of the stream's members.</summary>
    /// <param name="engine">The engine that opens it, the only one that can play it.</param>
    /// <param name="payload">The payload's stream, from its position on.</param>
    /// <param name="backend">What makes the decoder; <see langword="null"/> in a silent engine.</param>
    /// <param name="codecs">What the backend can decode, which it tells only on the owner thread.</param>
    /// <param name="allocator">Where the memory for the encoded bytes comes from, on the thread that starts the source.</param>
    internal CookedStream(AudioEngine engine, Stream payload, IAudioBackend? backend, AudioCodecs codecs, INativeAllocator allocator)
    {
        Engine = engine;
        _payload = payload;
        _backend = backend;
        _codecs = codecs;
        _allocator = allocator;
    }

    /// <summary>Gets the engine that opened the payload.</summary>
    internal AudioEngine Engine { get; }

    /// <inheritdoc />
    public AudioFormat Format { get; private set; }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">The source was started before, or is disposed. Nothing changes.</exception>
    public Result Start(in AudioStreamStart start)
    {
        Stream payload = _payload ?? throw new InvalidOperationException("The cooked stream was started before, or is disposed.");
        _payload = null;
        try
        {
            Result<StreamPayloadHeader> loaded = default;
            Result<StreamPayloadHeader> closed = default;
            try
            {
                loaded = Load(payload);
            }
            finally
            {
                closed = Touch(() =>
                {
                    payload.Dispose();
                    return loaded;
                });
            }

            loaded = loaded.IsSuccess ? closed : loaded;
            return loaded.TryGetError(out EngineError error) ? error : MakeDecoder(loaded.Value, in start);
        }
        finally
        {
            if (_decoder is null)
            {
                Free();
            }
        }
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">The source hasn't started, has failed or is disposed.</exception>
    public Result<int> Read(Span<float> destination)
    {
        IAudioDecoder decoder = _decoder ?? throw new InvalidOperationException("The cooked stream hasn't started, has failed or is disposed.");

        // The sound is over behind its last frame, even if the decoder would go on.
        int asked = (int)Int128.Min(destination.Length / Format.Channels, _length - _given);
        Result<int> result = default;
        try
        {
            result = decoder.Decode(destination[..(asked * Format.Channels)]);
            if (result.IsSuccess && result.Value != asked)
            {
                result = WrongCount(result.Value, asked);
            }
        }
        finally
        {
            // Also when the decoder threw.
            if (result.IsFailure)
            {
                GiveUp();
            }
        }

        _given += asked;
        return result;
    }

    /// <summary>Frees the decoder, then the encoded bytes, then the payload's stream, each once.</summary>
    public void Dispose()
    {
        // When there is a decoder, whose disposal can throw, the start has disposed the stream.
        Free();
        Stream? payload = _payload;
        _payload = null;
        payload?.Dispose();
    }

    // What the payload's stream throws is a failure. What the allocator and the backend throw isn't caught, so no call of theirs is
    // made in here.
    private static Result<StreamPayloadHeader> Touch(Func<Result<StreamPayloadHeader>> call)
    {
        try
        {
            return call();
        }
#pragma warning disable CA1031 // The stream is the game's code: whatever it throws means that the payload can't be read (docs/design/audio.md section 5).
        catch (Exception exception)
#pragma warning restore CA1031
        {
            return new EngineError(ErrorKind.Io, StreamFeed.MessageOf(exception));
        }
    }

    // Reads until the span is full or the stream is over, and only 0 bytes are its end: it may give less than it's asked for.
    private static int Fill(Stream payload, Span<byte> destination)
    {
        int filled = 0;
        for (int read = -1; read != 0 && filled < destination.Length; filled += read)
        {
            int asked = Math.Min(destination.Length - filled, MaxReadBytes);
            read = payload.Read(destination.Slice(filled, asked));
            if (read < 0 || read > asked)
            {
                throw new IOException(string.Create(
                    CultureInfo.InvariantCulture, $"The payload's stream gave {read} bytes where {asked} were asked for."));
            }
        }

        return filled;
    }

    private Result<StreamPayloadHeader> Load(Stream payload)
    {
        Result<StreamPayloadHeader> header = Touch(() => ReadHeader(payload));
        if (header.IsFailure)
        {
            return header;
        }

        _block = _allocator.Allocate((nuint)header.Value.EncodedLength, BlockAlignment);
        return Touch(() => ReadEncoded(payload, header.Value));
    }

    private Result<StreamPayloadHeader> ReadHeader(Stream payload)
    {
        Span<byte> bytes = stackalloc byte[StreamPayloadHeader.Size];
        int length = Fill(payload, bytes);
        if (length < bytes.Length)
        {
            return StreamPayloadHeader.Fail(ErrorKind.InvalidData, $"{length} bytes, shorter than the {StreamPayloadHeader.Size}-byte header");
        }

        // A damaged length doesn't cost its memory when the stream can tell its own.
        Result<StreamPayloadHeader> header = StreamPayloadHeader.Read(bytes, _codecs);
        long expected = header.IsSuccess ? header.Value.EncodedLength : 0;
        return header.IsSuccess && payload.CanSeek && payload.Length - payload.Position is long rest && rest != expected
            ? StreamPayloadHeader.Fail(ErrorKind.InvalidData, $"EncodedLength {expected}, but {rest} bytes follow the header")
            : header;
    }

    private Result<StreamPayloadHeader> ReadEncoded(Stream payload, StreamPayloadHeader header)
    {
        // Sound: the block has that many bytes, and stays until the source gives it back, which it doesn't in here.
        int length = Fill(payload, new Span<byte>(_block, header.EncodedLength));
        if (length < header.EncodedLength)
        {
            return StreamPayloadHeader.Fail(ErrorKind.InvalidData, $"EncodedLength {header.EncodedLength}, but {length} bytes follow the header");
        }

        Span<byte> more = stackalloc byte[1];
        return Fill(payload, more) == 0
            ? header
            : StreamPayloadHeader.Fail(ErrorKind.InvalidData, $"EncodedLength {header.EncodedLength}, but more bytes follow the header");
    }

    private Result MakeDecoder(in StreamPayloadHeader header, in AudioStreamStart start)
    {
        long loopStart = start.LoopStartFrame == -1 ? header.LoopStartFrame : start.LoopStartFrame;
        bool isStart = (ulong)start.StartFrame >= (ulong)header.FrameCount;
        if (isStart || (ulong)loopStart >= (ulong)header.FrameCount)
        {
            return StreamPayloadHeader.Fail(
                ErrorKind.InvalidData,
                $"{(isStart ? "StartFrame" : "LoopStartFrame")} {(isStart ? start.StartFrame : loopStart)}, expected 0 to {header.FrameCount - 1}");
        }

        // The codec is one of the backend's, so there is a backend.
        AudioDecoderRequest request = new(
            header.Codec, (nint)_block, header.EncodedLength, header.Format, start with { LoopStartFrame = loopStart }, header.FrameCount);
        Result<IAudioDecoder> made = _backend!.CreateDecoder(in request);
        if (made.TryGetError(out EngineError error))
        {
            return error;
        }

        _decoder = made.Value;
        Format = header.Format;
        _length = start.Loops < 0
            ? Int128.MaxValue
            : (Int128)(header.FrameCount - start.StartFrame) + ((Int128)start.Loops * (header.FrameCount - loopStart));
        return Result.Success;
    }

    private EngineError WrongCount(int frames, int asked)
    {
        if (frames < 0 || frames > asked)
        {
            return new EngineError(ErrorKind.InvalidData, string.Create(
                CultureInfo.InvariantCulture, $"The decoder gave {frames} frames where {asked} were asked for."));
        }

        Int128 end = _given + frames;
        return new EngineError(ErrorKind.InvalidData, _length == Int128.MaxValue
            ? string.Create(CultureInfo.InvariantCulture, $"stream ended at frame {end}, but it loops without end")
            : string.Create(CultureInfo.InvariantCulture, $"stream ended at frame {end} of {_length}"));
    }

    private void GiveUp()
    {
        try
        {
            Free();
        }
#pragma warning disable CA1031 // The decoder is the backend's code, and what ended the sound comes from it as well: that is what the game hears of.
        catch (Exception)
#pragma warning restore CA1031
        {
            // The error before it counts.
        }
    }

    private void Free()
    {
        IAudioDecoder? decoder = _decoder;
        _decoder = null;
        try
        {
            decoder?.Dispose();
        }
        finally
        {
            // Without a block the allocator isn't called: a source that was never played may be disposed on any thread, and
            // when the allocator is gone.
            void* block = _block;
            _block = null;
            if (block != null)
            {
                _allocator.Free(block);
            }
        }
    }
}
