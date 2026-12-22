using System;
using System.IO;

namespace BrutalEngine.Assets.Tests.Packs;

/// <summary>
/// A read-only memory stream that counts its disposals, and can act as a stream that can't seek (every seek member
/// throws, as on a pipe), whose reads fail with an <see cref="IOException"/> from a given position on, that returns
/// fewer bytes than asked, or that ends early, as a file that shrank does.
/// </summary>
internal sealed class TrackingStream : MemoryStream
{
    private readonly bool _canSeek;
    private readonly long _failReadsFrom;

    public TrackingStream(byte[] bytes, bool canSeek = true, long failReadsFrom = long.MaxValue)
        : base(bytes, writable: false)
    {
        _canSeek = canSeek;
        _failReadsFrom = failReadsFrom;
    }

    /// <summary>What a read fails with from the failing position on.</summary>
    public Func<Exception> Failure { get; init; } = () => new IOException("Injected read failure.");

    /// <summary>The most bytes one read returns.</summary>
    public int MaxBytesPerRead { get; init; } = int.MaxValue;

    /// <summary>The position reads return no bytes from, as at a file's end. Settable once the pack is open.</summary>
    public long EndsAt { get; set; } = long.MaxValue;

    /// <summary>Called with the position and size of each read, before it.</summary>
    public Action<long, int>? BeforeRead { get; set; }

    /// <summary>Called with the position after each read.</summary>
    public Action<long>? AfterRead { get; set; }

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

    // Read(Span<byte>) of a type derived from MemoryStream calls this one, so every read of a block comes here.
    public override int Read(byte[] buffer, int offset, int count)
    {
        long position = base.Position;
        BeforeRead?.Invoke(position, count);
        if (FailsHere)
        {
            throw Failure();
        }

        int read = base.Read(buffer, offset, (int)Math.Min(Math.Min(count, MaxBytesPerRead), Math.Max(0, EndsAt - position)));
        AfterRead?.Invoke(position + read);
        return read;
    }

    public override int ReadByte() => FailsHere ? throw Failure() : base.ReadByte();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeCount++;
        }

        base.Dispose(disposing);
    }

    private bool FailsHere => base.Position >= _failReadsFrom;
}
