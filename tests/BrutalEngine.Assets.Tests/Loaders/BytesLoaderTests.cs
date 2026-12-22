using System;
using System.Diagnostics.CodeAnalysis;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Assets.Tests.Loaders;

/// <summary>The engine's loader for raw bytes (docs/design/assets.md section 4).</summary>
public sealed class BytesLoaderTests
{
    [Fact]
    public void KindAndTraits()
    {
        BytesLoader loader = new();

        Assert.Equal("BLOB", loader.Kind.ToString());
        Assert.Equal(default, loader.Traits);
    }

    [Fact]
    public void Load_CopiesTheBytes()
    {
        BytesLoader loader = new();
        byte[] buffer = [3, 1, 2];

        BytesAsset asset = Load(loader, buffer);
        Assert.Equal([3, 1, 2], asset.Data.ToArray());

        // The buffer is the database's, which may write to it again.
        buffer.AsSpan().Fill(9);
        BytesAsset next = Load(loader, buffer);

        Assert.Equal([3, 1, 2], asset.Data.ToArray());
        Assert.Equal([9, 9, 9], next.Data.ToArray());
    }

    [Fact]
    public void Load_Empty()
    {
        Assert.True(Load(new BytesLoader(), []).Data.IsEmpty);
    }

    [Fact]
    public void Release_LeavesTheBytes()
    {
        BytesLoader loader = new();
        BytesAsset asset = Load(loader, [3, 1, 2]);

        foreach (AssetReleaseReason reason in Enum.GetValues<AssetReleaseReason>())
        {
            loader.Release(asset, reason);
        }

        Assert.Equal([3, 1, 2], asset.Data.ToArray());
    }

    private static BytesAsset Load(BytesLoader loader, byte[] data)
    {
        AssetLoadContext context = new(
            default, loader.Kind, "data/level.bin", data, null, [], new NoDependencies(), TestContext.Current.CancellationToken);
        return loader.Load(in context).Value;
    }

    private sealed class NoDependencies : AssetLoadContext.IDependencyResolver
    {
        public bool TryResolve(AssetId id, [NotNullWhen(true)] out object? asset, out Handle handle) =>
            throw new InvalidOperationException("The loader asked for a dependency.");
    }
}
