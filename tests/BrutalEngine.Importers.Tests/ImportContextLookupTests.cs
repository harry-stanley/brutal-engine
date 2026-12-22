using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Importers.Tests;

/// <summary>
/// How an import finds other assets through its context, by their sidecars and by listing directories, and what is
/// recorded of it (docs/design/asset-pipeline.md, section 2).
/// </summary>
public sealed class ImportContextLookupTests
{
    private const string MainId = "0f8fad5b-d9cb-469f-a165-70867728950e";
    private const string IdleId = "7c9e6679-7425-40de-944b-e07fc1f90ae7";
    private const string RunId = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";

    private const string Sidecar = $$"""
        {
          "version": 1,
          "importer": "aseprite",
          "settingsVersion": 1,
          "settings": {},
          "assets": [
            { "name": "", "id": "{{MainId}}", "kind": "ATLS" },
            { "name": "idle", "id": "{{IdleId}}", "kind": "TXTR" },
            { "name": "run.2", "id": "{{RunId}}", "kind": "TXTR" }
          ]
        }
        """;

    private const string SidecarPath = "res://deep/hero.png.meta";

    // The longest a sidecar may be: 1 MiB.
    private const int MaxSidecarBytes = 1_048_576;

    private static readonly VfsPath _hero = VfsPath.Parse("res://deep/hero.png");

    private readonly TestFileSystem _files = new();
    private readonly VirtualFileSystem _mounts = new();
    private readonly ReadRecorder _reads = new();

    public ImportContextLookupTests() => _mounts.Mount("res", _files);

    /// <summary>The members that count towards <see cref="ImportLimits.MaxReadFiles"/>.</summary>
    private static string[] Members =>
        [nameof(ImportContext.ReadFile), nameof(ImportContext.ResolveAsset), nameof(ImportContext.ListDirectory)];

    // The source itself doesn't exist: only its sidecar is read. Null: the parameter is left out.
    [Theory]
    [InlineData(null, MainId)]
    [InlineData("", MainId)]
    [InlineData("idle", IdleId)]
    [InlineData("run.2", RunId)]
    public void ResolveAsset_ReturnsTheId(string? name, string id)
    {
        Write(SidecarPath, Sidecar);
        ImportContext context = Context();

        Result<AssetId> resolved = name is null ? context.ResolveAsset(_hero) : context.ResolveAsset(_hero, name);

        Assert.Equal(id, resolved.Value.ToString());
        AssertRecord(SidecarPath, ImportReadKind.File, Sidecar.Length, SHA256.HashData(Encoding.UTF8.GetBytes(Sidecar)));
        Assert.Equal((1, 0), (_files.Streams, _files.OpenStreams));
    }

