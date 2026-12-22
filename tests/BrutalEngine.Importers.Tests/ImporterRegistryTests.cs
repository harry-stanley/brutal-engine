using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using BrutalEngine.Platform.Vfs;
using CsCheck;
using Xunit;

namespace BrutalEngine.Importers.Tests;

/// <summary>
/// Which importers a registry takes, and which one it finds for an id or a source file
/// (docs/design/asset-pipeline.md, section 2).
/// </summary>
public sealed class ImporterRegistryTests
{
    private const string Test = "BrutalEngine.Importers.Tests.TestImporter";

    private const string Other = "BrutalEngine.Importers.Tests.ImporterRegistryTests+OtherImporter";

    [Theory]
    [InlineData("res://ui.atlas.json", "atlas")]
    [InlineData("res://UI.Atlas.Json", "atlas")]
    [InlineData("res://a.json", "json")]
    [InlineData("res://x.atlas2.json", "json")]
    [InlineData("res://atlas.json", "json")]
    [InlineData("res://.atlas.json", "json")] // Nothing in front of the longer extension, but ".atlas" in front of the shorter.
    [InlineData("res://A.B.PNG", "image")]
    [InlineData("res://a.tga", "image")]
    [InlineData("user://deep/hero.png", "image")]
    [InlineData("res://a.json/b.png", "image")]
    [InlineData("res://b.pk", "pack")]
    [InlineData("res://b.PK", "pack")]
    [InlineData("res://b.p\u212A", null)] // The Kelvin sign: its invariant lower case is an ASCII k.
    [InlineData("res://b.j\u017Fon", null)] // The long s: its upper case is an ASCII S.
    [InlineData("res://png", null)]
    [InlineData("res://.png", null)]
    [InlineData("res://deep/.png", null)]
    [InlineData("res://deep/.atlas.json", "json")]
    [InlineData("res://a.pngx", null)]
    [InlineData("res://a.png.bak", null)]
    [InlineData("res://a.png/b", null)]
    [InlineData("res://", null)]
    public void TryGetForPath_LongestExtensionWins(string path, string? expected)
    {
        IImporter[] importers =
        [
            new TestImporter("json", ".json"),
            new TestImporter("atlas", ".atlas.json"),
            new TestImporter("image", ".png", ".tga"),
            new TestImporter("pack", ".pk"),
        ];
        var source = VfsPath.Parse(path);

        // Added both ways round, so taking the first or the last match fails one of them.
        AssertFinds(Frozen(importers));
        AssertFinds(Frozen([.. importers.Reverse()]));

        void AssertFinds(ImporterRegistry registry)
        {
            Assert.Equal(expected is not null, registry.TryGetForPath(source, out IImporter? importer));
            Assert.Equal(expected, importer?.Info.Id);
            Assert.Same(importer, registry.FindForPath(source)?.Importer);
        }
    }

