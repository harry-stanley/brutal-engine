using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Assets.Tests;

/// <summary>
/// The contract between the asset database and a loader (docs/design/assets.md section 4). Contexts are built through
/// the internal constructor the database will use, with <see cref="FakeDatabase"/> in the database's place.
/// </summary>
public sealed class LoaderContractTests
{
    private const BindingFlags PublicDeclared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static
        | BindingFlags.DeclaredOnly;

    // Iterations for the allocation window: enough that one stray allocation per call can't hide in rounding.
    private const int AllocationIterations = 1_000;

    // The asset being loaded, whose dependencies the lookups read.
    private const string SubjectText = "0f8fad5b-d9cb-469f-a165-70867728950e";

    /// <summary>The public members of <see cref="AssetLoadContext"/>, so a new one without a default-context row fails.</summary>
    public static TheoryData<string> ContextMembers =>
    [
        .. typeof(AssetLoadContext).GetMembers(PublicDeclared)
            .Where(m => m is PropertyInfo or MethodInfo { IsSpecialName: false })
            .Select(m => m.Name),
    ];

    [Fact]
    public void Interface_MatchesNote()
    {
        Type type = typeof(IAssetLoader<>);
        Type parameter = Assert.Single(type.GetGenericArguments());

        Assert.True(type.IsPublic && type.IsInterface);
        Assert.Empty(type.GetInterfaces());

        // where T : class, invariant and with no other constraint.
        Assert.Equal(GenericParameterAttributes.ReferenceTypeConstraint, parameter.GenericParameterAttributes);
        Assert.Empty(parameter.GetGenericParameterConstraints());
        Assert.Equal(
            [
                "BrutalEngine.Assets.AssetKind Kind { get; }",
                "BrutalEngine.Assets.AssetLoaderTraits Traits { get; }",
                "BrutalEngine.Core.Result`1[T] Load(in BrutalEngine.Assets.AssetLoadContext& context)",
                "System.Void Release(T asset, BrutalEngine.Assets.AssetReleaseReason reason)",
            ],
            Members(type, PublicDeclared | BindingFlags.NonPublic));

        // No member has a default body: a loader that leaves one out, Release above all, must not compile.
        Assert.All(type.GetMethods(PublicDeclared | BindingFlags.NonPublic), m => Assert.True(m.IsAbstract, m.Name));
    }

    [Fact]
    public void Traits_MatchesNote()
    {
        Type type = typeof(AssetLoaderTraits);

        Assert.True(type.IsPublic && type.IsValueType && type.IsDefined(typeof(IsReadOnlyAttribute)));

        // The three properties of the note; the rest is what the compiler generates for a record struct.
        Assert.Equal(
            [
                "BrutalEngine.Assets.AssetContentMode Content { get; init; }",
                "BrutalEngine.Assets.AssetLoadThread Thread { get; init; }",
                "System.Boolean Equals(BrutalEngine.Assets.AssetLoaderTraits other)",
                "System.Boolean Equals(System.Object obj)",
                "System.Boolean RecreateOnDeviceLoss { get; init; }",
                "System.Int32 GetHashCode()",
                "System.String ToString()",
            ],
            Members(type, PublicDeclared));
    }

    [Fact]
    public void Traits_Defaults()
    {
        foreach (AssetLoaderTraits traits in new[] { default, new AssetLoaderTraits() })
        {
            Assert.Equal(AssetLoadThread.Worker, traits.Thread);
            Assert.Equal(AssetContentMode.Bytes, traits.Content);
            Assert.False(traits.RecreateOnDeviceLoss);
        }
    }

    [Fact]
    public void Traits_EachProperty_KeepsItsOwnValue()
    {
        Assert.Equal(
            (AssetLoadThread.OwnerThread, AssetContentMode.Bytes, false),
            Values(new AssetLoaderTraits { Thread = AssetLoadThread.OwnerThread }));
        Assert.Equal(
            (AssetLoadThread.Worker, AssetContentMode.Stream, false),
            Values(new AssetLoaderTraits { Content = AssetContentMode.Stream }));
        Assert.Equal(
            (AssetLoadThread.Worker, AssetContentMode.Bytes, true),
            Values(new AssetLoaderTraits { RecreateOnDeviceLoss = true }));

        static (AssetLoadThread, AssetContentMode, bool) Values(AssetLoaderTraits traits) =>
            (traits.Thread, traits.Content, traits.RecreateOnDeviceLoss);
    }

