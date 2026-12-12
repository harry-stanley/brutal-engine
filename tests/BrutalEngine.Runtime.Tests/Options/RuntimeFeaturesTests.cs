using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Options;

public sealed class RuntimeFeaturesTests
{
    private const string SwitchName = "BrutalEngine.Runtime.DevelopmentBuild";

    [Fact]
    public void NoSwitch_IsDevelopmentBuild()
    {
        // The test project doesn't import the package's props file, and no test sets the switch, so it is unset here.
        Assert.False(AppContext.TryGetSwitch(SwitchName, out _));

        Assert.True(RuntimeFeatures.IsDevelopmentBuild);
    }

    [Fact]
    public void IsDevelopmentBuild_IsTheDocumentedFeatureSwitch()
    {
        PropertyInfo property = typeof(RuntimeFeatures).GetProperty(nameof(RuntimeFeatures.IsDevelopmentBuild))!;
        FeatureSwitchDefinitionAttribute? attribute = property.GetCustomAttribute<FeatureSwitchDefinitionAttribute>();

        Assert.NotNull(attribute);
        Assert.Equal(SwitchName, attribute.SwitchName);
        Assert.Equal(SwitchName, RuntimeFeatures.DevelopmentBuildSwitch);
        Assert.Null(property.SetMethod);
    }

    [Fact]
    public void IsDevelopmentBuild_RepeatedReads_ReadTheSwitchOnce()
    {
        // Every rendered frame reads the property. Reading the switch takes AppContext's process-wide lock, and a
        // contended entry allocates on the frame thread, so only the first read may reach the switch. The other rows that
        // call IsEnabled are in this class, which xUnit runs one row at a time, so nothing else moves the count.
        _ = RuntimeFeatures.IsDevelopmentBuild;
        int before = RuntimeFeatures.SwitchReads;

        for (int i = 0; i < 1_000; i++)
        {
            Assert.True(RuntimeFeatures.IsDevelopmentBuild);
        }

        Assert.Equal(before, RuntimeFeatures.SwitchReads);
    }

    [Fact]
    public void IsDevelopmentBuild_RepeatedReads_AllocateNothing()
    {
        _ = RuntimeFeatures.IsDevelopmentBuild;
        long before = GC.GetAllocatedBytesForCurrentThread();

        bool all = true;
        for (int i = 0; i < 1_000; i++)
        {
            all &= RuntimeFeatures.IsDevelopmentBuild;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(all);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void IsEnabled_EachCall_CountsOneSwitchRead()
    {
        // The count the read-once row relies on moves with every switch read.
        const string name = "BrutalEngine.Runtime.Tests.Probe.Counted";
        int before = RuntimeFeatures.SwitchReads;

        _ = RuntimeFeatures.IsEnabled(name);
        _ = RuntimeFeatures.IsEnabled(name);

        Assert.Equal(before + 2, RuntimeFeatures.SwitchReads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IsEnabled_SetSwitch_ReturnsItsValue(bool value)
    {
        // A switch name of this row's own, so the process-wide AppContext state it sets can't reach another test.
        string name = value ? "BrutalEngine.Runtime.Tests.Probe.SetTrue" : "BrutalEngine.Runtime.Tests.Probe.SetFalse";
        AppContext.SetSwitch(name, value);

        Assert.Equal(value, RuntimeFeatures.IsEnabled(name));
    }

    [Fact]
    public void IsEnabled_UnsetSwitch_IsTrue()
    {
        const string name = "BrutalEngine.Runtime.Tests.Probe.NeverSet";
        Assert.False(AppContext.TryGetSwitch(name, out _));

        Assert.True(RuntimeFeatures.IsEnabled(name));
    }
}
