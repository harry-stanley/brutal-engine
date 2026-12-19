using System;
using System.IO;

namespace BrutalEngine.Assets.Tests.Packs;

/// <summary>
/// A read-only memory stream that counts its disposals, and can act as a stream that can't seek (every seek member
/// throws, as on a pipe) or whose reads fail with an <see cref="IOException"/>.
/// </summary>
internal sealed class TrackingStream : MemoryStream
{
    private readonly bool _canSeek;
    private readonly bool _failReads;

    public TrackingStream(byte[] bytes, bool canSeek = true, bool failReads = false)
        : base(bytes, writable: false)
    {
        _canSeek = canSeek;
        _failReads = failReads;
    }

    /// <summary>How many times <see cref="Stream.Dispose()"/> reached this stream.</summary>
    public int DisposeCount { get; private set; }

    public override bool CanSeek => _canSeek && base.CanSeek;

    public override long Length => _canSeek ? base.Length : throw new NotSupportedException("The stream can't seek.");

    public override long Position
    {
        get => _canSeek ? base.Position : throw new NotSupportedException("The stream can't seek.");
        set
        {
            if (!_canSeek)
            {
                throw new NotSupportedException("The stream can't seek.");
            }

            base.Position = value;
        }
    }

    public override long Seek(long offset, SeekOrigin loc) =>
        _canSeek ? base.Seek(offset, loc) : throw new NotSupportedException("The stream can't seek.");

    public override int Read(byte[] buffer, int offset, int count) =>
        _failReads ? throw new IOException("Injected read failure.") : base.Read(buffer, offset, count);

    public override int Read(Span<byte> buffer) =>
        _failReads ? throw new IOException("Injected read failure.") : base.Read(buffer);

    public override int ReadByte() =>
        _failReads ? throw new IOException("Injected read failure.") : base.ReadByte();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeCount++;
        }

        base.Dispose(disposing);
    }
}
