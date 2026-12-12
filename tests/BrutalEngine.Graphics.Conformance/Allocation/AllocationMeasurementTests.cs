using System;
using System.Runtime;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Allocation;

/// <summary>
/// Checks that this test host measures allocations exactly, so the Allocation category can't fail because of background
/// collections that other tests cause (docs/05-testing-strategy.md, "Allocation tests"). No <c>Gpu</c> trait: it needs no
/// driver, so the build-and-test job runs it too.
/// </summary>
public sealed class AllocationMeasurementTests
{
    [Fact]
    public void TestHost_BackgroundGarbageCollection_IsDisabled()
    {
        // The switch the project's ConcurrentGarbageCollection property writes, and the collector's effective mode
        // (Interactive with background collection on, Batch with it off), as BrutalEngine.Core.Tests checks.
        Assert.Equal("false", AppContext.GetData("System.GC.Concurrent") as string, ignoreCase: true);
        Assert.Equal(GCLatencyMode.Batch, GCSettings.LatencyMode);
    }
}
