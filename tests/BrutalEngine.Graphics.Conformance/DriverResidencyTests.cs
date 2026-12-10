using Xunit;

namespace BrutalEngine.Graphics.Conformance;

/// <summary>The run-long device that keeps the drivers loaded (<see cref="DriverResidency"/>).</summary>
[Trait("Category", "Gpu")]
public sealed class DriverResidencyTests(DriverResidency residency)
{
    [Fact]
    public void Residency_WhereGpuTestsRun_HoldsADevice() => Assert.True(residency.IsHeld, residency.Failure);
}
