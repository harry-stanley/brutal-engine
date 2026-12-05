using System;
using System.Collections.Generic;
using BrutalEngine.Runtime.Internal;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Modules;

public sealed class ModuleOrderTests
{
    // Each row: modules in registration order (ModuleSpec), then the expected start order by name. The registration
    // order deliberately disagrees with the names' order, so ordering ties by name fails these rows.
    [Theory]
    [InlineData("", "")]
    [InlineData("a", "a")]
    [InlineData("b a", "b a")]
    [InlineData("c b a", "c b a")]
    [InlineData("a A", "a A")]                                  // names differ only by case: two modules
    [InlineData("a:b b", "b a")]
    [InlineData("a:b,b b", "b a")]                              // a dependency named twice
    [InlineData("d:a c b a", "c b a d")]
    [InlineData("z:y y x", "y z x")]                            // z becomes ready before x and was registered first
    [InlineData("app:render,audio render:core audio:core core", "core render audio app")]
    [InlineData("e:d d:c c:b b:a a", "a b c d e")]
    public void Dependencies_TiesInRegistrationOrder(string spec, string expected)
    {
        ModuleInfo[] modules = ModuleSpec.Parse(spec);

        int[] order = ModuleOrder.Sort(modules);

        Assert.Equal(expected, ModuleSpec.Names(modules, order));
    }

    // Each row: modules, the exception type, and the fragments its message must contain ('|'-separated). Duplicates are
    // found first, then unknown and self dependencies in registration order, then cycles; a cycle is listed in
    // dependency order from where the walk from the first unplaced module enters it.
    [Theory]
    [InlineData("a:missing", typeof(InvalidOperationException), "'a'|'missing'|isn't registered")]
    [InlineData("a b:a,gone", typeof(InvalidOperationException), "'b'|'gone'|isn't registered")]
    [InlineData("a:b b:a c:missing", typeof(InvalidOperationException), "'c'|'missing'")]
    [InlineData("a:a", typeof(InvalidOperationException), "'a' depends on itself")]
    [InlineData("b a:b,a", typeof(InvalidOperationException), "'a' depends on itself")]
    [InlineData("a:b b:a", typeof(InvalidOperationException), "cycle|a -> b -> a.")]
    [InlineData("a:b b:c c:a", typeof(InvalidOperationException), "cycle|a -> b -> c -> a.")]
    [InlineData("x c:b a:c b:a", typeof(InvalidOperationException), "cycle|: c -> b -> a -> c.")]
    [InlineData("d:a a:b b:a", typeof(InvalidOperationException), "cycle|: a -> b -> a.")]
    [InlineData("a:b b:a c:d d:c", typeof(InvalidOperationException), "cycle|: a -> b -> a.")]   // two disjoint cycles:
    [InlineData("c:d d:c a:b b:a", typeof(InvalidOperationException), "cycle|: c -> d -> c.")]   // the first registered
    [InlineData("a a", typeof(ArgumentException), "'a'|unique")]
    [InlineData("a:missing b a", typeof(ArgumentException), "'a'|unique")]
    public void Unknown_Self_Cycle_Duplicate_Throw(string spec, Type exceptionType, string fragments)
    {
        ModuleInfo[] modules = ModuleSpec.Parse(spec);

        Exception exception = Assert.Throws(exceptionType, () => ModuleOrder.Sort(modules));

        foreach (string fragment in fragments.Split('|'))
        {
            Assert.Contains(fragment, exception.Message, StringComparison.Ordinal);
        }

        if (exception is ArgumentException argument)
        {
            Assert.Equal("registered", argument.ParamName);
        }
    }

    [Fact]
    public void Sort_NullEntry_ThrowsArgumentException()
    {
        ModuleInfo[] modules = [new ModuleInfo { Name = "a" }, null!];

        ArgumentException exception = Assert.Throws<ArgumentException>(() => ModuleOrder.Sort(modules));

        Assert.Contains("registered[1]", exception.Message, StringComparison.Ordinal);
        Assert.Equal("registered", exception.ParamName);
    }

