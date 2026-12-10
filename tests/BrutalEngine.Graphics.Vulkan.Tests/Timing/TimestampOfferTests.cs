using System.Collections.Generic;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Adapters;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Adapters;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Timing;

/// <summary>
/// Offering <c>TimestampQueries</c> (docs/design/graphics-vulkan.md section 11, "Capability") end to end over the
/// adapter's numbers: the negotiation offers it exactly when the chosen family's <c>timestampValidBits</c> is above 0 and
/// <c>timestampPeriod</c> is positive and finite, the limits report the period only when it is enabled, and the rules
/// reject an adapter that lacks it when it is required. The expected values are written from the note's rule.
/// </summary>
public sealed class TimestampOfferTests
{
    // timestampValidBits, timestampPeriod; then whether the feature is offered and the reported period in nanoseconds.
    public static TheoryData<int, float, bool, double> Cases => new()
    {
        { 64, 1.0f, true, 1.0 },
        { 36, 0.5f, true, 0.5 },
        { 1, 83.25f, true, 83.25 },
        { 64, float.Epsilon, true, float.Epsilon },
        { 64, float.MaxValue, true, float.MaxValue },
        { 0, 1.0f, false, 0 },
        { -1, 1.0f, false, 0 },
        { 64, 0f, false, 0 },
        { 64, -0f, false, 0 },
        { 64, -1.0f, false, 0 },
        { 64, float.NaN, false, 0 },
        { 64, float.PositiveInfinity, false, 0 },
        { 0, 0f, false, 0 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Offer_Cases(int bits, float period, bool offered, double periodNanoseconds)
    {
        // The chosen family (index 7) isn't at position 0, and the other family always has timestamp bits.
        AdapterCandidate candidate = Candidates.Suitable() with
        {
            TimestampPeriod = period,
            QueueFamilies = new[] { Candidates.Family(3, graphics: false, compute: true, present: false, timestampBits: 64), Candidates.Family(7, true, true, true, bits) },
        };
        VkPhysicalDeviceLimits limits = default;
        limits.TimestampPeriod = period;

        FeatureChain.NegotiatedFeatures negotiated = FeatureChain.Negotiate(candidate, 7, GraphicsFeatures.None, GraphicsFeatures.TimestampQueries);
        GraphicsLimits mapped = CapabilityMapping.ToLimits(limits, negotiated.Has(GraphicsFeatures.TimestampQueries));
        List<string> reasons = [];
        AdapterRules.AppendRejections(candidate, new AdapterRules.RulesRequest(GraphicsFeatures.TimestampQueries, HasCompatibleSurface: false), reasons);

        Assert.Equal(offered ? GraphicsFeatures.TimestampQueries : GraphicsFeatures.None, negotiated.Enabled);
        Assert.Equal(periodNanoseconds, mapped.TimestampPeriodNanoseconds);
        Assert.Equal(offered, reasons.Count == 0);
    }
}