    /// <summary>What is at the sidecar's path, the failure, and the length and the hash that are recorded.</summary>
    [Theory]
    [InlineData("nothing", "", ErrorKind.NotFound, null)]
    [InlineData("directory", "", ErrorKind.NotFound, null)]
    [InlineData("sidecar", "walk", ErrorKind.NotFound, "'res://deep/hero.png.meta' lists no asset named 'walk'")]
    [InlineData("sidecar", "Idle", ErrorKind.NotFound, "'res://deep/hero.png.meta' lists no asset named 'Idle'")]
    [InlineData("sidecar", "a\nb", ErrorKind.NotFound, "'res://deep/hero.png.meta' lists no asset with the name that was asked for")]
    [InlineData("sidecar", "\u00E9", ErrorKind.NotFound, "'res://deep/hero.png.meta' lists no asset with the name that was asked for")]
    [InlineData("{\"version\": 1,", "", ErrorKind.InvalidData, null)]
    [InlineData("{\"version\": 1}", "", ErrorKind.InvalidData, null)]
    [InlineData("{\"version\": 2}", "", ErrorKind.Unsupported, null)]
    [InlineData("too long", "", ErrorKind.InvalidData, "'res://deep/hero.png.meta' is too long: its length is 1048577, over the 1048576 that a sidecar may have")]
    [InlineData("too long, unknown length", "", ErrorKind.InvalidData, "'res://deep/hero.png.meta' is too long: its length is at least 1048577, over the 1048576 that a sidecar may have")]
    public void ResolveAsset_Failures(string sidecar, string name, ErrorKind kind, string? message)
    {
        bool isTooLong = sidecar.StartsWith("too long", StringComparison.Ordinal);
        string contents = isTooLong ? Sidecar.PadRight(MaxSidecarBytes + 1) : sidecar == "sidecar" ? Sidecar : sidecar;
        if (sidecar == "directory")
        {
            Assert.True(_files.CreateDirectory("deep/hero.png.meta").IsSuccess);
        }
        else if (sidecar != "nothing")
        {
            Write(SidecarPath, contents);
        }

        _files.ClaimedLength = sidecar == "too long" ? length => length : null;

        EngineError error = Context().ResolveAsset(_hero, name).Error;

        // Without a message here, the failure is the file system's or the sidecar reader's own.
        var path = VfsPath.Parse(SidecarPath);
        bool isAbsent = sidecar is "nothing" or "directory";
        Assert.Equal(
            message is not null ? new EngineError(kind, message)
                : isAbsent ? _mounts.OpenRead(path).Error
                : AssetMeta.Read(Encoding.UTF8.GetBytes(contents), path).Error,
            error);
        Assert.Equal(kind, error.Kind);
        AssertRecord(
            SidecarPath,
            isAbsent ? ImportReadKind.Absent : ImportReadKind.File,
            isAbsent ? 0 : contents.Length,
            isAbsent || isTooLong ? [] : SHA256.HashData(Encoding.UTF8.GetBytes(contents)));
        Assert.Equal(0, _files.OpenStreams);
    }

    // 64 characters are the most that a sidecar's asset names have.
    [Theory]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void ResolveAsset_LongName_IsNotQuoted(int length, bool isQuoted)
    {
        Write(SidecarPath, Sidecar);
        string name = new('a', length);

        Assert.Equal(isQuoted, Context().ResolveAsset(_hero, name).Error.Message.Contains(name, StringComparison.Ordinal));
    }

    // The sidecar that res://.meta would be belongs to no source. A name may have 255 bytes, the sidecar's included.
    [Theory]
    [InlineData("root", "it is the root of a mount")]
    [InlineData("251", "the sidecar's path would be too long")]
    [InlineData("250", null)]
    public void ResolveAsset_SourceThatCantHaveASidecar_IsRefused(string source, string? why)
    {
        Write("res://.meta", Sidecar);
        Write("res://a", "x");
        var path = VfsPath.Parse(source == "root" ? "res://" : "res://" + new string('n', source == "251" ? 251 : 250));
        ImportContext context = Context(new ImportLimits { MaxReadFiles = 1 });

        EngineError error = context.ResolveAsset(path).Error;

        if (why is null)
        {
            Assert.Equal(ErrorKind.NotFound, error.Kind);
            AssertRecord(path + ".meta", ImportReadKind.Absent, 0, []);
            return;
        }

        // Refused before anything was opened, so it doesn't use up the one read either.
        Assert.Equal(new EngineError(ErrorKind.InvalidData, $"'{path}' can't have a .meta sidecar: {why}"), error);
        Assert.Equal(0, _files.Opens);
        Assert.Empty(_reads.ToList());
        Assert.True(context.ReadFile(VfsPath.Parse("res://a")).IsSuccess);
    }

    // A sidecar has its own limit, and only that one: the other two are smaller here, and none of them is used.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ResolveAsset_SidecarHasItsOwnLimit(bool isLengthKnown)
    {
        Write(SidecarPath, Sidecar.PadRight(MaxSidecarBytes));
        Write("res://a", "x");
        _files.ClaimedLength = isLengthKnown ? length => length : null;
        ImportContext context = Context(new ImportLimits { MaxSourceBytes = 1, MaxReadBytes = 1 });

        Assert.Equal(IdleId, context.ResolveAsset(_hero, "idle").Value.ToString());
        Assert.Equal(1, context.ReadFile(VfsPath.Parse("res://a")).Value.Length);
        Assert.Equal(MainId, context.ResolveAsset(_hero).Value.ToString());
    }