    [Fact]
    public void Sort_DependencyNulledAfterValidation_ThrowsNamingTheModule()
    {
        List<string> dependsOn = ["a"];
        ModuleInfo[] modules = [new ModuleInfo { Name = "a" }, new ModuleInfo { Name = "b", DependsOn = dependsOn }];
        dependsOn[0] = null!; // DependsOn is kept as given, so a later change reaches the orderer

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => ModuleOrder.Sort(modules));

        Assert.Contains("'b' depends on null", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Sort_SameInput_SameOutput()
    {
        ModuleInfo[] modules = ModuleSpec.Parse("app:render,audio render:core audio:core core tools");

        Assert.Equal(ModuleOrder.Sort(modules), ModuleOrder.Sort(ModuleSpec.Parse("app:render,audio render:core audio:core core tools")));
        Assert.Equal(ModuleOrder.Sort(modules), ModuleOrder.Sort(modules));
    }

    // Each row: modules, the failed module, and its expected dependants in start order. The chain rows have dependants
    // two and more steps away, so stopping the cascade at direct dependants fails them.
    [Theory]
    [InlineData("c:b b:a a", "a", "b c")]
    [InlineData("c:b b:a a", "b", "c")]
    [InlineData("c:b b:a a", "c", "")]
    [InlineData("e:d d:c c:b b:a a", "a", "b c d e")]
    [InlineData("app:render,audio render:core audio:core core tools", "core", "render audio app")]
    [InlineData("app:render,audio render:core audio:core core tools", "audio", "app")]
    [InlineData("app:render,audio render:core audio:core core tools", "tools", "")]
    [InlineData("x:y,a y a:z z", "z", "a x")]                  // x also depends on y, which isn't affected
    [InlineData("b:a a c:b", "a", "b c")]                       // a dependant registered before the failed module
    public void Dependants_Transitive(string spec, string failed, string expected)
    {
        ModuleInfo[] modules = ModuleSpec.Parse(spec);
        int[] order = ModuleOrder.Sort(modules);

        int[] dependants = ModuleOrder.Dependants(modules, order, ModuleSpec.IndexOf(modules, failed));

        Assert.Equal(expected, ModuleSpec.Names(modules, dependants));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(3)]
    public void Dependants_FailedOutOfRange_ThrowsArgumentOutOfRangeException(int failed)
    {
        ModuleInfo[] modules = ModuleSpec.Parse("c:b b:a a");

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => ModuleOrder.Dependants(modules, [2, 1, 0], failed));

        Assert.Equal("failed", exception.ParamName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Dependants_FailedFirstOrLast_Accepted(int failed)
    {
        ModuleInfo[] modules = ModuleSpec.Parse("c:b b:a a");

        int[] dependants = ModuleOrder.Dependants(modules, [2, 1, 0], failed);

        Assert.Equal(failed == 0 ? "" : "b c", ModuleSpec.Names(modules, dependants));
    }

    [Fact]
    public void Dependants_NullEntry_ThrowsArgumentException()
    {
        ModuleInfo[] modules = [new ModuleInfo { Name = "a" }, null!];

        ArgumentException exception = Assert.Throws<ArgumentException>(() => ModuleOrder.Dependants(modules, [0, 1], 0));

        Assert.Contains("registered[1]", exception.Message, StringComparison.Ordinal);
        Assert.Equal("registered", exception.ParamName);
    }

    [Fact]
    public void Dependants_DuplicateName_ThrowsArgumentException()
    {
        ModuleInfo[] modules = ModuleSpec.Parse("a b a");

        ArgumentException exception = Assert.Throws<ArgumentException>(() => ModuleOrder.Dependants(modules, [0, 1, 2], 1));

        Assert.Contains("'a'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("unique", exception.Message, StringComparison.Ordinal);
        Assert.Equal("registered", exception.ParamName);
    }

    [Fact]
    public void Dependants_OrderLengthMismatch_ThrowsArgumentException()
    {
        ModuleInfo[] modules = ModuleSpec.Parse("c:b b:a a");

        ArgumentException exception = Assert.Throws<ArgumentException>(() => ModuleOrder.Dependants(modules, [2, 1], 0));

        Assert.Equal("order", exception.ParamName);
    }
}