    [Fact]
    public void Context_MatchesNote()
    {
        Type type = typeof(AssetLoadContext);

        Assert.True(type.IsPublic && type.IsByRefLike && type.IsDefined(typeof(IsReadOnlyAttribute)));

        // Only the database makes contexts, so no constructor is public.
        Assert.Empty(type.GetConstructors());

        Assert.Equal(
            [
                "BrutalEngine.Assets.AssetContentSource Content { get; }",
                "BrutalEngine.Assets.AssetHandle`1[TDep] GetDependencyHandle(BrutalEngine.Assets.AssetId id)",
                "BrutalEngine.Assets.AssetId Id { get; }",
                "BrutalEngine.Assets.AssetKind Kind { get; }",
                "System.ReadOnlySpan`1[BrutalEngine.Assets.AssetId] Dependencies { get; }",
                "System.ReadOnlySpan`1[System.Byte] Data { get; }",
                "System.String Name { get; }",
                "System.Threading.CancellationToken CancellationToken { get; }",
                "TDep GetDependency(BrutalEngine.Assets.AssetId id)",
            ],
            Members(type, PublicDeclared));
        foreach (string method in new[] { nameof(AssetLoadContext.GetDependency), nameof(AssetLoadContext.GetDependencyHandle) })
        {
            Type parameter = Assert.Single(type.GetMethod(method)!.GetGenericArguments());
            Assert.Equal(GenericParameterAttributes.ReferenceTypeConstraint, parameter.GenericParameterAttributes);
        }
    }

