using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Importers.Tests;

/// <summary>
/// What an import reads through its context, and what is recorded of it (docs/design/asset-pipeline.md, section 2).
/// Most tests read each file both ways: as the import's source and as another file.
/// </summary>
public sealed class ImportContextReadTests
{
    private readonly TestFileSystem _files = new();
    private readonly VirtualFileSystem _mounts = new();
    private readonly ReadRecorder _reads = new();

    public ImportContextReadTests() => _mounts.Mount("res", _files);

    // The hashes are the examples published with FIPS 180-4: the empty message, "abc" and a million times "a".
    [Theory]
    [InlineData("res://a.txt", "", 1, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", true)]
    [InlineData("res://a.txt", "", 1, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", false)]
    [InlineData("res://deep/er/a.txt", "abc", 1, "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", true)]
    [InlineData("res://deep/er/a.txt", "abc", 1, "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", false)]
    [InlineData("res://deep/a", "a", 1_000_000, "cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0", true)]
    [InlineData("res://deep/a", "a", 1_000_000, "cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0", false)]
    public void Read_ReturnsAndRecords(string path, string text, int repeats, string sha256, bool asSource)
    {
        byte[] contents = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(text, repeats)));
        Write(path, contents);

        Result<ReadOnlyMemory<byte>> read = Read(path, asSource);

        Assert.Equal(contents, read.Value.Span);
        ImportRead record = Assert.Single(_reads.ToList());
        Assert.Equal(path, record.Path.ToString());
        Assert.Equal(ImportReadKind.File, record.Kind);
        Assert.Equal(contents.Length, record.Length);
        Assert.Equal(sha256, Convert.ToHexStringLower(record.Sha256.Span));
    }

    [Theory]
    [InlineData("res://no.txt", true, true)]
    [InlineData("res://no.txt", true, false)]
    [InlineData("res://folder/no.txt", true, true)]
    [InlineData("res://folder/no.txt", true, false)]
    [InlineData("res://folder/a.txt/below", true, false)]
    [InlineData("res://folder", true, true)]
    [InlineData("res://folder", true, false)]
    [InlineData("res://", true, false)]
    [InlineData("res://folder/a.txt", false, true)]
    [InlineData("res://folder/a.txt", false, false)]
    public void Missing_IsRecordedAsAbsent(string path, bool isMounted, bool asSource)
    {
        Write("res://folder/a.txt", [1]);
        if (!isMounted)
        {
            Assert.True(_mounts.Unmount("res"));
        }

        EngineError error = Read(path, asSource).Error;

        // The file system's own failure, unchanged.
        Assert.Equal(ErrorKind.NotFound, error.Kind);
        Assert.Equal(_mounts.OpenRead(VfsPath.Parse(path)).Error, error);
        ImportRead record = Assert.Single(_reads.ToList());
        Assert.Equal(path, record.Path.ToString());
        Assert.Equal(ImportReadKind.Absent, record.Kind);
        Assert.Equal(0, record.Length);
        Assert.True(record.Sha256.IsEmpty);
    }

    // The file is there and can be opened, so only the context's own check refuses it.
    [Theory]
    [InlineData("user://a")]
    [InlineData("user://res/a")]
    [InlineData("re://a")]
    [InlineData("res2://deep/a")]
    public void OtherSchemes_AreRefused(string path)
    {
        Write(path, [1]);
        _mounts.Mount(VfsPath.Parse(path).Scheme, _files);
        EngineError expected = new(ErrorKind.InvalidData, $"'{path}' can't be read in an import: only res:// files can");

        Assert.Equal(expected, Read(path, asSource: false).Error);
        Assert.Equal(expected, Read(path, asSource: true).Error);

        Assert.Equal(0, _files.Opens);
        Assert.Empty(_reads.ToList());
    }

    [Fact]
    public void DefaultPath_Throws()
    {
        ImportContext context = Context("res://a");

        ArgumentException thrown = Assert.Throws<ArgumentException>("path", () => context.ReadFile(default));

        Assert.Contains("default(VfsPath)", thrown.Message, StringComparison.Ordinal);
        Assert.Empty(_reads.ToList());
    }

    [Theory]
    [InlineData(ErrorKind.Io)]
    [InlineData(ErrorKind.Unavailable)]
    [InlineData(ErrorKind.Unsupported)]
    public void IoFailures_AreNotRecorded(ErrorKind kind)
    {
        Write("res://deep/a", [1, 2, 3, 4]);
        EngineError error = new(kind, "the file system's own message", 5);
        _files.OpenError = error;

        Assert.Equal(error, Read("res://deep/a", asSource: true).Error);
        Assert.Equal(error, Read("res://deep/a", asSource: false).Error);

        Assert.Empty(_reads.ToList());
    }

    /// <summary>What a stream throws half way: null for nothing, the two kinds of I/O failure, and a bug.</summary>
    public static TheoryData<Exception?> StreamErrors =>
    [
        (Exception?)null,
        new IOException("the disk is gone", 7),
        new UnauthorizedAccessException("not any more"),
        new InvalidOperationException("a bug"),
    ];

    [Theory]
    [MemberData(nameof(StreamErrors))]
    public void Streams_AreDisposed(Exception? error)
    {
        byte[] contents = [1, 2, 3, 4];
        Write("res://deep/a", contents);
        _files.ReadError = error;

        foreach (bool asSource in new[] { true, false })
        {
            if (error is InvalidOperationException)
            {
                Assert.Same(error, Assert.Throws<InvalidOperationException>(() => Read("res://deep/a", asSource)));
            }
            else if (error is not null)
            {
                Assert.Equal(
                    new EngineError(ErrorKind.Io, $"'res://deep/a' can't be read: {error.Message}", error.HResult),
                    Read("res://deep/a", asSource).Error);
            }
            else
            {
                Assert.Equal(contents, Read("res://deep/a", asSource).Value.Span);
            }
        }

        Assert.Equal(2, _files.Streams);
        Assert.Equal(0, _files.OpenStreams);
        Assert.Equal(error is null ? 1 : 0, _reads.ToList().Count);
    }

    [Fact]
    public void Records_AreOrdinal()
    {
        // In ordinal order. By culture, B would come after a; by folders, a/z before a-b/x.
        string[] expected = ["res://B", "res://a-b/x", "res://a.png", "res://a/z", "res://a/z.meta", "res://b", "res://\u00E9"];
        foreach (string path in expected.Where(p => !p.EndsWith(".meta", StringComparison.Ordinal)))
        {
            Write(path, [1]);
        }

        IEnumerable<string>[] orders = [expected, expected.Reverse(), expected.Skip(3).Concat(expected.Take(3))];
        foreach (IEnumerable<string> order in orders)
        {
            ReadRecorder reads = new();
            ImportContext context = Context("res://a.png", reads);
            foreach (string path in order)
            {
                _ = path == "res://a.png" ? context.ReadSource() : context.ReadFile(VfsPath.Parse(path));
            }

            Assert.Equal(expected, reads.ToList().Select(r => r.Path.ToString()));
            Assert.Equal(["res://a/z.meta"], reads.ToList().Where(r => r.Kind == ImportReadKind.Absent).Select(r => r.Path.ToString()));
        }
    }

    [Fact]
    public void ReadAgain_ReadsTheFileIntoNewMemory()
    {
        Write("res://deep/a", "abc"u8);
        ImportContext context = Context("res://deep/a");
        Assert.True(MemoryMarshal.TryGetArray(context.ReadSource().Value, out ArraySegment<byte> first));

        // The memory is the importer's own: what it does with it changes neither the record nor what is read later.
        first.AsSpan().Clear();

        Assert.Equal("abc"u8, context.ReadSource().Value.Span);
        Assert.Equal("abc"u8, context.ReadFile(VfsPath.Parse("res://deep/a")).Value.Span);
        Assert.Equal(3, _files.Streams);
        Assert.Equal(
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            Convert.ToHexStringLower(Assert.Single(_reads.ToList()).Sha256.Span));
    }

    /// <summary>What a path has for the first and the second read: a file's bytes, nothing, or a directory.</summary>
    [Theory]
    [InlineData("abc", "abc", null)]
    [InlineData("nothing", "nothing", ErrorKind.NotFound)]
    [InlineData("nothing", "directory", ErrorKind.NotFound)]
    [InlineData("abc", "abd", ErrorKind.Unavailable)]
    [InlineData("abc", "ab", ErrorKind.Unavailable)]
    [InlineData("abc", "abcd", ErrorKind.Unavailable)]
    [InlineData("abc", "nothing", ErrorKind.Unavailable)]
    [InlineData("abc", "directory", ErrorKind.Unavailable)]
    [InlineData("nothing", "abc", ErrorKind.Unavailable)]
    [InlineData("nothing", "", ErrorKind.Unavailable)]
    [InlineData("", "nothing", ErrorKind.Unavailable)]
    public void SecondRead_MustMatch(string first, string second, ErrorKind? expected)
    {
        var path = VfsPath.Parse("res://deep/a");
        ImportContext context = Context("res://deep/a");
        Put(first);
        Result<ReadOnlyMemory<byte>> before = context.ReadSource();
        ImportRead record = Assert.Single(_reads.ToList());

        Put(second);
        Result<ReadOnlyMemory<byte>> after = context.ReadFile(path);

        Assert.Equal(expected, after.TryGetError(out EngineError error) ? error.Kind : null);
        if (expected == ErrorKind.Unavailable)
        {
            Assert.Equal("'res://deep/a' changed during the import", error.Message);
        }

        // The record is of what the import was given first. Once that is back, it can be read again.
        ImportRead kept = Assert.Single(_reads.ToList());
        Assert.Equal((record.Kind, record.Length), (kept.Kind, kept.Length));
        Assert.Equal(record.Sha256.Span, kept.Sha256.Span);
        Put(first);
        Assert.Equal(before.IsSuccess, context.ReadFile(path).IsSuccess);

        void Put(string state)
        {
            _ = _files.Delete(path.RelativePath);
            if (state == "directory")
            {
                Assert.True(_files.CreateDirectory(path.RelativePath).IsSuccess);
            }
            else if (state != "nothing")
            {
                Write(path.ToString(), Encoding.ASCII.GetBytes(state));
            }
        }
    }

    /// <summary>
    /// What several records of one path come to. <c>abc</c> is a file that was read, <c>=3</c> one that was too long,
    /// <c>>3</c> one of which only that it has at least 3 bytes is known, and <c>-</c> no file.
    /// </summary>
    [Theory]
    [InlineData("abc abc", "abc")]
    [InlineData("- -", "-")]
    [InlineData("=3 =3", "=3")]
    [InlineData("=3 =4", null)]
    [InlineData("=4 =3", null)]
    [InlineData("- =3", null)]
    [InlineData("- >3", null)]
    [InlineData("=3 -", null)]
    [InlineData(">3 -", null)]
    [InlineData("abc =3", "abc")] // The hash is kept, or added once the file could be read.
    [InlineData("=3 abc", "abc")]
    [InlineData("abc >2", "abc")]
    [InlineData(">2 abc", "abc")]
    [InlineData("abc >3", "abc")]
    [InlineData(">3 abc", "abc")]
    [InlineData("abc =4", null)]
    [InlineData("=4 abc", null)]
    [InlineData("abc >4", null)]
    [InlineData(">4 abc", null)]
    [InlineData("=3 >3", "=3")]
    [InlineData("=3 >4", null)]
    [InlineData(">4 =3", null)]
    [InlineData(">2 >4", "=4")] // The most that is known.
    [InlineData(">4 >2", "=4")]
    [InlineData(">2 >4 =3", null)]
    [InlineData(">4 >2 =3", null)]
    [InlineData("=3 >2 >4", null)] // That the length is exactly 3 isn't forgotten.
    [InlineData(">3 =3 >4", null)]
    [InlineData("=3 >3 >4", null)]
    [InlineData("=3 abc abd", null)]
    public void Recorder_ComparesWhatIsKnown(string reads, string? expected)
    {
        var path = VfsPath.Parse("res://deep/a");
        string[] steps = reads.Split(' ');

        // Another path's records don't count.
        Assert.True(_reads.AddAbsent(VfsPath.Parse("res://deep/A")).IsSuccess);
        foreach (string step in steps[..^1])
        {
            Assert.True(Add(step).IsSuccess);
        }

        Result last = Add(steps[^1]);

        Assert.Equal(expected is null, last.TryGetError(out EngineError error));
        if (expected is null)
        {
            Assert.Equal(new EngineError(ErrorKind.Unavailable, "'res://deep/a' changed during the import"), error);
            return;
        }

        ImportRead record = Assert.Single(_reads.ToList(), r => r.Path == path);
        (ImportReadKind kind, long length, byte[] hash) = expected[0] switch
        {
            '-' => (ImportReadKind.Absent, 0L, Array.Empty<byte>()),
            '=' => (ImportReadKind.File, expected[1] - '0', Array.Empty<byte>()),
            _ => (ImportReadKind.File, expected.Length, SHA256.HashData(Encoding.ASCII.GetBytes(expected))),
        };
        Assert.Equal((kind, length), (record.Kind, record.Length));
        Assert.Equal(hash, record.Sha256.Span);

        Result Add(string step) => step[0] switch
        {
            '-' => _reads.AddAbsent(path),
            '=' or '>' => _reads.AddTooLong(path, step[1] - '0', isExact: step[0] == '='),
            _ => _reads.AddFile(path, Encoding.ASCII.GetBytes(step)),
        };
    }

    private void Write(string path, ReadOnlySpan<byte> contents) =>
        Assert.True(_files.WriteAllBytes(VfsPath.Parse(path).RelativePath, contents).IsSuccess);

    /// <summary>Reads a file in a context of its own: as its source, or as another file.</summary>
    private Result<ReadOnlyMemory<byte>> Read(string path, bool asSource) =>
        asSource ? Context(path).ReadSource() : Context("res://not/read").ReadFile(VfsPath.Parse(path));

    private ImportContext Context(string source, ReadRecorder? reads = null) =>
        new(_mounts, reads ?? _reads, VfsPath.Parse(source), default, default, new ImportLimits(), TestContext.Current.CancellationToken);
}