    // The hash is a SHA-256 over each entry's name in UTF-8, a zero byte, and 1 for a file or 2 for a directory. By hand:
    //   printf 'a.png\0\1sub\0\2' | sha256sum
    //   printf 'B\0\1a\0\2a-1\0\1a.png\0\1\303\251\0\2' | sha256sum
    [Theory]
    [InlineData("a.png sub/", 0, "fc72a2d5b7d5127f7512ff7c2af15f2c1ea8cce032ef00b1d4dfc4d2d6c69435")]
    [InlineData("a.png sub/", 1, "fc72a2d5b7d5127f7512ff7c2af15f2c1ea8cce032ef00b1d4dfc4d2d6c69435")]
    [InlineData("B a/ a-1 a.png \u00E9/", 0, "f428d7614d09b2c1b60252c56a336f0c442b0be674a121d6c812bf009a3b59d9")]
    [InlineData("B a/ a-1 a.png \u00E9/", 1, "f428d7614d09b2c1b60252c56a336f0c442b0be674a121d6c812bf009a3b59d9")]
    [InlineData("B a/ a-1 a.png \u00E9/", 3, "f428d7614d09b2c1b60252c56a336f0c442b0be674a121d6c812bf009a3b59d9")]
    public void ListDirectory_IsOrdinalAndHashed(string entries, int shift, string sha256)
    {
        Put("res://deep", entries);
        VfsEntry[] given = [];
        _files.Listed = ordinal => given = [.. ordinal.Skip(shift).Reverse(), .. ordinal.Take(shift)];

        IReadOnlyList<VfsEntry> listed = Context().ListDirectory(VfsPath.Parse("res://deep")).Value;

        string[] expected = entries.Split(' ');
        Assert.Equal(expected, listed.Select(e => e.Kind == VfsEntryKind.Directory ? e.Name + "/" : e.Name));
        Assert.All(listed, e => Assert.Equal(e.Kind == VfsEntryKind.Directory ? 0 : e.Name.Length, e.Length));
        AssertRecord("res://deep", ImportReadKind.Listing, expected.Length, Convert.FromHexString(sha256));

        // The file system's own list isn't sorted in place.
        Assert.Equal(expected.Skip(shift).Reverse().Concat(expected.Take(shift)).Select(e => e.TrimEnd('/')), given.Select(e => e.Name));
    }

    // Windows allows a surrogate without its pair in a file name. UTF-8 has no form for one, and an encoder writes the same
    // U+FFFD for each. The names are built here because an attribute's string would lose them too. By hand, for example:
    //   printf 'a\355\240\200.png\0\1' | sha256sum
    [Theory]
    [InlineData("D800", ".png", "3e61d68c982be4077331c7950ffd8029026148352b8fd752c95e9721cc3b6c2b")]
    [InlineData("D801", ".png", "96b0d5a01b33d9d9c257aebe9b675c1fa93996a9f936a2f140425d1f6785c58c")]
    [InlineData("DFFF", ".png", "224816b52ba7ca3e93941cac48e4df44191a5ceacf440ca299e57a49da10bc42")]
    [InlineData("FFFD", ".png", "cf02eef97447612d45c2d982ddc19d97a03eab37885963e5a6754e7d59f7406f")]
    [InlineData("D83D DE00", ".png", "663456ef9567903b37f927297300ca73100f97f8396b20ba7de4905a495d8357")] // A pair: UTF-8.
    [InlineData("D800 D83D DE00", ".png", "2f8b6d6f977df74ef4bc8ebf89a8d131c8c16e6df45c5a09a569c347758a8cbf")]
    [InlineData("DE00 D83D", ".png", "0f6d2913c933e71258d32d2ac313cc58e9f475d290db150e02055af48efb0184")]
    [InlineData("D800", "", "abc51cefda2ae8faee4633d8d5075bc6b23652ecf72d0f7ac576770dc921ec3c")]
    public void ListDirectory_LoneSurrogate_IsHashedAsItsCodePoint(string utf16, string rest, string sha256)
    {
        string name = $"a{string.Concat(utf16.Split(' ').Select(unit => (char)Convert.ToUInt16(unit, 16)))}{rest}";
        Put("res://deep", string.Empty);
        _files.Listed = _ => new([new VfsEntry(name, VfsEntryKind.File, 1)]);

        Assert.Equal(name, Assert.Single(Context().ListDirectory(VfsPath.Parse("res://deep")).Value).Name);

        AssertRecord("res://deep", ImportReadKind.Listing, 1, Convert.FromHexString(sha256));
    }

