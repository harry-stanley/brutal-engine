using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>The asset database's loaders (docs/design/assets.md section 3).</summary>
public sealed class AssetDatabaseTests
{
    [Fact]
    public void LoaderSlot_PassesCallsToItsLoader()
    {
        TestLoader loader = new("hero");
        LoaderSlot slot = new LoaderSlot<Hero>(loader, new() { Content = AssetContentMode.Stream });

        Assert.Equal((typeof(TestLoader), typeof(Hero)), (slot.LoaderType, slot.AssetType));
        Assert.Equal(new() { Content = AssetContentMode.Stream }, slot.Traits);
        Assert.Equal((0, 0), (loader.KindReads, loader.TraitsReads));

        Result<object> loaded = Load(slot, "sprites/hero.png");
        Assert.Equal("sprites/hero.png", Assert.IsType<Hero>(loaded.Value).Name);
        Assert.Same(loaded.Value, Assert.Single(loader.Loaded));
        Result<object> failed = Load(slot, string.Empty);
        Assert.Equal(new EngineError(ErrorKind.InvalidData, "a hero needs a name", 7), failed.Error);

        slot.Release(loaded.Value, AssetReleaseReason.DeviceLost);
        Assert.Equal([(loader.Loaded[0], AssetReleaseReason.DeviceLost)], loader.Released);
        Assert.Throws<InvalidCastException>(() => slot.Release(new Map(), AssetReleaseReason.Unloaded));
        Assert.Single(loader.Released);
    }

    private static Result<object> Load(LoaderSlot slot, string name)
    {
        AssetLoadContext context = new(
            default, AssetKind.FromCode("hero"), name, [], null, [], new NoDependencies(), TestContext.Current.CancellationToken);
        return slot.Load(in context);
    }

    private sealed record Hero(string Name);

    private sealed record Map;

    /// <summary>A loader that counts the reads of its getters.</summary>
    private sealed class TestLoader(string kind) : IAssetLoader<Hero>
    {
        public int KindReads { get; private set; }

        public int TraitsReads { get; private set; }

        public List<Hero> Loaded { get; } = [];

        public List<(Hero Asset, AssetReleaseReason Reason)> Released { get; } = [];

        public AssetKind Kind
        {
            get
            {
                KindReads++;
                return AssetKind.FromCode(kind);
            }
        }

        public AssetLoaderTraits Traits
        {
            get
            {
                TraitsReads++;
                return default;
            }
        }

        public Result<Hero> Load(in AssetLoadContext context)
        {
            if (context.Name.Length == 0)
            {
                return new EngineError(ErrorKind.InvalidData, "a hero needs a name", 7);
            }

            Hero hero = new(context.Name);
            Loaded.Add(hero);
            return hero;
        }

        public void Release(Hero asset, AssetReleaseReason reason) => Released.Add((asset, reason));
    }

    private sealed class NoDependencies : AssetLoadContext.IDependencyResolver
    {
        public bool TryResolve(AssetId id, [NotNullWhen(true)] out object? asset, out Handle handle) =>
            throw new InvalidOperationException("The loader asked for a dependency.");
    }
}
