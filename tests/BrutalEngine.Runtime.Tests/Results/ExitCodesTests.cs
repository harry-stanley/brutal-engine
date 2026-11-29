using System;
using BrutalEngine.Runtime.Internal;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Results;

public sealed class ExitCodesTests
{
    // Every HostExitCode member, with and without validation messages, and the code expected back. Written from
    // docs/design/runtime.md section 1: ValidationMessages replaces Success only.
    public static TheoryData<HostExitCode, bool, HostExitCode> Rows => new()
    {
        { HostExitCode.Success, false, HostExitCode.Success },
        { HostExitCode.Success, true, HostExitCode.ValidationMessages },
        { HostExitCode.ValidationMessages, false, HostExitCode.ValidationMessages },
        { HostExitCode.ValidationMessages, true, HostExitCode.ValidationMessages },
        { HostExitCode.StartupFailed, false, HostExitCode.StartupFailed },
        { HostExitCode.StartupFailed, true, HostExitCode.StartupFailed },
        { HostExitCode.RuntimeFailure, false, HostExitCode.RuntimeFailure },
        { HostExitCode.RuntimeFailure, true, HostExitCode.RuntimeFailure },
        { HostExitCode.Usage, false, HostExitCode.Usage },
        { HostExitCode.Usage, true, HostExitCode.Usage },
        { HostExitCode.Crashed, false, HostExitCode.Crashed },
        { HostExitCode.Crashed, true, HostExitCode.Crashed },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void WithValidation_ReplacesSuccessOnly(HostExitCode code, bool validationReportedMessages, HostExitCode expected) =>
        Assert.Equal(expected, ExitCodes.WithValidation(code, validationReportedMessages));

    [Fact]
    public void WithValidation_Rows_CoverEveryMemberBothWays()
    {
        foreach (HostExitCode code in Enum.GetValues<HostExitCode>())
        {
            Assert.Contains(Rows, row => row.Data.Item1 == code && !row.Data.Item2);
            Assert.Contains(Rows, row => row.Data.Item1 == code && row.Data.Item2);
        }
    }

    [Theory]
    [InlineData(int.MinValue, false)]
    [InlineData(-1, true)]
    [InlineData(-1, false)]
    [InlineData(1, true)]
    [InlineData(5, false)]
    [InlineData(63, true)]
    [InlineData(65, false)]
    [InlineData(69, true)]
    [InlineData(71, true)]
    [InlineData(71, false)]
    [InlineData(int.MaxValue, true)]
    public void WithValidation_UndefinedCode_Throws(int code, bool validationReportedMessages)
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => ExitCodes.WithValidation((HostExitCode)code, validationReportedMessages));

        Assert.Equal("code", exception.ParamName);
        Assert.Contains("isn't a HostExitCode member", exception.Message, StringComparison.Ordinal);
        Assert.Equal((HostExitCode)code, exception.ActualValue);
    }
}
