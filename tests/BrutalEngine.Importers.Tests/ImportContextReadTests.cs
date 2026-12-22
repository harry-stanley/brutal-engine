using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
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
    // More than any file here has. The defaults, up to 1 GiB, would let a reader that takes its buffer's size from a limit
    // use up the memory before a test fails.
    private static readonly ImportLimits _wideLimits = new() { MaxSourceBytes = 32L << 20, MaxReadBytes = 32L << 20 };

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

    // A failure would be a result, so even an IOException is a bug of the file system here.
    [Fact]
    public void OpenThrows_ReachesTheCaller()
    {
        Write("res://deep/a", [1]);
        IOException thrown = new("a bug");
        _files.OpenException = thrown;

        Assert.Same(thrown, Assert.Throws<IOException>(() => Read("res://deep/a", asSource: true)));
        Assert.Same(thrown, Assert.Throws<IOException>(() => Read("res://deep/a", asSource: false)));

        Assert.Empty(_reads.ToList());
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

    // Each limit, with each kind of stream: one that knows its length, one that doesn't, and two that claim a wrong one.
    [Theory]
    [InlineData(nameof(ImportLimits.MaxSourceBytes), "known", true)]
    [InlineData(nameof(ImportLimits.MaxSourceBytes), "unknown", true)]
    [InlineData(nameof(ImportLimits.MaxSourceBytes), "too short", true)]
    [InlineData(nameof(ImportLimits.MaxSourceBytes), "negative", true)]
    [InlineData(nameof(ImportLimits.MaxReadBytes), "known", true)]
    [InlineData(nameof(ImportLimits.MaxReadBytes), "unknown", true)]
    [InlineData(nameof(ImportLimits.MaxReadBytes), "known", false)]
    [InlineData(nameof(ImportLimits.MaxReadBytes), "unknown", false)]
    [InlineData(nameof(ImportLimits.MaxReadBytes), "too short", false)]
    [InlineData(nameof(ImportLimits.MaxReadBytes), "negative", false)]
    public void Limits_BothSides(string limit, string claim, bool asSource)
    {
        bool isSourceLimit = limit == nameof(ImportLimits.MaxSourceBytes);
        ImportLimits limits = isSourceLimit ? new() { MaxSourceBytes = 10 } : new() { MaxReadBytes = 10 };
        byte[] fits = Random(10);
        Write("res://deep/fits", fits);
        Write("res://deep/long", Random(11));
        Claim(claim);

        Assert.Equal(fits, Read("res://deep/fits", asSource, limits).Value.Span);
        EngineError error = Read("res://deep/long", asSource, limits).Error;

        string length = claim == "known" ? "11" : "at least 11";
        string over = isSourceLimit ? "the MaxSourceBytes of 10" : "the 10 left of the MaxReadBytes of 10";
        Assert.Equal(new EngineError(ErrorKind.InvalidData, $"'res://deep/long' is too long: its length is {length}, over {over}"), error);
        IReadOnlyList<ImportRead> records = _reads.ToList();
        Assert.Equal([(10, 32), (11, 0)], records.Select(r => (r.Length, r.Sha256.Length)));
        Assert.Equal([ImportReadKind.File, ImportReadKind.File], records.Select(r => r.Kind));
        Assert.Equal(0, _files.OpenStreams);
    }

    // The tightest limit is the one that is named: MaxSourceBytes when both are the same.
    [Theory]
    [InlineData(10, 9, "the MaxSourceBytes of 9")]
    [InlineData(10, 10, "the MaxSourceBytes of 10")]
    [InlineData(10, 11, "the 10 left of the MaxReadBytes of 10")]
    public void Source_OverBothLimits_NamesTheTightest(long maxReadBytes, long maxSourceBytes, string over)
    {
        Write("res://deep/a", Random(20));
        Claim("known");
        ImportLimits limits = new() { MaxReadBytes = maxReadBytes, MaxSourceBytes = maxSourceBytes };

        Assert.EndsWith($"its length is 20, over {over}", Read("res://deep/a", asSource: true, limits).Error.Message, StringComparison.Ordinal);
    }

    // The source's limit isn't one of another file, even when it is the same number.
    [Fact]
    public void File_OverTheNumberOfBothLimits_NamesMaxReadBytes()
    {
        Write("res://deep/a", Random(11));
        Claim("known");

        EngineError error = Read("res://deep/a", asSource: false, new ImportLimits { MaxReadBytes = 10, MaxSourceBytes = 10 }).Error;

        Assert.Equal("'res://deep/a' is too long: its length is 11, over the 10 left of the MaxReadBytes of 10", error.Message);
    }

    // The last row is past what an array can hold, which the largest MaxReadBytes would allow.
    [Theory]
    [InlineData(1L << 30, 1L << 30, true, "the MaxSourceBytes of 268435456")]
    [InlineData(1L << 30, (1L << 30) - 1, false, "the 1073741823 left of the MaxReadBytes of 1073741823")]
    [InlineData(2_147_483_592, long.MaxValue, false, "the 2147483591 that an array can hold")]
    public void HugeClaim_IsNeverRead(long claimed, long maxReadBytes, bool asSource, string over)
    {
        Write("res://deep/a", [1, 2, 3]);
        _files.ClaimedLength = _ => claimed;
        ImportLimits limits = new() { MaxReadBytes = maxReadBytes };

        long before = GC.GetAllocatedBytesForCurrentThread();
        EngineError error = Read("res://deep/a", asSource, limits).Error;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(new EngineError(ErrorKind.InvalidData, $"'res://deep/a' is too long: its length is {claimed}, over {over}"), error);
        Assert.Equal(1, _files.Streams);
        Assert.Equal(0, _files.Reads);
        Assert.InRange(allocated, 0, 100_000);
        ImportRead record = Assert.Single(_reads.ToList());
        Assert.Equal((ImportReadKind.File, claimed, 0), (record.Kind, record.Length, record.Sha256.Length));
    }

    // Whatever a stream claims within the limits, the bytes it gives are what is returned and recorded.
    [Theory]
    [InlineData("known", int.MaxValue)]
    [InlineData("known", 7_000)]
    [InlineData("unknown", int.MaxValue)]
    [InlineData("unknown", 7_000)]
    [InlineData("too short", int.MaxValue)]
    [InlineData("too long", int.MaxValue)]
    [InlineData("too long", 7_000)]
    [InlineData("negative", int.MaxValue)]
    [InlineData("not supported", int.MaxValue)]
    public void AnyStream_IsReadToItsEnd(string claim, int maxRead)
    {
        Claim(claim);
        _files.MaxRead = maxRead;
        ImportContext context = Context("res://not/read", limits: _wideLimits);

        // The reader's buffer starts at 64 KiB and doubles.
        foreach (int length in new[] { 0, 1, 65_535, 65_536, 65_537, 131_072, 131_073, 400_000 })
        {
            byte[] contents = Random(length);
            var path = VfsPath.Parse($"res://deep/{length}");
            Write(path.ToString(), contents);

            Assert.Equal(contents, context.ReadFile(path).Value.Span);

            ImportRead record = Assert.Single(_reads.ToList(), r => r.Path == path);
            Assert.Equal(length, record.Length);
            Assert.Equal(SHA256.HashData(contents), record.Sha256.Span);
        }
    }

    // Far too long for a file inside the reader's first buffer and for one past it, and far too short: the buffer must not
    // grow by a byte at a time once the claim is passed. Then no claim, where the limit must not decide the size either; it
    // is 32 MiB, so that a reader that breaks this fails here instead of using up the memory.
    [Theory]
    [InlineData(2_147_483_591L, long.MaxValue, 3)]
    [InlineData(2_147_483_591L, long.MaxValue, 70_000)]
    [InlineData(1L, long.MaxValue, 100_000)]
    [InlineData(null, 32L << 20, 3)]
    [InlineData(null, 32L << 20, 70_000)]
    public void WrongClaimWithinTheLimits_AllocatesLittle(long? claimed, long maxReadBytes, int length)
    {
        Write("res://deep/a", Random(length));
        _files.ClaimedLength = claimed is { } claim ? _ => claim : null;
        ImportContext context = Context("res://not/read", limits: new ImportLimits { MaxReadBytes = maxReadBytes });

        long before = GC.GetAllocatedBytesForCurrentThread();
        Result<ReadOnlyMemory<byte>> read = context.ReadFile(VfsPath.Parse("res://deep/a"));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(length, read.Value.Length);
        Assert.Equal(length, Assert.Single(_reads.ToList()).Length);
        Assert.InRange(allocated, 0, 1_000_000);
    }

    // A read that gives nothing is a stream's end, even when its length says otherwise.
    [Theory]
    [InlineData("known")]
    [InlineData("unknown")]
    public void EmptyRead_IsTheEnd(string claim)
    {
        Write("res://deep/a", [1, 2, 3, 4]);
        _files.GapAt = 2;
        Claim(claim);

        Assert.Equal([1, 2], Read("res://deep/a", asSource: false).Value.ToArray());
        Assert.Equal(2, Assert.Single(_reads.ToList()).Length);
    }

    [Theory]
    [InlineData("known", "")]
    [InlineData("unknown", "at least ")]
    public void ReadBytes_AreShared(string claim, string atLeast)
    {
        Write("res://deep/source", Random(2));
        Write("res://deep/three", Random(3));
        Write("res://deep/two", Random(2));
        Write("res://deep/one", Random(1));
        Write("res://deep/empty", []);
        Claim(claim);
        ImportContext context = Context("res://deep/source", limits: new ImportLimits { MaxReadBytes = 9 });

        // A repeated read costs its bytes again: 2 + 3 + 3 of 9 are used, 1 is left.
        Assert.True(context.ReadSource().IsSuccess);
        Assert.True(ReadFile("three").IsSuccess);
        Assert.True(ReadFile("three").IsSuccess);
        Assert.Equal($"'res://deep/two' is too long: its length is {atLeast}2, over the 1 left of the MaxReadBytes of 9", ReadFile("two").Error.Message);
        Assert.Equal($"'res://deep/source' is too long: its length is {atLeast}2, over the 1 left of the MaxReadBytes of 9", context.ReadSource().Error.Message);

        // A smaller file still fits, and an empty one always does.
        Assert.True(ReadFile("one").IsSuccess);
        Assert.True(ReadFile("empty").IsSuccess);
        Assert.Equal($"'res://deep/one' is too long: its length is {atLeast}1, over the 0 left of the MaxReadBytes of 9", ReadFile("one").Error.Message);

        // The files that were read before they were refused keep their hashes.
        Assert.Equal(
            [("empty", 0, 32), ("one", 1, 32), ("source", 2, 32), ("three", 3, 32), ("two", 2, 0)],
            _reads.ToList().Select(r => (r.Path.Name, r.Length, r.Sha256.Length)));

        Result<ReadOnlyMemory<byte>> ReadFile(string name) => context.ReadFile(VfsPath.Parse("res://deep/" + name));
    }

    [Fact]
    public void ReadFiles_AreCounted()
    {
        Write("res://deep/a", [1]);
        ImportContext context = Context("res://deep/a", limits: _wideLimits with { MaxReadFiles = 4 });
        for (int i = 1; i <= 4; i++)
        {
            Assert.True(context.ReadSource().IsSuccess);
            Assert.True(context.ReadFile(VfsPath.Parse("res://deep/a")).IsSuccess);
        }

        int opens = _files.Opens;
        Assert.Equal(
            new EngineError(ErrorKind.InvalidData, "'res://deep/no' can't be read: the import has made the 4 reads that MaxReadFiles allows"),
            context.ReadFile(VfsPath.Parse("res://deep/no")).Error);

        // Refused before it was looked for, so there is nothing to record. The source isn't counted.
        Assert.Equal(opens, _files.Opens);
        Assert.Equal("res://deep/a", Assert.Single(_reads.ToList()).Path.ToString());
        Assert.True(context.ReadSource().IsSuccess);

        // A path that can't be read at all is refused for that.
        Assert.Contains("only res:// files", context.ReadFile(VfsPath.Parse("user://a")).Error.Message, StringComparison.Ordinal);
    }

    /// <summary>What a failed <c>ReadFile</c> does, and what it costs of <c>MaxReadFiles</c>.</summary>
    [Theory]
    [InlineData("absent", ErrorKind.NotFound, 1)]
    [InlineData("too long", ErrorKind.InvalidData, 1)]
    [InlineData("too long, unknown length", ErrorKind.InvalidData, 1)]
    [InlineData("open fails", ErrorKind.Io, 1)]
    [InlineData("read fails", ErrorKind.Io, 1)]
    [InlineData("changed", ErrorKind.Unavailable, 1)]
    [InlineData("other scheme", ErrorKind.InvalidData, 0)]
    [InlineData("default path", null, 0)]
    public void FailedRead_CostsOneFileAndNoBytes(string failure, ErrorKind? kind, int files)
    {
        Write("res://deep/a", Random(8));
        Write("res://deep/ten", Random(10));
        Write("res://deep/eleven", Random(11));
        _mounts.Mount("user", _files);
        ImportContext context = Context("res://deep/empty", limits: new ImportLimits { MaxReadBytes = 10, MaxReadFiles = files + 1 });
        if (failure == "changed")
        {
            // The source doesn't count as a file, and an empty one costs no bytes.
            Write("res://deep/empty", []);
            Assert.True(context.ReadSource().IsSuccess);
            Write("res://deep/empty", [1]);
        }

        if (failure == "too long")
        {
            Claim("known");
        }

        _files.OpenError = failure == "open fails" ? new EngineError(ErrorKind.Io, "no") : null;
        _files.ReadError = failure == "read fails" ? new IOException("no") : null;
        string? path = failure switch
        {
            "absent" => "res://deep/no",
            "changed" => "res://deep/empty",
            "other scheme" => "user://deep/a",
            "default path" => null,
            "open fails" or "read fails" => "res://deep/a",
            _ => "res://deep/eleven",
        };
        if (path is null)
        {
            Assert.Throws<ArgumentException>("path", () => context.ReadFile(default));
        }
        else
        {
            Assert.Equal(kind, context.ReadFile(VfsPath.Parse(path)).Error.Kind);
        }

        _files.OpenError = null;
        _files.ReadError = null;

        // All 10 bytes are left, and one file. The read after that is one too many.
        Assert.Equal(10, context.ReadFile(VfsPath.Parse("res://deep/ten")).Value.Length);
        Assert.Contains("MaxReadFiles", context.ReadFile(VfsPath.Parse("res://deep/ten")).Error.Message, StringComparison.Ordinal);
    }

    // Too long now, but it can be told that it wasn't before: that it changed is what is wrong with it.
    [Theory]
    [InlineData("known")]
    [InlineData("unknown")]
    public void SecondRead_GrownTooLong_Changed(string claim)
    {
        var path = VfsPath.Parse("res://deep/a");
        ImportContext context = Context("res://deep/a", limits: new ImportLimits { MaxReadBytes = 10 });
        Claim(claim);
        Write("res://deep/a", Random(3));
        Assert.True(context.ReadSource().IsSuccess);

        Write("res://deep/a", Random(20));

        Assert.Equal(new EngineError(ErrorKind.Unavailable, "'res://deep/a' changed during the import"), context.ReadFile(path).Error);
        Assert.Equal((3, 32), Assert.Single(_reads.ToList().Select(r => (r.Length, r.Sha256.Length))));
    }

    // Refused as the source, the same file can be read under the wider limit. All that is known of its length until then is
    // that it is over the source's limit, which isn't a length to compare with.
    [Fact]
    public void RefusedSource_OfUnknownLength_CanBeReadAsAFile()
    {
        byte[] contents = Random(20);
        ImportContext context = Context("res://deep/a", limits: new ImportLimits { MaxSourceBytes = 10, MaxReadBytes = 1000 });
        Claim("unknown");
        Write("res://deep/a", contents);
        Assert.Equal(ErrorKind.InvalidData, context.ReadSource().Error.Kind);

        Assert.Equal(contents, context.ReadFile(VfsPath.Parse("res://deep/a")).Value.Span);

        ImportRead record = Assert.Single(_reads.ToList());
        Assert.Equal(20, record.Length);
        Assert.Equal(SHA256.HashData(contents), record.Sha256.Span);
    }

    // A claimed length is one to compare with, although nothing of the file was read.
    [Fact]
    public void RefusedSource_OfKnownLength_GrownSince_Changed()
    {
        ImportContext context = Context("res://deep/a", limits: new ImportLimits { MaxSourceBytes = 10, MaxReadBytes = 1000 });
        Claim("known");
        Write("res://deep/a", Random(20));
        Assert.Equal(ErrorKind.InvalidData, context.ReadSource().Error.Kind);

        Write("res://deep/a", Random(25));

        Assert.Equal(
            new EngineError(ErrorKind.Unavailable, "'res://deep/a' changed during the import"),
            context.ReadFile(VfsPath.Parse("res://deep/a")).Error);
        Assert.Equal((20, 0), Assert.Single(_reads.ToList().Select(r => (r.Length, r.Sha256.Length))));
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

    /// <summary>Where a stream throws, besides in the middle of a read, and whether that is an I/O failure.</summary>
    [Theory]
    [InlineData("length", 3)]
    [InlineData("dispose", 3)]
    [InlineData("dispose", 11)]
    public void StreamThrowsOutsideARead_IsIo(string where, int length)
    {
        Write("res://deep/a", Random(length));
        IOException thrown = new("the disk is gone", 7);
        _files.ClaimedLength = n => where == "length" ? throw thrown : n;
        _files.DisposeError = where == "dispose" ? thrown : null;

        foreach (bool asSource in new[] { true, false })
        {
            Assert.Equal(
                new EngineError(ErrorKind.Io, "'res://deep/a' can't be read: the disk is gone", 7),
                Read("res://deep/a", asSource, new ImportLimits { MaxReadBytes = 10 }).Error);
        }

        Assert.Equal(2, _files.Streams);
        Assert.Equal(0, _files.OpenStreams);
        Assert.Empty(_reads.ToList());
    }

    [Fact]
    public void Cancelled_OpensNothing()
    {
        Write("res://deep/a", [1]);
        using CancellationTokenSource source = new();
        ImportContext context = Context("res://deep/a", token: source.Token);

        // Cancelled while the file is open: that read still ends as if nothing had happened.
        _files.ClaimedLength = length =>
        {
            source.Cancel();
            return length;
        };
        Assert.Equal(1, context.ReadSource().Value.Length);

        EngineError expected = new(ErrorKind.Cancelled, "'res://deep/a' wasn't read: the import was cancelled");
        Assert.Equal(expected, context.ReadSource().Error);
        Assert.Equal(expected, context.ReadFile(VfsPath.Parse("res://deep/a")).Error);

        // The token is looked at before anything else but the misuse of a default path.
        Assert.Equal(ErrorKind.Cancelled, context.ReadFile(VfsPath.Parse("user://a")).Error.Kind);
        Assert.Throws<ArgumentException>("path", () => context.ReadFile(default));
        Assert.Equal(1, _files.Opens);
        Assert.Single(_reads.ToList());
    }

    private static byte[] Random(int length)
    {
        byte[] contents = new byte[length];
        new Random(length).NextBytes(contents);
        return contents;
    }

    /// <summary>Has every stream claim a length: the real one, a wrong one, or none.</summary>
    private void Claim(string claim) => _files.ClaimedLength = claim switch
    {
        "known" => length => length,
        "unknown" => null,
        "too short" => length => length / 3,
        "too long" => length => length + 100_000L,
        "negative" => _ => -1,
        "not supported" => _ => throw new NotSupportedException(),
        _ => throw new ArgumentException(claim, nameof(claim)),
    };

    private void Write(string path, ReadOnlySpan<byte> contents) =>
        Assert.True(_files.WriteAllBytes(VfsPath.Parse(path).RelativePath, contents).IsSuccess);

    /// <summary>Reads a file in a context of its own: as its source, or as another file.</summary>
    private Result<ReadOnlyMemory<byte>> Read(string path, bool asSource, ImportLimits? limits = null) => asSource
        ? Context(path, limits: limits).ReadSource()
        : Context("res://not/read", limits: limits).ReadFile(VfsPath.Parse(path));

    private ImportContext Context(string source, ReadRecorder? reads = null, ImportLimits? limits = null, CancellationToken? token = null) =>
        new(_mounts, reads ?? _reads, VfsPath.Parse(source), default, default, limits ?? _wideLimits, [], default, allowNewOutputs: false, token ?? TestContext.Current.CancellationToken);
}
