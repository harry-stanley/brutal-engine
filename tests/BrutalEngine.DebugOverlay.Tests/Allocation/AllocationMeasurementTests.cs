using System;
using System.Runtime;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Allocation;

/// <summary>
/// Checks that this test host runs with background garbage collection off, so the zero-allocation tests can't fail
/// because of a background collection that tests running in parallel cause (docs/05-testing-strategy.md, "Allocation
/// tests"). Each test project runs in its own host, with its own GC settings.
/// </summary>
public sealed class AllocationMeasurementTests
{
    [Fact]
    public void BackgroundGc_IsOff()
    {
        // Two checks: the configuration switch the project's ConcurrentGarbageCollection property writes to the runtime
        // config, so dropping the property fails here even if something else (DOTNET_gcConcurrent=0) turns background
        // collection off; and the collector's effective mode, Interactive with background collection on and Batch with
        // it off, so anything that turns it back on (DOTNET_gcConcurrent=1) fails here too.
        Assert.Equal("false", AppContext.GetData("System.GC.Concurrent") as string, ignoreCase: true);
        Assert.Equal(GCLatencyMode.Batch, GCSettings.LatencyMode);
    }
}
