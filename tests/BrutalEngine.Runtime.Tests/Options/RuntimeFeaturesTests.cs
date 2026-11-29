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