    // No directory has one name twice, but a file system can report it: file names on Linux are bytes, and two that aren't
    // UTF-8 can come out as the same text. By hand: printf 'a\0\1a\0\2' | sha256sum
    [Fact]
    public void ListDirectory_SameName_IsOrderedByKind()
    {
        Put("res://deep", string.Empty);
        VfsEntry[] given = [new("a", VfsEntryKind.Directory, 0), new("a", VfsEntryKind.File, 1)];
        _files.Listed = _ => new([.. given]);
        ImportContext context = Context();

        IReadOnlyList<VfsEntry> first = context.ListDirectory(VfsPath.Parse("res://deep")).Value;
        Array.Reverse(given);
        IReadOnlyList<VfsEntry> second = context.ListDirectory(VfsPath.Parse("res://deep")).Value;

        Assert.Equal([VfsEntryKind.File, VfsEntryKind.Directory], first.Select(e => e.Kind));
        Assert.Equal(first, second);
        AssertRecord("res://deep", ImportReadKind.Listing, 2, Convert.FromHexString("e7a9ced46dcac7af110c2413d14f20f4fd7591e31e7628e780b3435c0a5ecd4a"));
    }

    /// <summary>How many entries a directory has; null: it isn't found.</summary>
    [Theory]
    [InlineData("res://deep/empty", 0)]
    [InlineData("res://", 2)]
    [InlineData("res://no", null)]
    [InlineData("res://deep/a", null)]
    [InlineData("res://deep/a/below", null)]
    [InlineData("unmounted", null)]
    public void ListDirectory_EdgeCases(string directory, int? count)
    {
        Put("res://deep", "a empty/");
        Put("res://", "b");
        if (directory == "unmounted")
        {
            Assert.True(_mounts.Unmount("res"));
            directory = "res://deep";
        }

        var path = VfsPath.Parse(directory);

        Result<IReadOnlyList<VfsEntry>> listed = Context().ListDirectory(path);

        if (count is null)
        {
            // The file system's own failure, unchanged.
            Assert.Equal(ErrorKind.NotFound, listed.Error.Kind);
            Assert.Equal(_mounts.List(path).Error, listed.Error);
            AssertRecord(directory, ImportReadKind.Absent, 0, []);
            return;
        }

        // The printf of the root: 'b\0\1deep\0\2'. That of nothing is the SHA-256 of the empty message.
        Assert.Equal(count, listed.Value.Count);
        AssertRecord(directory, ImportReadKind.Listing, count.Value, SHA256.HashData(count == 0 ? [] : "b\0\u0001deep\0\u0002"u8));
    }

    /// <summary>Each member with each rule that refuses a call before the file system is asked.</summary>
    public static MatrixTheoryData<string, string> SharedRules => new(Members, ["cancelled", "scheme", "count"]);

