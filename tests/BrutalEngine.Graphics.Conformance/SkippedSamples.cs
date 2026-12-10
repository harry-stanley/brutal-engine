using System;
using System.Collections.Generic;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Graphics.Conformance;

/// <summary>
/// One sample of every skip form <see cref="SkipScanner"/> finds, for <see cref="SuiteConventionTests"/>'s own row.
/// Abstract, so xUnit never runs them, and <see cref="SuiteConventionTests.NoTestIsSkipped"/> leaves this type and its
/// compiler-generated types out.
/// </summary>
public abstract class SkippedSamples
{
    public static bool Never => false;

    public static IEnumerable<TheoryDataRow<int>> SkippedRow() => [new TheoryDataRow<int>(1) { Skip = "sample" }];

    public static IEnumerable<TheoryDataRow<int>> ExplicitRow() => [new TheoryDataRow<int>(1) { Explicit = true }];

    [Fact(Skip = "sample")]
    public void FactSkip()
    {
    }

    [Fact(Skip = "sample", SkipUnless = nameof(Never))]
    public void FactSkipUnless()
    {
    }

    [Fact(Skip = "sample", SkipWhen = nameof(Never))]
    public void FactSkipWhen()
    {
    }

    [Fact(SkipExceptions = [typeof(NotSupportedException)])]
    public void FactSkipExceptions()
    {
    }

    [Fact(Explicit = true)]
    public void FactExplicit()
    {
    }

    [Theory(Skip = "sample")]
    [InlineData(1)]
    public void TheorySkip(int value) => Assert.Equal(1, value);

    [Theory]
    [InlineData(1)]
    [InlineData(2, Skip = "sample")]
    public void DataRowSkip(int value) => Assert.True(value > 0);

    [Theory]
    [InlineData(1, Explicit = true)]
    public void DataRowExplicit(int value) => Assert.True(value > 0);

    [Fact]
    public void CallsSkip() => Assert.Skip("sample");

    [Fact]
    public void CallsSkipUnless() => Assert.SkipUnless(Never, "sample");

    [Fact]
    public void CallsSkipWhen() => Assert.SkipWhen(!Never, "sample");

    [Fact]
    public void ThrowsSkipException() => throw SkipException.ForSkip("sample");

    [Fact]
    public void SkipsInALambda()
    {
        Action skip = static () => Assert.Skip("sample");
        skip();
    }

    [Fact]
    public void Runs() => Assert.False(Never);
}
