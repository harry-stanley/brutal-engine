using System;
using BrutalEngine.Runtime.Internal;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Crash;

/// <summary>The rules of <see cref="CrashReportOptions"/> that the host checks before anything starts.</summary>
public sealed class CrashReportOptionsTests
{
    private static EngineOptions Options(CrashReportOptions crashReports) =>
        new() { Organization = "Acme", Application = "Rocket", CrashReports = crashReports };

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(1001)]
    [InlineData(int.MaxValue)]
    public void MaxReports_OutOfRange_Throws(int maxReports)
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => OptionsValidator.Validate(Options(new CrashReportOptions { MaxReports = maxReports })));

        Assert.Equal("options", exception.ParamName);
        Assert.Equal(maxReports, exception.ActualValue);
        Assert.Contains("EngineOptions.CrashReports.MaxReports must be from 1 to 1000.", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    public void MaxReports_Bounds_Accepted(int maxReports) =>
        OptionsValidator.Validate(Options(new CrashReportOptions { MaxReports = maxReports, Enabled = false, ShowMessageBox = false }));

    [Fact]
    public void Null_Throws()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() => OptionsValidator.Validate(Options(null!)));

        Assert.Equal("options", exception.ParamName);
        Assert.Contains("EngineOptions.CrashReports must not be null.", exception.Message, StringComparison.Ordinal);
    }
}
