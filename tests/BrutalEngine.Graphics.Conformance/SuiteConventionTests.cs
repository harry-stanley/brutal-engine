using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;
using Xunit.Sdk;
using Xunit.v3;

[assembly: Parallelization(Mode = ParallelMode.None)]

namespace BrutalEngine.Graphics.Conformance;

/// <summary>
/// The suite's conventions, checked from metadata. No <c>Gpu</c> trait: these need no driver, so the build-and-test job
/// runs them too.
/// </summary>
public sealed class SuiteConventionTests
{
    [Fact]
    public void NoTestIsSkipped()
    {
        IEnumerable<Type> types = typeof(SuiteConventionTests).Assembly.GetTypes().Where(static type => !IsSample(type));

        List<string> findings = SkipScanner.Scan(types);

        Assert.Empty(findings);
    }

    [Fact]
    public void Scan_SkippedSamples_FindsEveryForm()
    {
        IEnumerable<Type> types = typeof(SuiteConventionTests).Assembly.GetTypes().Where(IsSample);

        List<string> findings = SkipScanner.Scan(types);

        string[] expected =
        [
            nameof(SkippedSamples.FactSkip) + ": [FactAttribute]",
            nameof(SkippedSamples.FactSkipUnless) + ": [FactAttribute]",
            nameof(SkippedSamples.FactSkipWhen) + ": [FactAttribute]",
            nameof(SkippedSamples.FactSkipExceptions) + ": [FactAttribute]",
            nameof(SkippedSamples.FactExplicit) + ": [FactAttribute]",
            nameof(SkippedSamples.TheorySkip) + ": [TheoryAttribute]",
            nameof(SkippedSamples.DataRowSkip) + ": a data row [InlineDataAttribute]",
            nameof(SkippedSamples.DataRowExplicit) + ": a data row [InlineDataAttribute]",
            nameof(SkippedSamples.CallsSkip) + ": calls Assert.Skip",
            nameof(SkippedSamples.CallsSkipUnless) + ": calls Assert.SkipUnless",
            nameof(SkippedSamples.CallsSkipWhen) + ": calls Assert.SkipWhen",
            nameof(SkippedSamples.ThrowsSkipException) + ": calls SkipException.ForSkip",
            nameof(SkippedSamples.SkippedRow) + ": calls TheoryDataRowBase.set_Skip",
            nameof(SkippedSamples.ExplicitRow) + ": calls TheoryDataRowBase.set_Explicit",
            "<" + nameof(SkippedSamples.SkipsInALambda) + ">b__", // the lambda: a method of a compiler-generated type
        ];
        string all = string.Join(Environment.NewLine, findings);
        foreach (string form in expected)
        {
            Assert.True(findings.Exists(finding => finding.Contains(form, StringComparison.Ordinal)), $"Not found: {form}{Environment.NewLine}{all}");
        }

        Assert.DoesNotContain(findings, finding => finding.Contains(nameof(SkippedSamples.Runs), StringComparison.Ordinal));
        Assert.True(expected.Length == findings.Count, all);
    }

    // The tests open devices, each with its own instance and VMA allocator, and lavapipe can crash when one thread
    // creates an instance while another creates or uses an allocator; by its source, destroying one is no safer
    // (docs/design/graphics-vulkan.md section 15, "One test at a time"). xUnit lets a configuration file next to the
    // test host override the assembly's setting.
    [Fact]
    public void EveryTest_RunsAlone()
    {
        ParallelizationAttribute? setting = typeof(SuiteConventionTests).Assembly.GetCustomAttribute<ParallelizationAttribute>();

        Assert.Equal(ParallelMode.None, setting?.GetMode());
        Assert.Empty(Directory.GetFiles(AppContext.BaseDirectory, "*xunit.runner.json"));
        Assert.Empty(Directory.GetFiles(AppContext.BaseDirectory, "*testconfig.json"));
    }

    // The samples and the types the compiler made for their lambdas.
    private static bool IsSample(Type type) =>
        type == typeof(SkippedSamples) || (type.DeclaringType is { } outer && IsSample(outer));
}
