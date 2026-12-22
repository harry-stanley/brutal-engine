using System;
using System.Linq;
using BrutalEngine.Importers.Meta;
using Xunit;

namespace BrutalEngine.Importers.Tests.Meta;

/// <summary>Writing sidecars (docs/design/asset-pipeline.md section 1): the compression values a sidecar can hold.</summary>
public sealed class AssetMetaWriteTests
{
    [Fact]
    public void AssetCompression_Values()
    {
        Assert.Equal(
            [("Auto", 0), ("None", 1), ("Deflate", 2), ("Brotli", 3)],
            Enum.GetValues<AssetCompression>().Select(value => (value.ToString(), (int)value)));
    }
}
