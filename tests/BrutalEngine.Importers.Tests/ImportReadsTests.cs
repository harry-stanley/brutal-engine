using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;
using CsCheck;
using Xunit;

namespace BrutalEngine.Importers.Tests;

/// <summary>
/// Whether a recorded read still holds (docs/design/asset-pipeline.md, section 2). Every record comes from an import that
/// read the path first, unless a test needs one that no import makes.
/// </summary>
public sealed class ImportReadsTests
{
    private static readonly VfsPath _path = VfsPath.Parse("res://deep/a");

    private readonly TestFileSystem _files = new();
    private readonly VirtualFileSystem _mounts = new();

    public ImportReadsTests() => _mounts.Mount("res", _files);

    /// <summary>
    /// What the file held when the import read it, which may read 4 bytes, and what is there now: contents, <c>-</c> for
    /// nothing, or <c>/</c> for a directory. Each with whether its stream claims a length.
    /// </summary>
    [Theory]
    [InlineData("abc", true, "abc", true, true)]
    [InlineData("abc", true, "abd", true, false)]
    [InlineData("abc", true, "ab", true, false)]
    [InlineData("abc", true, "abcd", true, false)]
    [InlineData("abc", true, "-", true, false)]
    [InlineData("abc", true, "/", true, false)]
    [InlineData("abc", false, "abc", false, true)]
    [InlineData("abc", false, "abd", false, false)]
    [InlineData("abc", false, "ab", false, false)]
    [InlineData("abc", false, "abcd", false, false)]
    [InlineData("", true, "", true, true)]
    [InlineData("", false, "", false, true)]
    [InlineData("", false, "a", false, false)]
    [InlineData("6 long", true, "6 long", true, true)] // Too long, so recorded without a hash: only the length counts.
    [InlineData("6 long", true, "6 LONG", true, true)]
    [InlineData("6 long", true, "5long", true, false)]
    [InlineData("6 long", true, "7  long", true, false)]
    [InlineData("6 long", true, "-", true, false)]
    [InlineData("6 long", true, "/", true, false)]
    [InlineData("6 long", false, "6 long", false, true)] // Recorded as at least 5: one byte more than the import may read.
    [InlineData("6 long", false, "5long", false, true)]
    [InlineData("6 long", false, "9    long", false, true)]
    [InlineData("6 long", false, "4lon", false, false)]
    [InlineData("6 long", false, "", false, false)]
    [InlineData("6 long", false, "-", false, false)]
    [InlineData("6 long", false, "5long", true, true)] // A claim is compared with that bound as it is.
    [InlineData("6 long", false, "6 long", true, false)]
    [InlineData("6 long", true, "6 long", false, true)]
    [InlineData("6 long", true, "7  long", false, true)]
    [InlineData("6 long", true, "5long", false, false)]
    public void File_Matches(string first, bool firstClaims, string second, bool secondClaims, bool expected)
    {
        Put(first, firstClaims);
        ImportRead read = Record(context => context.ReadFile(_path).ToResult());
        Assert.Equal(first.Length > 4, read.Sha256.IsEmpty);

        Put(second, secondClaims);

        Assert.Equal(expected, ImportReads.Matches(_mounts, read).Value);
        Assert.Equal(0, _files.OpenStreams);
    }

    // The length decides first, and without a hash alone: then nothing is read.
    [Theory]
    [InlineData("abc", "abcd", 0)]
    [InlineData("6 long", "6 LONG", 0)]
    [InlineData("6 long", "7  long", 0)]
    [InlineData("abc", "abd", 2)] // Its bytes, then its end.
    public void ClaimedLength_DecidesFirst(string first, string second, int reads)
    {
        Put(first, claims: true);
        ImportRead read = Record(context => context.ReadFile(_path).ToResult());
        Put(second, claims: true);
        int before = _files.Reads;

        _ = ImportReads.Matches(_mounts, read).Value;

        Assert.Equal(reads, _files.Reads - before);
    }

    // The recorded hash is right in both rows. A stream that gives its bytes in pieces is still read to its end.
    [Theory]
    [InlineData(200_000, true)]
    [InlineData(200_001, false)]
    public void LongFile_IsReadInSteps(int recordedLength, bool expected)
    {
        byte[] contents = new byte[200_000];
        new Random(1).NextBytes(contents);
        Assert.True(_files.WriteAllBytes("deep/a", contents).IsSuccess);
        ImportRead read = Record(context => context.ReadFile(_path).ToResult(), new ImportLimits()) with { Length = recordedLength };
        _files.MaxRead = 7_001;

        Assert.Equal(expected, ImportReads.Matches(_mounts, read).Value);

        contents[^1]++;
        Assert.True(_files.WriteAllBytes("deep/a", contents).IsSuccess);
        Assert.False(ImportReads.Matches(_mounts, read).Value);
    }