    // The reads are used up in every row, and the path of the cancelled one has the wrong scheme too: the rules are looked
    // at in the order cancelled, scheme, count.
    [Theory]
    [MemberData(nameof(SharedRules))]
    public void SharedRules_Apply(string member, string rule)
    {
        Write("res://a", "x");
        Write("res://a.meta", Sidecar);
        _mounts.Mount("user", _files);
        using CancellationTokenSource source = new();
        ImportContext context = Context(new ImportLimits { MaxReadFiles = 3 }, source.Token);
        Assert.True(Call(context, nameof(ImportContext.ListDirectory), "res://").IsSuccess);
        Assert.True(Call(context, nameof(ImportContext.ReadFile), "res://a").IsSuccess);
        Assert.True(Call(context, nameof(ImportContext.ResolveAsset), "res://a").IsSuccess);
        if (rule == "cancelled")
        {
            source.Cancel();
        }

        string path = rule == "count" ? "res://b" : "user://b";
        EngineError error = Call(context, member, path).Error;

        string read = member == nameof(ImportContext.ResolveAsset) ? path + ".meta" : path;
        Assert.Equal(
            rule switch
            {
                "cancelled" => new EngineError(ErrorKind.Cancelled, $"'{read}' wasn't read: the import was cancelled"),
                "scheme" => new EngineError(ErrorKind.InvalidData, $"'{read}' can't be read in an import: only res:// files can"),
                _ => new EngineError(ErrorKind.InvalidData, $"'{read}' can't be read: the import has made the 3 reads that MaxReadFiles allows"),
            },
            error);
        Assert.Equal((2, 1), (_files.Opens, _files.Lists));
        Assert.Equal(["res://", "res://a", "res://a.meta"], _reads.ToList().Select(r => r.Path.ToString()));
    }

    // The root has no sidecar, but that isn't what is wrong with these calls.
    [Fact]
    public void ResolveAsset_OfARoot_IsHeldToTheSharedRulesFirst()
    {
        using CancellationTokenSource source = new();
        ImportContext context = Context(token: source.Token);

        Assert.Contains("only res:// files", context.ResolveAsset(VfsPath.Parse("user://")).Error.Message, StringComparison.Ordinal);
        source.Cancel();
        Assert.Equal(ErrorKind.Cancelled, context.ResolveAsset(VfsPath.Parse("res://")).Error.Kind);
    }

    /// <summary>What a failed call costs of <see cref="ImportLimits.MaxReadFiles"/>.</summary>
    [Theory]
    [InlineData(nameof(ImportContext.ResolveAsset), "res://no", 1)]
    [InlineData(nameof(ImportContext.ResolveAsset), "res://broken", 1)]
    [InlineData(nameof(ImportContext.ResolveAsset), "user://a", 0)]
    [InlineData(nameof(ImportContext.ListDirectory), "res://no", 1)]
    [InlineData(nameof(ImportContext.ListDirectory), "user://", 0)]
    public void FailedCall_CostsOneReadOnceItAsks(string member, string path, int cost)
    {
        Write("res://a", "x");
        Write("res://broken.meta", "{");
        _mounts.Mount("user", _files);
        ImportContext context = Context(new ImportLimits { MaxReadFiles = 2 });

        Assert.True(Call(context, member, path).IsFailure);

        int left = 0;
        while (left < 5 && context.ReadFile(VfsPath.Parse("res://a")).IsSuccess)
        {
            left++;
        }

        Assert.Equal(2 - cost, left);
    }

    [Theory]
    [InlineData(ErrorKind.Io)]
    [InlineData(ErrorKind.Unavailable)]
    public void OtherFailures_AreReturnedAndNotRecorded(ErrorKind kind)
    {
        Write(SidecarPath, Sidecar);
        EngineError error = new(kind, "the file system's own message", 5);
        _files.OpenError = error;
        _files.Listed = _ => error;

        Assert.Equal(error, Context().ResolveAsset(_hero).Error);
        Assert.Equal(error, Context().ListDirectory(VfsPath.Parse("res://deep")).Error);

        Assert.Empty(_reads.ToList());
    }

