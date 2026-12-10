using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Devices;

/// <summary>
/// The Device category (docs/design/graphics.md section 15, and section 2 for the rules): create and dispose, adapter
/// selection in every override form, rejection reasons, capabilities, required and optional features, and the failures of
/// <see cref="GraphicsDevice.Create"/>. Expected adapters come from the backend's own <c>EnumerateAdapters</c> list and
/// the documented ranking, so every row holds on any machine; a row whose outcome depends on what the adapters can do
/// asserts the documented result of either outcome and logs which one it saw.
/// </summary>
[Trait("Category", "Gpu")]
public sealed partial class DeviceTests(ITestOutputHelper output)
{
    private const string NoSuchName = "no adapter is named this";

    [Fact]
    public void EnumerateAdapters_ListsEachAdapterAtItsIndex() => ConformanceFixture.Run(fixture =>
    {
        IReadOnlyList<GraphicsAdapterInfo> adapters = fixture.EnumerateAdapters(fixture.Options);

        Assert.NotEmpty(adapters);
        for (int i = 0; i < adapters.Count; i++)
        {
            GraphicsAdapterInfo adapter = adapters[i];
            output.WriteLine($"Adapter {adapter.Index}: {adapter.Name}, {adapter.Type}, {adapter.Driver}, {adapter.ApiVersion}; rejected for: {string.Join("; ", adapter.RejectionReasons)}");
            Assert.Equal(i, adapter.Index);
            Assert.False(string.IsNullOrWhiteSpace(adapter.Name));
            Assert.False(string.IsNullOrWhiteSpace(adapter.Driver));
            Assert.False(string.IsNullOrWhiteSpace(adapter.ApiVersion));
        }

        Assert.Contains(adapters, static adapter => adapter.RejectionReasons.Count == 0);
    });

    [Fact]
    public void EnumerateAdapters_IgnoresTheAdapterSelection() => ConformanceFixture.Run(fixture =>
    {
        IReadOnlyList<GraphicsAdapterInfo> auto = fixture.EnumerateAdapters(fixture.Options);
        IReadOnlyList<GraphicsAdapterInfo> named = fixture.EnumerateAdapters(fixture.Options with { Adapter = AdapterSelection.ByName(NoSuchName) });

        Assert.Equal(Describe(auto), Describe(named));
    });

    [Fact]
    public void Create_Default_UsesTheListedAdapter() => ConformanceFixture.Run(fixture =>
    {
        IReadOnlyList<GraphicsAdapterInfo> adapters = fixture.EnumerateAdapters(fixture.Options);

        GraphicsAdapterInfo adapter = fixture.Device.Adapter;

        GraphicsAdapterInfo listed = adapters[adapter.Index];
        Assert.Equal(Describe([listed]), Describe([adapter]));
        Assert.Empty(adapter.RejectionReasons);
    });

    [Fact]
    public void Dispose_Twice_KeepsAdapterAndCapabilitiesReadable() => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.CreateDevice(fixture.Options).Value;
        GraphicsAdapterInfo adapter = device.Adapter;
        GraphicsCapabilities capabilities = device.Capabilities;

        device.Dispose();
        device.Dispose();

