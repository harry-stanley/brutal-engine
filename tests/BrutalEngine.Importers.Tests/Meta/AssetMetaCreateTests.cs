using System;
using System.Collections.Generic;
using System.Text;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Importers.Tests.Meta;

/// <summary>New sidecars from an importer's declaration (docs/design/asset-pipeline.md, section 1, "What is written").</summary>
public sealed class AssetMetaCreateTests
{
    private static ImporterInfo Importer => new()
    {
        Id = "tiled-map",
        Version = 7,
        SettingsVersion = 3,
        Extensions = [".tmj"],
        MainKind = AssetKind.FromCode("TMAP"),
        CreatesMetaAutomatically = false,
    };

    [Fact]
    public void CreateNew_WritesTheCanonicalSidecar()
    {
        var meta = AssetMeta.CreateNew(Importer);
        AssetMetaEntry entry = Assert.Single(meta.Assets);
        string expected = $$"""
            {
              "version": 1,
              "importer": "tiled-map",
              "settingsVersion": 3,
              "settings": {},
              "assets": [
                {
                  "name": "",
                  "id": "{{entry.Id}}",
                  "kind": "TMAP"
                }
              ]
            }

            """;

        Assert.False(entry.Id.IsNone);
        Assert.Equal(expected, Encoding.UTF8.GetString(meta.ToJson()));

        // The records compare settings and assets by reference, so the contents are compared one by one.
        Result<AssetMeta> read = AssetMeta.Read(meta.ToJson(), VfsPath.Parse("res://one.tmj.meta"));
        Assert.Equal((meta.Importer, meta.SettingsVersion, meta.Compression), (read.Value.Importer, read.Value.SettingsVersion, read.Value.Compression));
        Assert.Equal(meta.Settings.Span, read.Value.Settings.Span);
        Assert.Equal(meta.Assets, read.Value.Assets);

        // The list can't be written through a cast.
        Assert.Throws<NotSupportedException>(() => ((IList<AssetMetaEntry>)meta.Assets)[0] = default);
        Assert.Equal(entry, meta.Assets[0]);
    }

    [Fact]
    public void CreateNew_TwoCalls_NewIds()
    {
        ImporterInfo importer = Importer;

        Assert.NotEqual(AssetMeta.CreateNew(importer).Assets[0].Id, AssetMeta.CreateNew(importer).Assets[0].Id);
    }

    [Fact]
    public void CreateNew_InvalidInfo_Throws()
    {
        ArgumentException broken = Assert.Throws<ArgumentException>("importer", () => AssetMeta.CreateNew(Importer with { SettingsVersion = 0 }));

        Assert.Equal("SettingsVersion must be at least 1, but it is 0 (Parameter 'importer')", broken.Message);
        Assert.Throws<ArgumentNullException>("importer", () => AssetMeta.CreateNew(null!));
    }
}