    // A failure would be a result, so even an IOException is a bug of the file system here.
    [Fact]
    public void FileSystemThrows_ReachesTheCaller()
    {
        Write(SidecarPath, Sidecar);
        IOException thrown = new("a bug");
        _files.OpenException = thrown;
        _files.Listed = _ => throw thrown;

        Assert.Same(thrown, Assert.Throws<IOException>(() => Context().ResolveAsset(_hero)));
        Assert.Same(thrown, Assert.Throws<IOException>(() => Context().ListDirectory(VfsPath.Parse("res://deep"))));

        Assert.Empty(_reads.ToList());
    }

    /// <summary>
    /// What a directory, or <c>a.meta</c> in it, has for the first and the second call: files and folders with the first
    /// letter of their contents, or nothing at all.
    /// </summary>
    [Theory]
    [InlineData(nameof(ImportContext.ListDirectory), "a b", "a b", null)]
    [InlineData(nameof(ImportContext.ListDirectory), "a b", "a b=other", null)] // Only a file's contents changed.
    [InlineData(nameof(ImportContext.ListDirectory), "-", "-", ErrorKind.NotFound)]
    [InlineData(nameof(ImportContext.ListDirectory), "a b", "a b c", ErrorKind.Unavailable)]
    [InlineData(nameof(ImportContext.ListDirectory), "a b", "a", ErrorKind.Unavailable)]
    [InlineData(nameof(ImportContext.ListDirectory), "a b", "a c", ErrorKind.Unavailable)]
    [InlineData(nameof(ImportContext.ListDirectory), "a b", "a b/", ErrorKind.Unavailable)]
    [InlineData(nameof(ImportContext.ListDirectory), "a b", "-", ErrorKind.Unavailable)]
    [InlineData(nameof(ImportContext.ListDirectory), "", "-", ErrorKind.Unavailable)]
    [InlineData(nameof(ImportContext.ListDirectory), "-", "", ErrorKind.Unavailable)]
    [InlineData(nameof(ImportContext.ResolveAsset), "a.meta=sidecar", "a.meta=sidecar b", null)]
    [InlineData(nameof(ImportContext.ResolveAsset), "b", "-", ErrorKind.NotFound)]
    [InlineData(nameof(ImportContext.ResolveAsset), "a.meta=sidecar", "a.meta=other", ErrorKind.Unavailable)]
    [InlineData(nameof(ImportContext.ResolveAsset), "a.meta=sidecar", "-", ErrorKind.Unavailable)]
    [InlineData(nameof(ImportContext.ResolveAsset), "-", "a.meta=sidecar", ErrorKind.Unavailable)]
    public void SecondCall_MustMatch(string member, string first, string second, ErrorKind? expected)
    {
        string path = member == nameof(ImportContext.ListDirectory) ? "res://deep" : "res://deep/a";
        ImportContext context = Context();
        Put("res://deep", first);
        bool found = Call(context, member, path).IsSuccess;
        ImportRead record = Assert.Single(_reads.ToList());

        Put("res://deep", second);
        Result after = Call(context, member, path);

        Assert.Equal(expected, after.TryGetError(out EngineError error) ? error.Kind : null);
        if (expected == ErrorKind.Unavailable)
        {
            Assert.Equal($"'{record.Path}' changed during the import", error.Message);
        }

        // The record is of what the import was given first. Once that is back, the call works as it did.
        AssertRecord(record.Path.ToString(), record.Kind, record.Length, record.Sha256.ToArray());
        Put("res://deep", first);
        Assert.Equal(found, Call(context, member, path).IsSuccess);
    }