    /// <summary>
    /// What the path held for the first and the second look: entries separated by spaces (<c>b/</c> is a folder), <c>-</c>
    /// for nothing, <c>=</c> and its contents for a file, or an empty directory.
    /// </summary>
    [Theory]
    [InlineData("absent", "-", "-", true)]
    [InlineData("absent", "-", "=x", false)]
    [InlineData("absent", "-", "=", false)]
    [InlineData("absent", "-", "", false)]
    [InlineData("absent", "b", "b", false)] // Found as a directory where a file was looked for: never matches.
    [InlineData("absent", "b", "-", true)]
    [InlineData("listing", "b c", "b c", true)]
    [InlineData("listing", "b c", "b c=other", true)]
    [InlineData("listing", "b c", "b c d", false)]
    [InlineData("listing", "b c", "b", false)]
    [InlineData("listing", "b c", "b d", false)]
    [InlineData("listing", "b c", "b c/", false)]
    [InlineData("listing", "b c", "-", false)]
    [InlineData("listing", "b c", "=x", false)]
    [InlineData("listing", "", "", true)]
    [InlineData("listing", "", "b", false)]
    [InlineData("listing", "", "-", false)]
    public void AbsentAndListing_Match(string kind, string first, string second, bool expected)
    {
        PutEntries(first);
        ImportRead read = Record(context => kind == "absent" ? context.ReadFile(_path).ToResult() : context.ListDirectory(_path).ToResult());
        Assert.Equal(kind == "absent" ? ImportReadKind.Absent : ImportReadKind.Listing, read.Kind);

        PutEntries(second);
        _files.Listed = ordinal => new([.. ordinal.Reverse()]);

        Assert.Equal(expected, ImportReads.Matches(_mounts, read).Value);
    }

    // Names that a plain UTF-8 encoder can't tell apart, because a surrogate without its pair becomes U+FFFD.
    [Theory]
    [InlineData(0xD800, 0xD801)]
    [InlineData(0xD800, 0xFFFD)]
    [InlineData(0xFFFD, 0xD801)]
    public void RenamedLoneSurrogate_IsAChange(int first, int second)
    {
        PutEntries(string.Empty);
        ReadRecorder reads = new();
        ImportContext context = Context(_mounts, reads, new ImportLimits());
        ListOne(first);
        Assert.True(context.ListDirectory(_path).IsSuccess);
        ImportRead read = Assert.Single(reads.ToList());
        Assert.True(ImportReads.Matches(_mounts, read).Value);

        ListOne(second);

        Assert.False(ImportReads.Matches(_mounts, read).Value);
        Assert.Equal(ErrorKind.Unavailable, context.ListDirectory(_path).Error.Kind);

        void ListOne(int unit) => _files.Listed = _ => new([new VfsEntry($"a{(char)unit}.png", VfsEntryKind.File, 1)]);
    }

    // Nothing is at a path whose scheme isn't mounted, as an import finds.
    [Theory]
    [InlineData(ImportReadKind.File, false)]
    [InlineData(ImportReadKind.Absent, true)]
    [InlineData(ImportReadKind.Listing, false)]
    public void Unmounted_HoldsNothing(ImportReadKind kind, bool expected) =>
        Assert.Equal(expected, ImportReads.Matches(new VirtualFileSystem(), new ImportRead(_path, kind, 0, default)).Value);

    /// <summary>Which step fails.</summary>
    [Theory]
    [InlineData("open", ErrorKind.Io)]
    [InlineData("open", ErrorKind.Unavailable)]
    [InlineData("kind", ErrorKind.Io)]
    [InlineData("kind", ErrorKind.Unavailable)]
    [InlineData("list", ErrorKind.Io)]
    [InlineData("list", ErrorKind.Unavailable)]
    [InlineData("length", ErrorKind.Io)]
    [InlineData("read", ErrorKind.Io)]
    [InlineData("access", ErrorKind.Io)]
    [InlineData("dispose", ErrorKind.Io)]
    public void Failures_AreReturned(string step, ErrorKind kind)
    {
        Put("abc", claims: true);
        ImportRead read = step switch
        {
            "kind" => new ImportRead(_path, ImportReadKind.Absent, 0, default),
            "list" => new ImportRead(VfsPath.Parse("res://deep"), ImportReadKind.Listing, 1, default),
            _ => Record(context => context.ReadFile(_path).ToResult()),
        };
        EngineError own = new(kind, "the file system's own message", 5);
        Exception thrown = step == "access" ? new UnauthorizedAccessException("not any more") : new IOException("the disk is gone", 7);
        _files.OpenError = step == "open" ? own : null;
        _files.KindError = own;
        _files.Listed = _ => own;
        _files.ClaimedLength = length => step == "length" ? throw thrown : length;
        _files.ReadError = step is "read" or "access" ? thrown : null;
        _files.DisposeError = step == "dispose" ? thrown : null;

        EngineError error = ImportReads.Matches(_mounts, read).Error;

        Assert.Equal(
            step is "open" or "kind" or "list" ? own : new EngineError(ErrorKind.Io, $"'res://deep/a' can't be read: {thrown.Message}", thrown.HResult),
            error);
        Assert.Equal(0, _files.OpenStreams);
    }

