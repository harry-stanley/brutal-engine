using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using BrutalEngine.Runtime.Internal;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Config;

/// <summary>
/// The Runtime assembly reads JSON with <c>Utf8JsonReader</c> and no reflection (docs/design/runtime.md section 1, "Config
/// file"), so the player's config file works under NativeAOT: its metadata references no <c>JsonSerializer</c> type, and
/// no DOM reader either.
/// </summary>
public sealed class RuntimeSourceTests
{
    [Fact]
    public void NoReflectionSerializer()
    {
        HashSet<string> referenced = ReferencedTypes();

        // The reader the config file uses: proves the scan sees System.Text.Json references at all.
        Assert.Contains("System.Text.Json.Utf8JsonReader", referenced);
        Assert.DoesNotContain(referenced, name => name.StartsWith("System.Text.Json.JsonSerializer", System.StringComparison.Ordinal));
        Assert.DoesNotContain("System.Text.Json.JsonDocument", referenced);
        Assert.DoesNotContain("System.Text.Json.Nodes.JsonNode", referenced);
    }

    // Every type the Runtime assembly references, by full name, read from its metadata (not loaded through reflection).
    private static HashSet<string> ReferencedTypes()
    {
        using FileStream stream = File.OpenRead(typeof(HostRun).Assembly.Location);
        using PEReader pe = new(stream);
        MetadataReader metadata = pe.GetMetadataReader();
        HashSet<string> names = [];
        foreach (TypeReferenceHandle handle in metadata.TypeReferences)
        {
            TypeReference type = metadata.GetTypeReference(handle);
            _ = names.Add(metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name));
        }

        return names;
    }
}