        Assert.Same(adapter, device.Adapter);
        Assert.Same(capabilities, device.Capabilities);
        _ = Assert.Throws<ObjectDisposedException>(() => device.Statistics);
    });

    [Fact]
    public void CreateAndDispose_InTurn_LeavesNothingBehind() => ConformanceFixture.Run(fixture =>
    {
        for (int i = 0; i < 3; i++)
        {
            fixture.Close(fixture.CreateDevice(fixture.Options).Value);
        }
    });

    [Fact]
    public void Create_TwoDevicesAtOnce_AreIndependent() => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice first = fixture.CreateDevice(fixture.Options).Value;
        GraphicsDevice second = fixture.CreateDevice(fixture.Options).Value;
        BufferHandle buffer = second.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsage.CopyDestination, DebugName = "second's buffer" }).Value;

        fixture.Close(first);

        Assert.Equal(1, second.Statistics.LiveObjects);
        second.Destroy(buffer);
    });

    [Fact]
    public void Create_Auto_ChoosesTheMostPreferredSuitableAdapter() => ConformanceFixture.Run(fixture =>
    {
        IReadOnlyList<GraphicsAdapterInfo> adapters = fixture.EnumerateAdapters(fixture.Options);

        Assert.Equal(Preferred(adapters, static _ => true), fixture.Device.Adapter.Index);
    });

    [Fact]
    public void Create_ByIndex_UsesThatAdapter() => ConformanceFixture.Run(fixture =>
    {
        int created = 0;
        foreach (GraphicsAdapterInfo adapter in fixture.EnumerateAdapters(fixture.Options))
        {
            if (adapter.RejectionReasons.Count != 0)
            {
                continue;
            }

            GraphicsDevice device = fixture.CreateDevice(fixture.Options with { Adapter = AdapterSelection.ByIndex(adapter.Index) }).Value;
            Assert.Equal(adapter.Index, device.Adapter.Index);
            Assert.Equal(adapter.Name, device.Adapter.Name);
            fixture.Close(device);
            created++;
        }

        Assert.NotEqual(0, created);
    });

    [Fact]
    public void Create_ByIndexPastTheLastAdapter_FailsNamingTheOverride() => ConformanceFixture.Run(fixture =>
    {
        IReadOnlyList<GraphicsAdapterInfo> adapters = fixture.EnumerateAdapters(fixture.Options);
        var selection = AdapterSelection.ByIndex(adapters.Count);

        Result<GraphicsDevice> created = fixture.CreateDevice(fixture.Options with { Adapter = selection });

        AssertUnsupported(created, adapters, $"'{selection}'");
    });

    [Fact]
    public void Create_ByName_UsesTheMostPreferredAdapterContainingIt() => ConformanceFixture.Run(fixture =>
    {
        IReadOnlyList<GraphicsAdapterInfo> adapters = fixture.EnumerateAdapters(fixture.Options);
        foreach (GraphicsAdapterInfo adapter in adapters)
        {
            if (adapter.RejectionReasons.Count != 0)
            {
                continue;
            }

            // Upper case: names match ordinally, ignoring case.
            string name = adapter.Name.ToUpperInvariant();
            GraphicsDevice device = fixture.CreateDevice(fixture.Options with { Adapter = AdapterSelection.ByName(name) }).Value;
            Assert.Equal(Preferred(adapters, candidate => candidate.Name.Contains(name, StringComparison.OrdinalIgnoreCase)), device.Adapter.Index);
            fixture.Close(device);
        }
    });

    [Fact]
    public void Create_ByNameMatchingNoAdapter_FailsNamingTheOverride() => ConformanceFixture.Run(fixture =>
    {
        IReadOnlyList<GraphicsAdapterInfo> adapters = fixture.EnumerateAdapters(fixture.Options);
        var selection = AdapterSelection.ByName(NoSuchName);

        Result<GraphicsDevice> created = fixture.CreateDevice(fixture.Options with { Adapter = selection });

        AssertUnsupported(created, adapters, $"'{selection}'");
    });

    [Theory]
    [InlineData(AdapterType.Other)]
    [InlineData(AdapterType.Discrete)]
    [InlineData(AdapterType.Integrated)]
    [InlineData(AdapterType.Virtual)]
    [InlineData(AdapterType.Cpu)]
    public void Create_ByType_UsesThatTypeOrFailsNamingTheOverride(AdapterType type) => ConformanceFixture.Run(fixture =>
    {
        IReadOnlyList<GraphicsAdapterInfo> adapters = fixture.EnumerateAdapters(fixture.Options);
        var selection = AdapterSelection.ByType(type);
        int expected = Preferred(adapters, candidate => candidate.Type == type);

        Result<GraphicsDevice> created = fixture.CreateDevice(fixture.Options with { Adapter = selection });

        output.WriteLine(expected < 0 ? $"No suitable {type} adapter: the unsupported path." : $"Suitable {type} adapter {expected}.");
        if (expected < 0)
        {
            AssertUnsupported(created, adapters, $"'{selection}'");
        }
        else
        {
            Assert.Equal(expected, created.Value.Adapter.Index);
            Assert.Equal(type, created.Value.Adapter.Type);
        }
    });

    // The index of the adapter GraphicsDevice.Create chooses among the suitable ones that match: by type, discrete first,
    // ties to the lowest index (docs/design/graphics.md section 2, "Adapter selection"); -1 when none matches.
    private static int Preferred(IReadOnlyList<GraphicsAdapterInfo> adapters, Func<GraphicsAdapterInfo, bool> matches)
    {
        int best = -1;
        foreach (GraphicsAdapterInfo adapter in adapters)
        {
            if (adapter.RejectionReasons.Count == 0 && matches(adapter) && (best < 0 || Rank(adapter.Type) > Rank(adapters[best].Type)))
            {
                best = adapter.Index;
            }
        }

        return best;
    }

    private static int Rank(AdapterType type) => type switch
    {
        AdapterType.Discrete => 4,
        AdapterType.Integrated => 3,
        AdapterType.Virtual => 2,
        AdapterType.Cpu => 1,
        _ => 0,
    };

    // A failure with Unsupported whose message names every adapter and lists every rejection reason, plus the extra text.
    private static void AssertUnsupported(Result<GraphicsDevice> created, IReadOnlyList<GraphicsAdapterInfo> adapters, params string[] contains)
    {
        Assert.True(created.IsFailure, "Create succeeded where it must fail.");
        Assert.Equal(ErrorKind.Unsupported, created.Error.Kind);
        string message = created.Error.Message;
        foreach (GraphicsAdapterInfo adapter in adapters)
        {
            Assert.Contains(adapter.Name, message, StringComparison.Ordinal);
            foreach (string reason in adapter.RejectionReasons)
            {
                Assert.Contains(reason, message, StringComparison.Ordinal);
            }
        }

        foreach (string text in contains)
        {
            Assert.Contains(text, message, StringComparison.Ordinal);
        }
    }

    private static List<string> Describe(IReadOnlyList<GraphicsAdapterInfo> adapters)
    {
        var lines = new List<string>(adapters.Count);
        foreach (GraphicsAdapterInfo adapter in adapters)
        {
            lines.Add($"{adapter.Index}|{adapter.Name}|{adapter.Type}|{adapter.Driver}|{adapter.ApiVersion}|{string.Join(";", adapter.RejectionReasons)}");
        }

        return lines;
    }
}