    // Anything but an I/O error is a bug, and so is a file system that throws instead of failing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OtherExceptions_ReachTheCaller(bool isFromStream)
    {
        Put("abc", claims: true);
        ImportRead read = Record(context => context.ReadFile(_path).ToResult());
        Exception thrown = isFromStream ? new InvalidOperationException("a bug") : new IOException("a bug");
        _files.ReadError = isFromStream ? thrown : null;
        _files.OpenException = isFromStream ? null : thrown;

        Assert.Same(thrown, Assert.ThrowsAny<Exception>(() => ImportReads.Matches(_mounts, read)));
        Assert.Equal(0, _files.OpenStreams);
    }

    // Longer than an int can count. By hand: head -c 2147483653 /dev/zero | sha256sum
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HugeFile_IsStreamed(bool isHashed)
    {
        const long length = 2_147_483_653;
        byte[] sha256 = Convert.FromHexString("68bdfcb656af3067b8110b5cc839b4e12b180ef11e86011b8df4a709fe2c2f67");
        Put("its own bytes", claims: false);
        _files.GeneratedLength = length;
        ImportRead read = new(_path, ImportReadKind.File, length, isHashed ? sha256 : default);

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool matches = ImportReads.Matches(_mounts, read).Value;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(matches);
        Assert.InRange(_files.LargestRead, 1, 65_536);
        Assert.InRange(allocated, 0, 200_000);
        Assert.Equal((1, 0), (_files.Streams, _files.OpenStreams));
    }

    // A file that became huge isn't read to its end: one step past the recorded length tells.
    [Fact]
    public void FileThatGrew_IsReadNoFurtherThanNeeded()
    {
        Put("abc", claims: false);
        ImportRead read = Record(context => context.ReadFile(_path).ToResult());
        _files.GeneratedLength = 1L << 40;
        int before = _files.Reads;

        Assert.False(ImportReads.Matches(_mounts, read).Value);
        Assert.True(ImportReads.Matches(_mounts, read with { Sha256 = default }).Value);

        Assert.Equal(2, _files.Reads - before);
    }

    /// <summary>Everything a random tree can have, parents first.</summary>
    private static readonly string[] _places = ["a", "b", "d", "d/a", "d/b", "d/e", "d/e/a", "d/e/b"];

    /// <summary>What can be at each: nothing, a folder, or a file with one of three contents, two of the same length.</summary>
    private static readonly string[] _things = ["-", "/", "/", "x", "y", "zz"];

    // The model is the tree itself: a read holds exactly when what it asked for looks the same in both trees.
    [Fact]
    public void RandomChange_AffectsOnlyItsReads()
    {
        int[] reached = new int[3];
        Gen.Select(Gen.Int[0, _things.Length - 1].Array[_places.Length], Gen.Int[0, _places.Length - 1], Gen.Int[0, _things.Length - 1]).Sample(
            (state, place, thing) =>
            {
                string[] chosen = [.. state.Select(i => _things[i])];
                Dictionary<string, string> before = Tree(chosen);
                chosen[place] = _things[thing];
                Dictionary<string, string> after = Tree(chosen);
                ReadRecorder reads = new();
                ImportContext context = Context(Files(before), reads, new ImportLimits());
                foreach (string asked in _places.Prepend(string.Empty))
                {
                    var path = VfsPath.Parse("res://" + asked);
                    _ = before.GetValueOrDefault(asked) == "/" ? context.ListDirectory(path).ToResult() : context.ReadFile(path).ToResult();
                }

                VirtualFileSystem now = Files(after);
                foreach (ImportRead read in reads.ToList())
                {
                    string asked = read.Path.RelativePath;
                    bool expected = read.Kind == ImportReadKind.Listing
                        ? after.GetValueOrDefault(asked) == "/" && Children(before, asked).SequenceEqual(Children(after, asked))
                        : before.GetValueOrDefault(asked) == after.GetValueOrDefault(asked);
                    Assert.Equal(expected, ImportReads.Matches(now, read).Value);
                    _ = expected ? 0 : Interlocked.Increment(ref reached[(int)read.Kind]);
                }
            },
            iter: 1_000);

        // Each kind of read was affected. In 1,000 trees that happens hundreds of times.
        Assert.All(reached, count => Assert.InRange(count, 20, int.MaxValue));
    }