    // Nothing changed, but the recorder can't tell: a directory that was read as a file is recorded as absent.
    [Theory]
    [InlineData("a/", nameof(ImportContext.ReadFile), nameof(ImportContext.ListDirectory), ImportReadKind.Absent)]
    [InlineData("a/", nameof(ImportContext.ListDirectory), nameof(ImportContext.ReadFile), ImportReadKind.Listing)]
    [InlineData("a", nameof(ImportContext.ReadFile), nameof(ImportContext.ListDirectory), ImportReadKind.File)]
    [InlineData("a", nameof(ImportContext.ListDirectory), nameof(ImportContext.ReadFile), ImportReadKind.Absent)]
    public void OnePath_AsAFileAndAsADirectory_Fails(string entry, string first, string second, ImportReadKind recorded)
    {
        Put("res://deep", entry);
        ImportContext context = Context();
        Assert.Equal(recorded != ImportReadKind.Absent, Call(context, first, "res://deep/a").IsSuccess);

        Assert.Equal(
            new EngineError(ErrorKind.Unavailable, "'res://deep/a' changed during the import"),
            Call(context, second, "res://deep/a").Error);

        Assert.Equal(recorded, Assert.Single(_reads.ToList()).Kind);
    }

    // Misuse, so it throws even when the call would be refused.
    [Fact]
    public void InvalidArguments_Throw()
    {
        ImportContext context = Context(token: new CancellationToken(canceled: true));

        Assert.Contains("default(VfsPath)", Assert.Throws<ArgumentException>("source", () => context.ResolveAsset(default)).Message, StringComparison.Ordinal);
        Assert.Contains("default(VfsPath)", Assert.Throws<ArgumentException>("directory", () => context.ListDirectory(default)).Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>("name", () => context.ResolveAsset(_hero, null!));
    }

    private static Result Call(ImportContext context, string member, string path) => member switch
    {
        nameof(ImportContext.ReadFile) => context.ReadFile(VfsPath.Parse(path)).ToResult(),
        nameof(ImportContext.ResolveAsset) => context.ResolveAsset(VfsPath.Parse(path)).ToResult(),
        nameof(ImportContext.ListDirectory) => context.ListDirectory(VfsPath.Parse(path)).ToResult(),
        _ => throw new ArgumentException(member, nameof(member)),
    };

    /// <summary>Asserts that one read is recorded, and what it is.</summary>
    private void AssertRecord(string path, ImportReadKind kind, long length, byte[] sha256)
    {
        ImportRead record = Assert.Single(_reads.ToList());
        Assert.Equal((path, kind, length), (record.Path.ToString(), record.Kind, record.Length));
        Assert.Equal(sha256, record.Sha256.ToArray());
    }

    /// <summary>
    /// Makes a directory hold exactly some entries, separated by spaces: <c>a/</c> is a folder and <c>a</c> a file that
    /// holds its name, or the text after <c>=</c>. <c>-</c>: there is no directory.
    /// </summary>
    private void Put(string directory, string entries)
    {
        string prefix = VfsPath.Parse(directory).RelativePath is { Length: > 0 } relative ? relative + "/" : string.Empty;
        if (prefix.Length > 0)
        {
            foreach (VfsEntry old in _files.List(prefix[..^1]).GetValueOrDefault([]))
            {
                Assert.True(_files.Delete(prefix + old.Name).IsSuccess);
            }

            _ = _files.Delete(prefix[..^1]);
            if (entries == "-")
            {
                return;
            }

            Assert.True(_files.CreateDirectory(prefix[..^1]).IsSuccess);
        }

        foreach (string entry in entries.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = entry.Split('=');
            string text = parts.Length == 1 ? entry : parts[1] == "sidecar" ? Sidecar : parts[1];
            Assert.True((entry[^1] == '/'
                ? _files.CreateDirectory(prefix + entry[..^1])
                : _files.WriteAllBytes(prefix + parts[0], Encoding.UTF8.GetBytes(text))).IsSuccess);
        }
    }

    private void Write(string path, string contents) =>
        Assert.True(_files.WriteAllBytes(VfsPath.Parse(path).RelativePath, Encoding.UTF8.GetBytes(contents)).IsSuccess);

    private ImportContext Context(ImportLimits? limits = null, CancellationToken? token = null) => new(
        _mounts,
        _reads,
        VfsPath.Parse("res://not/read"),
        default,
        default,
        limits ?? new ImportLimits(),
        [],
        default,
        allowNewOutputs: false,
        token ?? TestContext.Current.CancellationToken);
}
