using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using BrutalEngine.Assets;
using BrutalEngine.Importers.Meta;
using Xunit;

namespace BrutalEngine.Importers.Tests.Meta;

/// <summary>The JSON plumbing behind <see cref="AssetMeta.Read(System.ReadOnlySpan{byte}, BrutalEngine.Platform.Vfs.VfsPath)"/>: no reflection-based serialisation (AC6), and the converters.</summary>
public sealed class MetaJsonTests
{
    [Fact]
    public void Read_UsesSourceGeneratedContextOnly()
    {
        // Every JsonSerializer method the library's IL calls takes source-generated metadata (a JsonTypeInfo or a
        // JsonSerializerContext). The overloads that take only JsonSerializerOptions resolve types by reflection.
        using FileStream stream = File.OpenRead(typeof(AssetMeta).Assembly.Location);
        using PEReader pe = new(stream);
        MetadataReader metadata = pe.GetMetadataReader();
        SignatureNames names = new(metadata);
        List<string> calls = [];
        List<string> typeNames = [];

        foreach (TypeReferenceHandle handle in metadata.TypeReferences)
        {
            typeNames.Add(names.GetTypeFromReference(metadata, handle, 0));
        }

        foreach (MemberReferenceHandle handle in metadata.MemberReferences)
        {
            MemberReference member = metadata.GetMemberReference(handle);
            if (member.Parent.Kind == HandleKind.TypeReference
                && names.GetTypeFromReference(metadata, (TypeReferenceHandle)member.Parent, 0) == "System.Text.Json.JsonSerializer")
            {
                MethodSignature<string> signature = member.DecodeMethodSignature(names, null);
                calls.Add($"{metadata.GetString(member.Name)}({string.Join(", ", signature.ParameterTypes)})");
            }
        }

        // Guards against the scan finding nothing and passing vacuously.
        Assert.NotEmpty(calls);
        Assert.All(calls, call => Assert.True(call.Contains("JsonTypeInfo", System.StringComparison.Ordinal)
            || call.Contains("JsonSerializerContext", System.StringComparison.Ordinal), call));
        Assert.DoesNotContain("System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver", typeNames);
    }

    [Fact]
    public void AssetIdConverter_Write_WritesTheLowerCaseTextForm()
    {
        var id = AssetId.Parse("7C9E6679-7425-40DE-944B-E07FC1F90AE7");

        string json = Write(writer => new AssetIdJsonConverter().Write(writer, id, JsonSerializerOptions.Default));

        Assert.Equal("\"7c9e6679-7425-40de-944b-e07fc1f90ae7\"", json);
    }

    [Fact]
    public void AssetKindConverter_Write_WritesTheCode()
    {
        string json = Write(writer => new AssetKindJsonConverter().Write(writer, AssetKind.FromCode("ab12"), JsonSerializerOptions.Default));

        Assert.Equal("\"ab12\"", json);
    }

    [Theory]
    [InlineData("\"7C9E6679-7425-40DE-944B-E07FC1F90AE7\"", true)]
    [InlineData("\"nope\"", false)]
    [InlineData("5", false)]
    public void AssetIdConverter_Read_AcceptsWhatTryParseAccepts(string json, bool accepted)
    {
        // AssetMeta.Read checks ids before deserialising, so the refusal is defence in depth: pinned here directly.
        Utf8JsonReader reader = new(Encoding.UTF8.GetBytes(json));
        _ = reader.Read();
        try
        {
            AssetId id = new AssetIdJsonConverter().Read(ref reader, typeof(AssetId), JsonSerializerOptions.Default);
            Assert.True(accepted, "The converter accepted the value.");
            Assert.Equal(AssetId.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7"), id);
        }
        catch (JsonException exception)
        {
            Assert.False(accepted, exception.Message);
            Assert.StartsWith("is not an asset id", exception.Message, System.StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("\"ab12\"", true)]
    [InlineData("\"TXT\"", false)]
    [InlineData("1", false)]
    public void AssetKindConverter_Read_AcceptsWhatTryFromCodeAccepts(string json, bool accepted)
    {
        Utf8JsonReader reader = new(Encoding.UTF8.GetBytes(json));
        _ = reader.Read();
        try
        {
            AssetKind kind = new AssetKindJsonConverter().Read(ref reader, typeof(AssetKind), JsonSerializerOptions.Default);
            Assert.True(accepted, "The converter accepted the value.");
            Assert.Equal(AssetKind.FromCode("ab12"), kind);
        }
        catch (JsonException exception)
        {
            Assert.False(accepted, exception.Message);
            Assert.StartsWith("is not an asset kind", exception.Message, System.StringComparison.Ordinal);
        }
    }

    private static string Write(System.Action<Utf8JsonWriter> write)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Decodes signature types to their full names, enough to recognise the JSON types.</summary>
    private sealed class SignatureNames(MetadataReader metadata) : ISignatureTypeProvider<string, object?>
    {
        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[*]";

        public string GetByReferenceType(string elementType) => elementType + "&";

        public string GetFunctionPointerType(MethodSignature<string> signature) => "method*";

        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) =>
            $"{genericType}<{string.Join(", ", typeArguments)}>";

        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;

        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;

        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;

        public string GetPinnedType(string elementType) => elementType;

        public string GetPointerType(string elementType) => elementType + "*";

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            TypeDefinition definition = metadata.GetTypeDefinition(handle);
            return $"{metadata.GetString(definition.Namespace)}.{metadata.GetString(definition.Name)}";
        }

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            TypeReference reference = metadata.GetTypeReference(handle);
            string name = metadata.GetString(reference.Name);
            return reference.ResolutionScope.Kind == HandleKind.TypeReference
                ? $"{GetTypeFromReference(reader, (TypeReferenceHandle)reference.ResolutionScope, rawTypeKind)}+{name}"
                : $"{metadata.GetString(reference.Namespace)}.{name}";
        }

        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            metadata.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    }
}