    [Fact]
    public void RandomExtensions_MatchPlainSearch()
    {
        // Few parts, so that extensions are often the ends of each other and names often end in several of them.
        string[] extensionParts = [".a", ".b", ".ab", ".k", ".b-", "._k"];
        string[] nameParts = ["a", "B", ".a", ".A", ".b", ".aB", ".K", ".k", ".\u212A", ".b-", "._k", ".x"];
        string[] folders = ["a/", ".b/"];
        Gen<string> extension = Joined(extensionParts, 1, 3);
        int contested = 0;
        int bareInFolder = 0;

        Gen.Select(extension.Array[1, 3].Array[0, 6], Joined(folders, 0, 2), Joined(nameParts, 0, 5)).Sample(
            (claims, folder, name) =>
            {
                Dictionary<string, IImporter> owners = new(StringComparer.Ordinal);
                ImporterRegistry registry = new();
                foreach (string[] claim in claims)
                {
                    string[] free = [.. claim.Distinct().Where(e => !owners.ContainsKey(e))];
                    if (free.Length > 0)
                    {
                        TestImporter importer = new($"i{owners.Count}", free);
                        registry.Add(importer);
                        Array.ForEach(free, e => owners.Add(e, importer));
                    }
                }

                registry.Freeze();
                string lower = string.Concat(name.Select(c => c is >= 'A' and <= 'Z' ? (char)(c + 32) : c));
                string[] matches = [.. owners.Keys.Where(e => lower.Length > e.Length && lower.EndsWith(e, StringComparison.Ordinal))];

                // Without a name the last folder would be the name, so only the root goes without one.
                string path = name.Length > 0 ? folder + name : "";
                bool found = registry.TryGetForPath(VfsPath.Parse("res://" + path), out IImporter? actual);

                Assert.Equal(matches.Length > 0, found);
                Assert.Same(matches.MaxBy(e => e.Length) is { } longest ? owners[longest] : null, actual);
                if (matches.Length > 1)
                {
                    _ = Interlocked.Increment(ref contested);
                }

                if (path.Length > name.Length && owners.ContainsKey(lower))
                {
                    _ = Interlocked.Increment(ref bareInFolder);
                }
            },
            iter: 2_000);

        Assert.True(contested > 0, "No name ended in two extensions.");
        Assert.True(bareInFolder > 0, "No file in a folder was called just like an extension.");

        static Gen<string> Joined(string[] parts, int fewest, int most) =>
            Gen.Int[0, parts.Length - 1].Array[fewest, most].Select(picks => string.Concat(picks.Select(i => parts[i])));
    }

    [Theory]
    [InlineData("a a-b a0 aa ab b z")]
    [InlineData("z b ab aa a0 a-b a")]
    [InlineData("ab z a0 a b aa a-b")]
    public void Importers_AreOrdinalById(string added)
    {
        // Danish sorts aa as å, after z.
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("da-DK");

        ImporterRegistry registry = Frozen([.. added.Split(' ').Select(id => new TestImporter(id, "." + id))]);

        Assert.Equal(["a", "a-b", "a0", "aa", "ab", "b", "z"], registry.Importers.Select(i => i.Info.Id));
    }

    [Fact]
    public void Importers_IsReadOnly()
    {
        TestImporter image = new("image", ".png");
        IList<IImporter> importers = Assert.IsType<IList<IImporter>>(Frozen(image).Importers, exactMatch: false);

        Assert.Throws<NotSupportedException>(() => importers[0] = new TestImporter("other", ".other"));
        Assert.Same(image, importers[0]);
    }