    [Fact]
    public void Context_PropertiesRoundTrip()
    {
        using CancellationTokenSource source = new();
        AssetId id = Id(SubjectText);
        var kind = AssetKind.FromCode("levl");
        byte[] data = [3, 1, 2];
        AssetId[] dependencies = SortedIds();
        using AssetPack pack = AssetPack.Open(new MemoryStream(PackWriter.Write(TestPacks.WorkedExample)), "game.bepack").Value;
        AssetContentSource content = new(pack, 0);
        AssetLoadContext context = new(id, kind, "levels/one.json", data, content, dependencies, new FakeDatabase(), source.Token);

        Assert.Equal(id, context.Id);
        Assert.Equal(kind, context.Kind);
        Assert.Equal("levels/one.json", context.Name);

        // Span equality is the same memory, so neither is a copy.
        Assert.True(context.Data == new ReadOnlySpan<byte>(data));
        Assert.Same(content, context.Content);
        Assert.True(context.Dependencies == new ReadOnlySpan<AssetId>(dependencies));
        Assert.Equal(source.Token, context.CancellationToken);

        source.Cancel();

        Assert.True(context.CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public void Context_NoDataNoDependencies_ReadsAsEmpty()
    {
        AssetLoadContext context = new(
            default, default, string.Empty, [], null, [], new FakeDatabase(), TestContext.Current.CancellationToken);

        Assert.Equal(default, context.Id);
        Assert.Equal(default, context.Kind);
        Assert.Equal(string.Empty, context.Name);
        Assert.True(context.Data.IsEmpty);
        Assert.Null(context.Content);
        Assert.True(context.Dependencies.IsEmpty);
        Assert.Equal(TestContext.Current.CancellationToken, context.CancellationToken);
    }

    [Fact]
    public void Constructor_NullNameOrResolver_Throws()
    {
        Assert.Throws<ArgumentNullException>("name", static () => Create(null!, new FakeDatabase()));
        Assert.Throws<ArgumentNullException>("resolver", static () => Create("a.bin", null!));

        static void Create(string name, FakeDatabase resolver) =>
            _ = new AssetLoadContext(default, default, name, [], null, [], resolver, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(nameof(AssetLoadContext.GetDependency))]
    [InlineData(nameof(AssetLoadContext.GetDependencyHandle))]
    public void GetDependency_ListedTypedUnlisted(string method)
    {
        AssetId[] ids = SortedIds();
        AssetId listed = ids[1];
        AssetId unlisted = ids[2];
        AssetId[] dependencies = [ids[0], listed, ids[3]];
        FakeDatabase database = new();
        foreach (AssetId id in ids)
        {
            // The unlisted id is loaded too, so only the list keeps it from the loader.
            database.Add(id, new Palette(id.ToString()));
        }

        // Listed, and of the type asked for.
        AssertFound<Palette>(method, database, dependencies, listed);

        // Listed, of another type: names the id, the asset being loaded, the type the object has and the one asked for.
        InvalidOperationException typed = Assert.Throws<InvalidOperationException>(
            () => _ = Lookup<Sprite>(method, database, dependencies, listed));
        Assert.Contains($"Dependency {listed} of asset {SubjectText} is loaded as", typed.Message, StringComparison.Ordinal);
        Assert.Contains($"loaded as {typeof(Palette)}, which isn't a {typeof(Sprite)}", typed.Message, StringComparison.Ordinal);

        // Not listed: names the id and the type asked for, and the database is never asked.
        database.Asked.Clear();
        InvalidOperationException notListed = Assert.Throws<InvalidOperationException>(
            () => _ = Lookup<Palette>(method, database, dependencies, unlisted));
        Assert.Contains($"{SubjectText} doesn't list {unlisted} as a dependency", notListed.Message, StringComparison.Ordinal);
        Assert.Contains(typeof(Palette).ToString(), notListed.Message, StringComparison.Ordinal);
        Assert.Empty(database.Asked);
    }

    [Theory]
    [InlineData(5, 0)] // first
    [InlineData(5, 1)]
    [InlineData(5, 2)] // middle
    [InlineData(5, 3)]
    [InlineData(5, 4)] // last
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    [InlineData(1, 0)] // the only one
    [InlineData(0, -1)] // none: every lookup throws
    public void GetDependency_Positions(int count, int index)
    {
        AssetId[] ids = SortedIds();
        AssetId[] dependencies = ids[..count];
        FakeDatabase database = new();
        List<AssetId> unlisted = [default, .. ids[count..]];
        foreach (AssetId id in ids)
        {
            // The ids just below and just above each one: before the first, between every pair and after the last.
            unlisted.AddRange([Neighbour(id, "1f"), Neighbour(id, "21")]);
        }

        foreach (AssetId id in ids.Concat(unlisted).Distinct())
        {
            database.Add(id, new Palette(id.ToString()));
        }

        foreach (string method in new[] { nameof(AssetLoadContext.GetDependency), nameof(AssetLoadContext.GetDependencyHandle) })
        {
            if (index >= 0)
            {
                AssertFound<Palette>(method, database, dependencies, dependencies[index]);
            }

            foreach (AssetId id in unlisted)
            {
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                    () => _ = Lookup<Palette>(method, database, dependencies, id));
                Assert.Contains($"doesn't list {id} as a dependency", error.Message, StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData(nameof(AssetLoadContext.GetDependency))]
    [InlineData(nameof(AssetLoadContext.GetDependencyHandle))]
    public void GetDependency_BaseTypeOfTheObject_Succeeds(string method)
    {
        AssetId id = SortedIds()[0];
        FakeDatabase database = new();
        database.Add(id, new AnimatedSprite("walk", [1], new Palette("warm"), default));

        AssertFound<AnimatedSprite>(method, database, [id], id);
        AssertFound<Sprite>(method, database, [id], id);
        AssertFound<IEquatable<AnimatedSprite>>(method, database, [id], id);
        AssertFound<object>(method, database, [id], id);

        // The other direction fails: a base object isn't the derived type.
        FakeDatabase baseOnly = new();
        baseOnly.Add(id, new Sprite("walk", [1], new Palette("warm"), default));
        Assert.Throws<InvalidOperationException>(() => _ = Lookup<AnimatedSprite>(method, baseOnly, [id], id));
    }

    [Theory]
    [InlineData(nameof(AssetLoadContext.GetDependency))]
    [InlineData(nameof(AssetLoadContext.GetDependencyHandle))]
    public void GetDependency_ListedButNotLoaded_ThrowsAsADatabaseBug(string method)
    {
        AssetId[] ids = SortedIds();
        FakeDatabase database = new();
        database.Add(ids[0], new Palette("warm"));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => _ = Lookup<Palette>(method, database, ids, ids[1]));

        Assert.Equal([ids[1]], database.Asked);
        Assert.Contains($"Asset {SubjectText} lists {ids[1]} as a dependency", error.Message, StringComparison.Ordinal);
        Assert.Contains(typeof(Palette).ToString(), error.Message, StringComparison.Ordinal);
        Assert.Contains("bug in the asset database", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(ContextMembers))]
    public void DefaultContext_Throws(string member)
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => ReadDefault(member));

        Assert.Contains("not created by the asset database", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FakeLoader_LoadsThroughContext()
    {
        AssetId paletteId = SortedIds()[2];
        Palette palette = new("warm");
        FakeDatabase database = new();
        database.Add(SortedIds()[0], new Palette("cold"));
        Handle paletteHandle = database.Add(paletteId, palette);
        SpriteLoader loader = new();

        AssetId[] dependencies = [SortedIds()[0], paletteId];
        CancellationToken token = TestContext.Current.CancellationToken;

        Result<Sprite> loaded = Load(loader, "sprites/hero.png", [7, 8, 9], dependencies, database, token);

        Assert.True(loaded.IsSuccess);
        Sprite sprite = loaded.Value;
        Assert.Equal("sprites/hero.png", sprite.Name);
        Assert.Equal([7, 8, 9], sprite.Pixels);
        Assert.Same(palette, sprite.Palette);
        Assert.Equal(new AssetHandle<Palette>(paletteHandle), sprite.PaletteHandle);

        // Bad content and a cancelled load are the loader's own failed results.
        Result<Sprite> failed = Load(loader, "sprites/empty.png", [], [], database, token);
        Assert.Equal(new EngineError(ErrorKind.InvalidData, "sprites/empty.png has no pixels"), failed.Error);
        Result<Sprite> cancelled = Load(loader, "sprites/hero.png", [7], dependencies, database, new CancellationToken(canceled: true));
        Assert.Equal(new EngineError(ErrorKind.Cancelled, "sprites/hero.png is no longer wanted"), cancelled.Error);

        // Release is given the object and the reason, whichever it is.
        AssetReleaseReason[] reasons = Enum.GetValues<AssetReleaseReason>();
        foreach (AssetReleaseReason reason in reasons)
        {
            Release(loader, sprite, reason);
        }

        Assert.Equal(reasons.Select(reason => (sprite, reason)), loader.Released);
    }

    [Fact]
    public void Lookups_DoNotAllocate()
    {
        AssetId[] ids = SortedIds();
        FakeDatabase database = new();
        foreach (AssetId id in ids)
        {
            database.Add(id, new Palette("warm"));
        }

        database.Asked.EnsureCapacity(2 * ids.Length);
        AssetLoadContext context = Context(database, ids);

        // Warm up every measured call, so first-use runtime work stays out of the window.
        long checksum = Exercise(1, in context, database);

        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Exercise(AllocationIterations, in context, database);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    /// <summary>
    /// Reads every property of a context, looks up every dependency both ways, and reads and compares traits, folding
    /// each result into a checksum so none is dropped.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(int iterations, in AssetLoadContext context, FakeDatabase database)
    {
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            checksum += context.Id.IsNone ? 1 : 2;
            checksum += context.Kind.Value;
            checksum += context.Name.Length;
            checksum += context.Data.Length;
            checksum += context.Content is null ? 1 : 2;
            checksum += context.CancellationToken.CanBeCanceled ? 1 : 2;
            foreach (AssetId id in context.Dependencies)
            {
                checksum += context.GetDependency<Palette>(id).Name.Length;
                checksum += context.GetDependencyHandle<Palette>(id).Value.Index;
            }

            // Within the capacity reserved before the window.
            database.Asked.Clear();

            AssetLoaderTraits traits = new() { Thread = (AssetLoadThread)(i & 1), RecreateOnDeviceLoss = true };
            checksum += (int)traits.Thread + (int)traits.Content + (traits.RecreateOnDeviceLoss ? 1 : 2);
            checksum += traits == default ? 1 : 2;
            checksum += traits.GetHashCode();
        }

        return checksum;
    }

    // Reads one member of default(AssetLoadContext), which a lambda can't capture. A member with no arm fails its row.
    private static void ReadDefault(string member)
    {
        AssetLoadContext context = default;
        switch (member)
        {
            case nameof(AssetLoadContext.Id):
                _ = context.Id;
                break;
            case nameof(AssetLoadContext.Kind):
                _ = context.Kind;
                break;
            case nameof(AssetLoadContext.Name):
                _ = context.Name;
                break;
            case nameof(AssetLoadContext.Data):
                _ = context.Data;
                break;
            case nameof(AssetLoadContext.Content):
                _ = context.Content;
                break;
            case nameof(AssetLoadContext.Dependencies):
                _ = context.Dependencies;
                break;
            case nameof(AssetLoadContext.CancellationToken):
                _ = context.CancellationToken;
                break;
            case nameof(AssetLoadContext.GetDependency):
                _ = context.GetDependency<Palette>(Id(SubjectText));
                break;
            case nameof(AssetLoadContext.GetDependencyHandle):
                _ = context.GetDependencyHandle<Palette>(Id(SubjectText));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "No row reads this member.");
        }
    }

    /// <summary>Asserts that a lookup gives the object or the handle the database holds for the id, asking it once.</summary>
    private static void AssertFound<TDep>(string method, FakeDatabase database, AssetId[] dependencies, AssetId id)
        where TDep : class
    {
        database.Asked.Clear();

        (object? asset, Handle handle) = Lookup<TDep>(method, database, dependencies, id);

        (object expectedAsset, Handle expectedHandle) = database.Loaded[id];
        if (method == nameof(AssetLoadContext.GetDependency))
        {
            Assert.Same(expectedAsset, asset);
        }
        else
        {
            Assert.Equal(expectedHandle, handle);
        }

        Assert.Equal([id], database.Asked);
    }

    // Calls one of the two lookups on a context of its own; the result the method doesn't give is null.
    private static (object? Asset, Handle Handle) Lookup<TDep>(
        string method, FakeDatabase database, AssetId[] dependencies, AssetId id)
        where TDep : class
    {
        AssetLoadContext context = Context(database, dependencies);
        return method == nameof(AssetLoadContext.GetDependency)
            ? (context.GetDependency<TDep>(id), Handle.Null)
            : (null, context.GetDependencyHandle<TDep>(id).Value);
    }

    private static AssetLoadContext Context(FakeDatabase database, AssetId[] dependencies) => new(
        Id(SubjectText), AssetKind.Bytes, "data/subject.bin", [1, 2, 3], null, dependencies, database, TestContext.Current.CancellationToken);

    // Through the interface, as the database calls a loader.
    private static Result<T> Load<T>(
        IAssetLoader<T> loader, string name, byte[] data, AssetId[] dependencies, FakeDatabase database, CancellationToken token)
        where T : class
    {
        AssetLoadContext context = new(Id(SubjectText), loader.Kind, name, data, null, dependencies, database, token);
        return loader.Load(in context);
    }

    private static void Release<T>(IAssetLoader<T> loader, T asset, AssetReleaseReason reason)
        where T : class => loader.Release(asset, reason);

    // Five ids in ascending order. Neighbours differ in the low half only, in the high half only or in both, and some
    // halves have their top bit set, so an order that isn't AssetId's puts them elsewhere.
    private static AssetId[] SortedIds() =>
    [
        Id("00000000-0000-0000-0000-000000000020"),
        Id("00000000-0000-0000-8000-000000000020"),
        Id("00000001-0000-0000-0000-000000000020"),
        Id("7fffffff-0000-4000-8000-000000000020"),
        Id("80000000-0000-0000-0000-000000000020"),
    ];

    // The id with its last two digits replaced.
    private static AssetId Neighbour(AssetId id, string lastDigits) => Id(id.ToString()[..^2] + lastDigits);

    private static AssetId Id(string text) => AssetId.Parse(text);

    /// <summary>A type's properties and methods as text, in ordinal order, to compare with a literal table.</summary>
    private static string[] Members(Type type, BindingFlags flags)
    {
        IEnumerable<string> properties = type.GetProperties(flags).Select(p =>
            $"{p.PropertyType} {p.Name} {{ {(p.CanRead ? "get; " : string.Empty)}{Setter(p)}}}");
        IEnumerable<string> methods = type.GetMethods(flags).Where(m => !m.IsSpecialName).Select(m =>
            $"{m.ReturnType} {m.Name}({string.Join(", ", m.GetParameters().Select(p => $"{(p.IsIn ? "in " : string.Empty)}{p.ParameterType} {p.Name}"))})");
        IEnumerable<string> others = type.GetFields(flags).Select(f => $"field {f.Name}")
            .Concat(type.GetEvents(flags).Select(e => $"event {e.Name}"));
        return [.. properties.Concat(methods).Concat(others).Order(StringComparer.Ordinal)];

        static string Setter(PropertyInfo property) => property.SetMethod switch
        {
            null => string.Empty,
            MethodInfo setter when setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)) => "init; ",
            _ => "set; ",
        };
    }

    /// <summary>
    /// Stands in for the asset database: it has an object and a handle for each id added to it, and records the ids it's
    /// asked for.
    /// </summary>
    private sealed class FakeDatabase : AssetLoadContext.IDependencyResolver
    {
        public Dictionary<AssetId, (object Asset, Handle Handle)> Loaded { get; } = [];

        public List<AssetId> Asked { get; } = [];

        public Handle Add(AssetId id, object asset)
        {
            Handle handle = new((uint)Loaded.Count, 7);
            Loaded.Add(id, (asset, handle));
            return handle;
        }

        public bool TryResolve(AssetId id, [NotNullWhen(true)] out object? asset, out Handle handle)
        {
            Asked.Add(id);
            bool found = Loaded.TryGetValue(id, out (object Asset, Handle Handle) loaded);
            asset = loaded.Asset;
            handle = loaded.Handle;
            return found;
        }
    }

    // Asset types of the tests' own.
    private sealed record Palette(string Name);

    private record Sprite(string Name, byte[] Pixels, Palette Palette, AssetHandle<Palette> PaletteHandle);

    private sealed record AnimatedSprite(string Name, byte[] Pixels, Palette Palette, AssetHandle<Palette> PaletteHandle)
        : Sprite(Name, Pixels, Palette, PaletteHandle);

    /// <summary>A loader that uses all of the contract: its last dependency is the sprite's palette.</summary>
    private sealed class SpriteLoader : IAssetLoader<Sprite>
    {
        public List<(Sprite Asset, AssetReleaseReason Reason)> Released { get; } = [];

        public AssetKind Kind => AssetKind.FromCode("sprt");

        public AssetLoaderTraits Traits => new() { Thread = AssetLoadThread.OwnerThread, RecreateOnDeviceLoss = true };

        public Result<Sprite> Load(in AssetLoadContext context)
        {
            if (context.CancellationToken.IsCancellationRequested)
            {
                return new EngineError(ErrorKind.Cancelled, $"{context.Name} is no longer wanted");
            }

            if (context.Data.IsEmpty)
            {
                return new EngineError(ErrorKind.InvalidData, $"{context.Name} has no pixels");
            }

            AssetId palette = context.Dependencies[^1];
            return new Sprite(
                context.Name,
                context.Data.ToArray(),
                context.GetDependency<Palette>(palette),
                context.GetDependencyHandle<Palette>(palette));
        }

        public void Release(Sprite asset, AssetReleaseReason reason) => Released.Add((asset, reason));
    }
}