    /// <summary>Misuse, which is found before the file system is asked.</summary>
    [Theory]
    [InlineData("no files", "files")]
    [InlineData("default path", "read")]
    [InlineData("kind -1", "read")]
    [InlineData("kind 3", "read")]
    [InlineData("hash 1", "read")]
    [InlineData("hash 31", "read")]
    [InlineData("hash 33", "read")]
    public void InvalidArguments_Throw(string what, string parameter)
    {
        int number = what[^1] is >= '0' and <= '9' ? int.Parse(what.Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture) : 0;
        ImportRead read = new(
            what == "default path" ? default : _path,
            what.StartsWith("kind", StringComparison.Ordinal) ? (ImportReadKind)number : ImportReadKind.File,
            0,
            new byte[what.StartsWith("hash", StringComparison.Ordinal) ? number : 0]);
        _files.OpenException = new InvalidOperationException("asked");

        ArgumentException thrown = Assert.ThrowsAny<ArgumentException>(() => ImportReads.Matches(what == "no files" ? null! : _mounts, read));

        Assert.Equal(parameter, thrown.ParamName);
        Assert.Equal(what == "no files", thrown is ArgumentNullException);
    }

    /// <summary>A tree's paths, each with its contents or <c>/</c> for a folder. What has no folder above it isn't there.</summary>
    private static Dictionary<string, string> Tree(string[] chosen)
    {
        Dictionary<string, string> tree = new(StringComparer.Ordinal) { [string.Empty] = "/" };
        for (int i = 0; i < _places.Length; i++)
        {
            string parent = _places[i].Contains('/', StringComparison.Ordinal) ? _places[i][.._places[i].LastIndexOf('/')] : string.Empty;
            if (chosen[i] != "-" && tree.GetValueOrDefault(parent) == "/")
            {
                tree.Add(_places[i], chosen[i]);
            }
        }

        return tree;
    }

    /// <summary>The paths directly in a folder, each with whether it is a folder itself.</summary>
    private static IEnumerable<(string Path, bool IsFolder)> Children(Dictionary<string, string> tree, string folder) => tree
        .Where(p => p.Key.Length > 0 && VfsPath.Parse("res://" + folder).Combine(VfsPath.Parse("res://" + p.Key).Name).RelativePath == p.Key)
        .Select(p => (p.Key, p.Value == "/"))
        .Order();

    private static VirtualFileSystem Files(Dictionary<string, string> tree)
    {
        InMemoryFileSystem files = new();
        foreach ((string path, string thing) in tree)
        {
            Assert.True((thing == "/" ? files.CreateDirectory(path) : files.WriteAllBytes(path, Encoding.ASCII.GetBytes(thing))).IsSuccess);
        }

        VirtualFileSystem mounts = new();
        mounts.Mount("res", files);
        return mounts;
    }

    private static ImportContext Context(VirtualFileSystem files, ReadRecorder reads, ImportLimits limits) =>
        new(files, reads, VfsPath.Parse("res://not/read"), default, default, limits, [], default, allowNewOutputs: false, CancellationToken.None);

    /// <summary>What an import records of one read, which may read 4 bytes unless other limits are given.</summary>
    private ImportRead Record(Func<ImportContext, Result> readOnce, ImportLimits? limits = null)
    {
        ReadRecorder reads = new();
        _ = readOnce(Context(_mounts, reads, limits ?? new ImportLimits { MaxReadBytes = 4 }));
        return Assert.Single(reads.ToList());
    }

    /// <summary>Puts a file with some contents at the path, or a directory (<c>/</c>), or nothing (<c>-</c>).</summary>
    private void Put(string contents, bool claims)
    {
        PutEntries(contents switch { "-" => "-", "/" => string.Empty, _ => "=" + contents });
        _files.ClaimedLength = claims ? length => length : null;
    }

    /// <summary>Puts at the path what <see cref="AbsentAndListing_Match"/> describes.</summary>
    private void PutEntries(string entries)
    {
        foreach (VfsEntry old in _files.List("deep/a").GetValueOrDefault([]))
        {
            Assert.True(_files.Delete("deep/a/" + old.Name).IsSuccess);
        }

        _ = _files.Delete("deep/a");
        if (entries.StartsWith('='))
        {
            Assert.True(_files.WriteAllBytes("deep/a", Encoding.ASCII.GetBytes(entries[1..])).IsSuccess);
        }
        else if (entries != "-")
        {
            Assert.True(_files.CreateDirectory("deep/a").IsSuccess);
            foreach (string entry in entries.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = entry.Split('=');
                Assert.True((entry[^1] == '/'
                    ? _files.CreateDirectory("deep/a/" + entry[..^1])
                    : _files.WriteAllBytes("deep/a/" + parts[0], Encoding.ASCII.GetBytes(parts[^1]))).IsSuccess);
            }
        }
    }
}
