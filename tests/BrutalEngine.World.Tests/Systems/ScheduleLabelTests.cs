using System;
using Xunit;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>Schedule labels and system options (docs/design/world.md, section 7): names, equality and defaults.</summary>
public sealed class ScheduleLabelTests
{
    [Fact]
    public void Defaults_HaveTheDocumentedNames()
    {
        Assert.Equal("FixedUpdate", ScheduleLabel.FixedUpdate.Name);
        Assert.Equal("Update", ScheduleLabel.Update.Name);
        Assert.Equal("PostUpdate", ScheduleLabel.PostUpdate.Name);
    }

    [Fact]
    public void Equality_ComparesNamesOrdinally()
    {
        Assert.Equal(ScheduleLabel.Update, new ScheduleLabel("Update"));
        Assert.NotEqual(ScheduleLabel.Update, new ScheduleLabel("update"));
        Assert.NotEqual(ScheduleLabel.Update, ScheduleLabel.PostUpdate);
    }

    [Fact]
    public void Constructor_NullName_Throws()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => new ScheduleLabel(null!));

        Assert.Equal("Name", exception.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t\n")]
    public void Constructor_EmptyOrWhiteSpaceName_Throws(string name)
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() => new ScheduleLabel(name));

        Assert.Equal("Name", exception.ParamName);
    }

    [Theory]
    [InlineData("Physics")]
    [InlineData(" x ")]
    public void Constructor_Name_IsKept(string name) => Assert.Equal(name, new ScheduleLabel(name).Name);

    [Fact]
    public void Default_HasNoName() => Assert.Null(default(ScheduleLabel).Name);

    [Fact]
    public void SystemOptions_ConstraintsDefaultToEmpty()
    {
        SystemOptions options = new() { Name = "Move" };

        Assert.Equal("Move", options.Name);
        Assert.Empty(options.After);
        Assert.Empty(options.Before);
    }
}
