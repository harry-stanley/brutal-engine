using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BrutalEngine.Assets;
using BrutalEngine.Importers.Meta;
using Xunit;

namespace BrutalEngine.Importers.Tests.Meta;

/// <summary>The records are immutable: no property can be set after creation (AC6).</summary>
public sealed class AssetMetaShapeTests
{
    [Theory]
    [InlineData(typeof(AssetMeta))]
    [InlineData(typeof(AssetMetaEntry))]
    public void Record_EveryPropertySetter_IsInitOnly(Type type)
    {
        PropertyInfo[] properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        string[] mutable =
        [
            .. properties
                .Where(p => p.SetMethod is not null && !IsInitOnly(p.SetMethod))
                .Select(p => p.Name),
        ];

        // Guards against an empty property list making the check pass vacuously.
        Assert.True(properties.Length >= 3, $"{type.Name} has {properties.Length} properties.");
        Assert.Empty(mutable);
    }

    [Fact]
    public void AssetMeta_InstanceFields_AreReadOnly()
    {
        FieldInfo[] fields = typeof(AssetMeta).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        Assert.NotEmpty(fields);
        Assert.All(fields, f => Assert.True(f.IsInitOnly, f.Name));
    }

    [Fact]
    public void AssetMetaEntry_IsReadOnlyStruct()
    {
        Assert.True(typeof(AssetMetaEntry).IsValueType);
        Assert.NotNull(typeof(AssetMetaEntry).GetCustomAttribute<IsReadOnlyAttribute>());
    }

    [Fact]
    public void AssetMetaEntry_Constructor_KeepsEveryValue()
    {
        var id = AssetId.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");

        AssetMetaEntry entry = new("page-0", id, AssetKind.Texture);

        Assert.Equal("page-0", entry.Name);
        Assert.Equal(id, entry.Id);
        Assert.Equal(AssetKind.Texture, entry.Kind);
    }

    private static bool IsInitOnly(MethodInfo setter) =>
        setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit));
}