    /// <summary>
    /// An importer that a registry holding <c>image</c> (<c>.png</c>, <c>.tga</c>) refuses, and the exception. Each breaks
    /// the rules after the one that is reported too, where it can.
    /// </summary>
    public static TheoryData<IImporter?, Type, string> Refused => new()
    {
        { null, typeof(ArgumentNullException), "" },
        { new OtherImporter(() => null!), typeof(ArgumentException), $"{Other} can't be registered: its Info is null" },
        {
            new OtherImporter(() => TestImporter.Declare("image", [".png"]) with { Version = 0 }),
            typeof(ArgumentException),
            $"{Other} can't be registered: Version must be at least 1, but it is 0"
        },
        {
            new OtherImporter(() => TestImporter.Declare("image", null!)),
            typeof(ArgumentException),
            $"{Other} can't be registered: Extensions must have 1 to 32 entries, found 0"
        },
        {
            new OtherImporter(() => TestImporter.Declare("image", [".new", ".png"])),
            typeof(InvalidOperationException),
            $"{Other} can't be registered: {Test} already has the id 'image'"
        },
        {
            new OtherImporter(() => TestImporter.Declare("new", [".new", ".tga", ".png"])),
            typeof(InvalidOperationException),
            $"{Other} can't be registered: {Test} already claims the extension '.tga'"
        },
        { new OtherImporter(() => throw new NotSupportedException("no Info")), typeof(NotSupportedException), "no Info" },
        {
            new OtherImporter(() => TestImporter.Declare("new", new LiveList(() => throw new NotSupportedException("no list")))),
            typeof(NotSupportedException),
            "no list"
        },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void Add_Refused_ChangesNothing(IImporter? refused, Type exception, string message)
    {
        TestImporter image = new("image", ".png", ".tga");
        ImporterRegistry registry = new();
        registry.Add(image);

        // A difference, because the test runner reads Info too, for the row's display name.
        int? reads = (refused as TestImporter)?.InfoReads;
        Assert.StartsWith(message, Assert.Throws(exception, () => registry.Add(refused!)).Message, StringComparison.Ordinal);
        Assert.Equal(reads + 1, (refused as TestImporter)?.InfoReads);

        // The id and the extension some of the refused ones got past the checks with are still free.
        TestImporter next = new("new", ".new");
        registry.Add(next);
        registry.Freeze();
        Assert.Equal([image, next], registry.Importers);
        Assert.Same(image, registry.FindById("image")?.Importer);
        Assert.Same(image, registry.FindForPath(VfsPath.Parse("res://a.png"))?.Importer);
        Assert.Same(image, registry.FindForPath(VfsPath.Parse("res://a.tga"))?.Importer);
    }

    [Fact]
    public void Add_ImporterFreezesTheRegistry_Refused()
    {
        TestImporter image = new("image", ".png");
        ImporterRegistry registry = new();
        registry.Add(image);

        // The list is read after Info itself, the last of the importer's own code that Add runs.
        TestImporter freezing = new(TestImporter.Declare("new", new LiveList(() =>
        {
            registry.Freeze();
            return ".new";
        })));

        Assert.EndsWith("the registry is frozen", Assert.Throws<InvalidOperationException>(() => registry.Add(freezing)).Message, StringComparison.Ordinal);
        Assert.Equal([image], registry.Importers);
        Assert.Null(registry.FindById("new"));
        Assert.Null(registry.FindForPath(VfsPath.Parse("res://a.new")));
    }

    [Fact]
    public void Info_IsReadOnceAndCopied()
    {
        List<string> extensions = [".one"];
        ImporterInfo declared = TestImporter.Declare("first", extensions) with { Version = 7, Fingerprint = "lib 2" };
        ImporterInfo info = declared;
        TestImporter importer = new(() => info);
        ImporterRegistry registry = new();

        registry.Add(importer);
        info = TestImporter.Declare("second", [".two"]);
        extensions[0] = ".three";

        // The clash is with what the importer said when it was added.
        Assert.Throws<InvalidOperationException>(() => registry.Add(new TestImporter("other", ".one")));
        registry.Freeze();
        Assert.True(registry.TryGetById("first", out IImporter? byId));
        Assert.Same(importer, byId);
        Assert.False(registry.TryGetById("second", out _));
        Assert.True(registry.TryGetForPath(VfsPath.Parse("res://a.one"), out IImporter? byPath));
        Assert.Same(importer, byPath);
        Assert.False(registry.TryGetForPath(VfsPath.Parse("res://a.two"), out _));
        Assert.False(registry.TryGetForPath(VfsPath.Parse("res://a.three"), out _));

        ImporterInfo kept = registry.FindById("first")!.Info;
        Assert.Equal([".one"], kept.Extensions);
        Assert.Equal(declared with { Extensions = kept.Extensions }, kept);
        Assert.Equal(1, importer.InfoReads);
    }

    [Fact]
    public void Add_ExtensionsDifferOnEachRead_FirstReadIsCheckedAndKept()
    {
        int reads = 0;
        LiveList extensions = new(() => ++reads == 1 ? ".first" : "not an extension");
        TestImporter importer = new(TestImporter.Declare("live", extensions));

        ImporterRegistry registry = Frozen(importer);

        Assert.Same(importer, registry.FindForPath(VfsPath.Parse("res://a.first"))?.Importer);
        Assert.Equal([".first"], registry.FindById("live")!.Info.Extensions);
    }

    /// <summary>
    /// A call, whether the registry is frozen when it is made, and the exception with the parameter it names: null for a
    /// call that does nothing. A wrong argument is reported ahead of the wrong moment.
    /// </summary>
    public static TheoryData<bool, Action<ImporterRegistry>, Type?, string?> Calls => new()
    {
        { false, r => _ = r.Importers, typeof(InvalidOperationException), null },
        { false, r => r.TryGetById("image", out _), typeof(InvalidOperationException), null },
        { false, r => r.TryGetById(null!, out _), typeof(ArgumentNullException), "id" },
        { false, r => r.TryGetForPath(VfsPath.Parse("res://a.png"), out _), typeof(InvalidOperationException), null },
        { false, r => r.TryGetForPath(default, out _), typeof(ArgumentException), "source" },
        { true, r => r.TryGetById(null!, out _), typeof(ArgumentNullException), "id" },
        { true, r => r.TryGetForPath(default, out _), typeof(ArgumentException), "source" },
        { true, r => r.Add(new TestImporter("late", ".late")), typeof(InvalidOperationException), null },
        { true, r => r.Add(new TestImporter(() => throw new NotSupportedException())), typeof(InvalidOperationException), null },
        { true, r => r.Add(null!), typeof(ArgumentNullException), "importer" },
        { true, r => r.Freeze(), null, null },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public void FrozenRules(bool frozen, Action<ImporterRegistry> call, Type? exception, string? parameter)
    {
        TestImporter image = new("image", ".png");
        ImporterRegistry registry = new();
        registry.Add(image);
        IReadOnlyList<IImporter>? importers = null;
        if (frozen)
        {
            registry.Freeze();
            importers = registry.Importers;
        }

        Exception? thrown = Record.Exception(() => call(registry));

        Assert.Equal(exception, thrown?.GetType());
        Assert.Equal(parameter, (thrown as ArgumentException)?.ParamName);
        Assert.Equal(frozen, registry.IsFrozen);
        registry.Freeze();
        Assert.True(registry.IsFrozen);
        Assert.Equal([image], registry.Importers);
        Assert.Same(importers ?? registry.Importers, registry.Importers);
    }

    [Fact]
    public void EmptyRegistry_Frozen_FindsNothing()
    {
        ImporterRegistry registry = Frozen();

        Assert.Empty(registry.Importers);
        Assert.False(registry.TryGetById("image", out IImporter? byId));
        Assert.Null(byId);
        Assert.False(registry.TryGetForPath(VfsPath.Parse("res://a.png"), out IImporter? byPath));
        Assert.Null(byPath);
    }

    [Theory]
    [InlineData("image", true)]
    [InlineData("Image", false)]
    [InlineData("imag", false)]
    [InlineData("image ", false)]
    [InlineData("", false)]
    [InlineData(".png", false)]
    public void TryGetById_ExactIdOnly(string id, bool expected)
    {
        TestImporter image = new("image", ".png");

        Assert.Equal(expected, Frozen(image).TryGetById(id, out IImporter? importer));
        Assert.Same(expected ? image : null, importer);
    }

    private static ImporterRegistry Frozen(params IImporter[] importers)
    {
        ImporterRegistry registry = new();
        Array.ForEach(importers, registry.Add);
        registry.Freeze();
        return registry;
    }

    /// <summary>A second importer type, so that a message can swap the two.</summary>
    private sealed class OtherImporter(Func<ImporterInfo> info) : TestImporter(info);

    /// <summary>A list of one extension that is asked for anew on every read.</summary>
    private sealed class LiveList(Func<string> read) : IReadOnlyList<string>
    {
        public int Count => 1;

        public string this[int index] => read();

        public IEnumerator<string> GetEnumerator()
        {
            yield return read();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
