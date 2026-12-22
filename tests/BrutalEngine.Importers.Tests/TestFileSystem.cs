using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers.Tests;

/// <summary>
/// An <see cref="InMemoryFileSystem"/> that counts what is opened, what stays open, what is read and what is listed. Its
/// streams can't seek, and nothing fails, unless a test says so: then they claim a length, true or not, give their bytes
/// in pieces, or throw, and its directories have other entries, or the same in another order.
/// </summary>
internal sealed class TestFileSystem : IFileSystem
{
    private readonly InMemoryFileSystem _files = new();

    /// <summary>How often <see cref="OpenRead"/> was called, successful or not.</summary>
    public int Opens { get; private set; }

    /// <summary>How many streams were handed out.</summary>
    public int Streams { get; private set; }

    /// <summary>How many of them aren't disposed.</summary>
    public int OpenStreams { get; private set; }

    /// <summary>How often a stream was read from, reads at its end included.</summary>
    public int Reads { get; private set; }

    /// <summary>How often <see cref="List"/> was called, successful or not.</summary>
    public int Lists { get; private set; }

    /// <summary>The most bytes that one read of a stream asked for.</summary>
    public int LargestRead { get; private set; }

    /// <summary>What <see cref="OpenRead"/> fails with instead of opening anything.</summary>
    public EngineError? OpenError { get; set; }

    /// <summary>What <see cref="OpenRead"/> throws, which a file system shouldn't do for a failure.</summary>
    public Exception? OpenException { get; set; }

    /// <summary>What <see cref="GetEntryKind"/> fails with.</summary>
    public EngineError? KindError { get; set; }

    /// <summary>What <see cref="List"/> gives for a directory, given its entries in ordinal order, or what it throws.</summary>
    public Func<IReadOnlyList<VfsEntry>, Result<IReadOnlyList<VfsEntry>>>? Listed { get; set; }

    /// <summary>What every stream throws once it has given half of its bytes.</summary>
    public Exception? ReadError { get; set; }

    /// <summary>What every stream throws when it is disposed, after it has let go of the file.</summary>
    public Exception? DisposeError { get; set; }

    /// <summary>
    /// The length a stream claims, given its real one, or what it throws instead. Null: the stream can't seek, so it
    /// claims none.
    /// </summary>
    public Func<int, long>? ClaimedLength { get; set; }

    /// <summary>How many zero bytes every file has instead of its own, made as they are read. Null: it has its own.</summary>
    public long? GeneratedLength { get; set; }

    /// <summary>The most bytes one read gives.</summary>
    public int MaxRead { get; set; } = int.MaxValue;

    /// <summary>Where a stream gives no bytes for one read before it goes on.</summary>
    public int? GapAt { get; set; }

    public bool IsReadOnly => _files.IsReadOnly;

    public Result<Stream> OpenRead(string relativePath)
    {
        Opens++;
        if (OpenException is { } exception)
        {
            throw exception;
        }

        if (OpenError is { } error)
        {
            return error;
        }

        Result<byte[]> contents = _files.ReadAllBytes(relativePath);
        if (contents.IsFailure)
        {
            return contents.Error;
        }

        Streams++;
        OpenStreams++;
        return new TestStream(this, contents.Value);
    }

    public Result<byte[]> ReadAllBytes(string relativePath) => _files.ReadAllBytes(relativePath);

    public Result<VfsEntryKind> GetEntryKind(string relativePath) => KindError is { } error ? error : _files.GetEntryKind(relativePath);

    public Result WriteAllBytes(string relativePath, ReadOnlySpan<byte> contents) => _files.WriteAllBytes(relativePath, contents);

    public Result Delete(string relativePath) => _files.Delete(relativePath);

    public Result CreateDirectory(string relativePath) => _files.CreateDirectory(relativePath);

    public Result<IReadOnlyList<VfsEntry>> List(string relativePath)
    {
        Lists++;
        Result<IReadOnlyList<VfsEntry>> listed = _files.List(relativePath);
        return Listed is { } change && listed.TryGetValue(out IReadOnlyList<VfsEntry>? entries) ? change(entries) : listed;
    }

    /// <summary>A stream over one file's bytes that behaves as its file system says.</summary>
    private sealed class TestStream(TestFileSystem owner, byte[] contents) : Stream
    {
        private int _position;
        private long _generated;
        private bool _isAfterGap;
        private bool _isDisposed;

        public override bool CanRead => true;

        public override bool CanSeek => owner.ClaimedLength is not null;

        public override bool CanWrite => false;

        public override long Length => (owner.ClaimedLength ?? throw new NotSupportedException())(contents.Length);

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            owner.Reads++;
            owner.LargestRead = Math.Max(owner.LargestRead, count);
            if (owner.GeneratedLength is { } length)
            {
                int zeros = (int)Math.Min(count, length - _generated);
                buffer.AsSpan(offset, zeros).Clear();
                _generated += zeros;
                return zeros;
            }

            int end = contents.Length;
            if (owner.ReadError is { } error)
            {
                end /= 2;
                if (_position == end)
                {
                    throw error;
                }
            }

            if (_position < owner.GapAt)
            {
                end = Math.Min(end, owner.GapAt.Value);
            }
            else if (_position == owner.GapAt && !_isAfterGap)
            {
                _isAfterGap = true;
                return 0;
            }

            int read = Math.Min(Math.Min(count, owner.MaxRead), end - _position);
            contents.AsSpan(_position, read).CopyTo(buffer.AsSpan(offset));
            _position += read;
            return read;
        }

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_isDisposed)
            {
                _isDisposed = true;
                owner.OpenStreams--;
                if (owner.DisposeError is { } error)
                {
                    throw error;
                }
            }

            base.Dispose(disposing);
        }
    }
}
