using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Devices;

/// <summary>Capabilities, required and optional features, and the rejection reasons a required feature adds.</summary>
public sealed partial class DeviceTests
{
    /// <summary>Gets every feature flag, each on its own; a flag added later joins the rows by itself.</summary>
    public static TheoryData<GraphicsFeatures> EachFeature
    {
        get
        {
            var features = new TheoryData<GraphicsFeatures>();
            foreach (GraphicsFeatures feature in Enum.GetValues<GraphicsFeatures>())
            {
                if (feature != GraphicsFeatures.None)
                {
                    features.Add(feature);
                }
            }

            return features;
        }
    }

    [Theory]
    [MemberData(nameof(EachFeature))]
    public void Create_RequiringAFeature_EnablesItOrFailsWithEveryRejectionReason(GraphicsFeatures feature) => ConformanceFixture.Run(fixture =>
    {
        GraphicsDeviceOptions options = fixture.Options with { RequiredFeatures = feature };
        IReadOnlyList<GraphicsAdapterInfo> plain = fixture.EnumerateAdapters(fixture.Options);
        IReadOnlyList<GraphicsAdapterInfo> adapters = fixture.EnumerateAdapters(options);
        Assert.Equal(plain.Count, adapters.Count);
        for (int i = 0; i < adapters.Count; i++)
        {
            // A requirement only adds reasons.
            Assert.Superset(new HashSet<string>(plain[i].RejectionReasons), new HashSet<string>(adapters[i].RejectionReasons));
        }

        int expected = Preferred(adapters, static _ => true);

        Result<GraphicsDevice> created = fixture.CreateDevice(options);

        output.WriteLine(expected < 0 ? $"No adapter has {feature}: the unsupported path." : $"Adapter {expected} has {feature}.");
        if (expected < 0)
        {
            AssertUnsupported(created, adapters);
        }
        else
        {
            Assert.Equal(expected, created.Value.Adapter.Index);
            Assert.Equal(feature, created.Value.Capabilities.Features & feature);
        }

        AssertRejectionsLogged(fixture, adapters);
    });

    [Theory]
    [MemberData(nameof(EachFeature))]
    public void Create_ByIndexOfAnAdapterAFeatureRejects_FailsNamingTheOverride(GraphicsFeatures feature) => ConformanceFixture.Run(fixture =>
    {
        GraphicsDeviceOptions options = fixture.Options with { RequiredFeatures = feature };
        IReadOnlyList<GraphicsAdapterInfo> adapters = fixture.EnumerateAdapters(options);
        foreach (GraphicsAdapterInfo adapter in adapters)
        {
            var selection = AdapterSelection.ByIndex(adapter.Index);
            Result<GraphicsDevice> created = fixture.CreateDevice(options with { Adapter = selection });
            output.WriteLine($"Adapter {adapter.Index} with {feature}: {(adapter.RejectionReasons.Count == 0 ? "suitable" : "rejected")}.");
            if (adapter.RejectionReasons.Count == 0)
            {
                fixture.Close(created.Value);
            }
            else
            {
                AssertUnsupported(created, adapters, $"'{selection}'");
            }
        }
    });

    [Fact]
    public void Create_EveryFeatureOptional_EnablesExactlyTheOnesTheAdapterHas() => ConformanceFixture.Run(fixture =>
    {
        GraphicsFeatures all = GraphicsFeatures.None;
        foreach (GraphicsFeatures feature in Enum.GetValues<GraphicsFeatures>())
        {
            all |= feature;
        }

        GraphicsDevice device = fixture.CreateDevice(fixture.Options with { OptionalFeatures = all }).Value;

        GraphicsFeatures enabled = device.Capabilities.Features;
        output.WriteLine($"Adapter {device.Adapter.Index} enables {enabled}.");
        foreach (GraphicsFeatures feature in Enum.GetValues<GraphicsFeatures>())
        {
            if (feature != GraphicsFeatures.None)
            {
                // "Has it" is what the rules say when the feature is required: the adapter isn't rejected.
                bool has = fixture.EnumerateAdapters(fixture.Options with { RequiredFeatures = feature })[device.Adapter.Index].RejectionReasons.Count == 0;
                Assert.True(has == ((enabled & feature) != 0), $"{feature}: the adapter has it: {has}; enabled: {enabled}.");
            }
        }
    });

    [Fact]
    public void Create_NoFeatures_EnablesNone() => ConformanceFixture.Run(fixture =>
    {
        GraphicsCapabilities capabilities = fixture.Device.Capabilities;

        Assert.Equal(GraphicsFeatures.None, capabilities.Features);
        Assert.Equal(0d, capabilities.Limits.TimestampPeriodNanoseconds);
    });

    [Fact]
    public void Capabilities_Limits_AreUsable() => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.CreateDevice(fixture.Options with { OptionalFeatures = GraphicsFeatures.TimestampQueries }).Value;

        GraphicsCapabilities capabilities = device.Capabilities;

        GraphicsLimits limits = capabilities.Limits;
        output.WriteLine($"{capabilities.Features}; {limits}");
        Assert.True(limits.MaxTextureDimension2D > 0 && limits.MaxTextureArrayLayers > 0 && limits.MaxBindGroups > 0 && limits.MaxPushConstantBytes > 0 && limits.MaxColorTargets > 0, limits.ToString());
        Assert.True(limits.MinUniformBufferOffsetAlignment > 0 && limits.MinStorageBufferOffsetAlignment > 0, limits.ToString());
        Assert.Equal(SampleCounts.X1, limits.ColorSampleCounts & SampleCounts.X1);
        bool timestamps = (capabilities.Features & GraphicsFeatures.TimestampQueries) != 0;
        Assert.True(timestamps ? double.IsFinite(limits.TimestampPeriodNanoseconds) && limits.TimestampPeriodNanoseconds > 0 : limits.TimestampPeriodNanoseconds == 0, limits.ToString());
    });

    [Fact]
    public void Capabilities_OfTwoDevicesOnOneAdapter_AreEqual() => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice first = fixture.Device;
        GraphicsDevice second = fixture.CreateDevice(fixture.Options with { Adapter = AdapterSelection.ByIndex(first.Adapter.Index) }).Value;

        Assert.Equal(first.Capabilities.Features, second.Capabilities.Features);
        Assert.Equal(first.Capabilities.Limits, second.Capabilities.Limits);
    });

    // Create logs each rejected adapter at Information under "Graphics" with its reasons, whether or not it succeeds.
    private static void AssertRejectionsLogged(ConformanceFixture fixture, IReadOnlyList<GraphicsAdapterInfo> adapters)
    {
        List<(LogLevel Level, string Category, string Message)> records = fixture.LogRecords();
        foreach (GraphicsAdapterInfo adapter in adapters)
        {
            if (adapter.RejectionReasons.Count != 0)
            {
                Assert.Contains(records, record => record.Level == LogLevel.Information && record.Category == "Graphics"
                    && record.Message.Contains($"'{adapter.Name}'", StringComparison.Ordinal)
                    && adapter.RejectionReasons.All(reason => record.Message.Contains(reason, StringComparison.Ordinal)));
            }
        }
    }
}
