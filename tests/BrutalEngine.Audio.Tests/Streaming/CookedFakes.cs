using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Tests.Streaming;

/// <summary>
/// The stream of a cooked payload, which begins at <paramref name="start"/> of the bytes. It notes every call that a source
/// makes, and does what a test asks for before each.
/// </summary>
internal sealed class PayloadStream(byte[] bytes, int start = 0) : Stream
{
    private int _position = start;

    /// <summary>Whether <see cref="Length"/> and <see cref="Position"/> can be read.</summary>
    public bool Seeks { get; init; } = true;

    /// <summary>The most bytes that one read gives.</summary>
    public int Piece { get; init; } = int.MaxValue;

    /// <summary>What <see cref="Length"/> says in place of the truth.</summary>
    public long? ClaimedLength { get; init; }

    /// <summary>Runs before each call, with its name; it can throw.</summary>
    public Action<string>? OnCall { get; set; }

    /// <summary>What the reads give in place of the number of bytes: gets that number.</summary>
    public Func<int, int>? Count { get; init; }

    /// <summary>The calls so far, reads in a row as one.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>The most bytes that one read was asked for.</summary>
    public int MostAsked { get; private set; }

    public int Disposals { get; private set; }

    public bool IsReadable { get; init; } = true;

    public override bool CanRead => IsReadable;

    public override bool CanSeek => Seeks;

    public override bool CanWrite => false;

    public override long Length
    {
        get
        {
            Note("Length");
            return ClaimedLength ?? bytes.Length;
        }
    }

    public override long Position
    {
        get
        {
            Note("Position");
            return _position;
        }

        set => throw new NotSupportedException();
    }

    public override int Read(Span<byte> buffer)
    {
        Note("Read");
        MostAsked = Math.Max(MostAsked, buffer.Length);
        int count = Math.Min(Math.Min(buffer.Length, Piece), bytes.Length - _position);
        bytes.AsSpan(_position, count).CopyTo(buffer);
        _position += count;
        return Count is null ? count : Count(count);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override void Flush() => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        Disposals++;
        Note("Dispose");
        base.Dispose(disposing);
    }

    private void Note(string call)
    {
        if (Calls.Count == 0 || Calls[^1] != call)
        {
            Calls.Add(call);
        }

        OnCall?.Invoke(call);
    }
}

/// <summary>
/// A backend whose decoder gives the frames that its request asks for: a frame's samples are 2 x its number in the file, and one
/// more on the right. Like a real one, it refuses <see cref="Codecs"/> on another thread than its own.
/// </summary>
internal sealed class DecodingBackend : IAudioBackend
{
    private readonly int _owner = Environment.CurrentManagedThreadId;

    /// <summary>What the backend can decode.</summary>
    public AudioCodecs Supported { get; init; } = AudioCodecs.Vorbis;

    /// <summary>Runs before a decoder is made, with the request; a failure is the result, and it can throw.</summary>
    public Func<AudioDecoderRequest, Result>? OnCreate { get; init; }

    /// <summary>After how many frames a decoder reports its end, whatever it was asked for.</summary>
    public long? EndsAt { get; init; }

    /// <summary>Gets the result of a decoder's call in place of the frames written, which it is given; it can throw.</summary>
    public Func<int, Result<int>>? OnDecode { get; init; }

    /// <summary>Runs in a decoder's disposal; it can throw.</summary>
    public Action? OnDispose { get; init; }

    /// <summary>How often <see cref="Codecs"/> was read.</summary>
    public int CodecReads { get; private set; }

    /// <summary>The requests for a decoder.</summary>
    public List<AudioDecoderRequest> Requests { get; } = [];

    /// <summary>The encoded bytes of the last request, as they were when it came.</summary>
    public byte[] Encoded { get; private set; } = [];

    /// <summary>The frames each call of a decoder was asked for. Has room from the start, so that a call allocates nothing.</summary>
    public List<int> Asked { get; } = new(4_096);

    /// <summary>How often a decoder was disposed.</summary>
    public int Disposals { get; private set; }

    public string Name => "decoding";

    public AudioCodecs Codecs
    {
        get
        {
            CodecReads++;
            return Environment.CurrentManagedThreadId == _owner
                ? Supported
                : throw new WrongThreadException("DecodingBackend.Codecs", _owner, Environment.CurrentManagedThreadId);
        }
    }

    public Result<IAudioDevice> OpenDevice(in AudioDeviceRequest request, IAudioRenderer renderer) => throw new NotSupportedException();

    public void GetPlaybackDevices(List<AudioDeviceInfo> destination) => throw new NotSupportedException();

    public unsafe Result<IAudioDecoder> CreateDecoder(in AudioDecoderRequest request)
    {
        Requests.Add(request);
        Encoded = new ReadOnlySpan<byte>((void*)request.Data, (int)request.Length).ToArray();
        Result created = OnCreate?.Invoke(request) ?? Result.Success;
        return created.TryGetError(out EngineError error) ? error : new Result<IAudioDecoder>(new Decoder(this, request));
    }

    public void Dispose()
    {
    }

    private sealed class Decoder(DecodingBackend backend, AudioDecoderRequest request) : IAudioDecoder
    {
        private long _frame = request.Start.StartFrame;
        private long _given;
        private int _loops = request.Start.Loops;
        private bool _isDisposed;

        public Result<int> Decode(Span<float> destination)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            backend.Asked.Add(destination.Length / request.Format.Channels);
            int frames = 0;
            for (; frames * request.Format.Channels < destination.Length && _given != (backend.EndsAt ?? -1); frames++, _given++)
            {
                // Without an end of its own it goes on behind the last pass, with samples that no frame has.
                if (_frame == request.FrameCount)
                {
                    if (_loops == 0)
                    {
                        destination[(frames * request.Format.Channels)..].Fill(-1f);
                        frames = destination.Length / request.Format.Channels;
                        break;
                    }

                    _loops -= _loops > 0 ? 1 : 0;
                    _frame = request.Start.LoopStartFrame;
                }

                for (int channel = 0; channel < request.Format.Channels; channel++)
                {
                    destination[(frames * request.Format.Channels) + channel] = (2f * _frame) + channel;
                }

                _frame++;
            }

            return backend.OnDecode?.Invoke(frames) ?? frames;
        }

        public void Dispose()
        {
            _isDisposed = true;
            backend.Disposals++;
            backend.OnDispose?.Invoke();
        }
    }
}
