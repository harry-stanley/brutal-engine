using System;
using System.IO;
using System.Text.Json;
using Xunit;

namespace SpriteStress.Tests;

/// <summary>
/// Pins the runtime configuration the sample's build writes (samples/Directory.Build.props): tiered compilation is off,
/// so a JIT run keeps the framework's precompiled (ReadyToRun) code, CoreLib's included, without recompiling it, and
/// compiles the engine's and the sample's code fully optimised at its first call. The runtime then does no compilation
/// or cache growth on the frame thread during steady frames (docs/05-testing-strategy.md, "Allocation tests").
/// </summary>
public sealed class RuntimeConfigTests
{
    [Fact]
    public void BuiltRuntimeConfig_TieredCompilation_IsDisabled()
    {
        // The project reference copies the sample's runtimeconfig.json next to the test assembly.
        string path = Path.Combine(AppContext.BaseDirectory, "SpriteStress.runtimeconfig.json");
        using var config = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement properties = config.RootElement.GetProperty("runtimeOptions"u8).GetProperty("configProperties"u8);

        Assert.True(properties.TryGetProperty("System.Runtime.TieredCompilation"u8, out JsonElement tiered), "The sample's runtime config doesn't set System.Runtime.TieredCompilation.");
        Assert.Equal(JsonValueKind.False, tiered.ValueKind);
    }
}
