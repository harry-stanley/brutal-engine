using Xunit;

namespace BrutalEngine.Benchmarks.Smoke;

public sealed class BenchmarkArgumentsTests
{
    [Fact]
    public void ForInProcessRun_NoInProcessOption_AppendsIt()
    {
        string[] args = ["--filter", "*Iteration*", "--job", "short"];

        string[] result = BenchmarkArguments.ForInProcessRun(args);

        Assert.Equal(["--filter", "*Iteration*", "--job", "short", "--inProcess"], result);
        Assert.Equal(["--filter", "*Iteration*", "--job", "short"], args);
    }

    [Fact]
    public void ForInProcessRun_Empty_ReturnsOnlyInProcessOption()
        => Assert.Equal(["--inProcess"], BenchmarkArguments.ForInProcessRun([]));

    [Theory]
    [InlineData("--inProcess")]
    [InlineData("--inprocess")]
    [InlineData("-i")]
    [InlineData("-I")]
    public void ForInProcessRun_OptionAlreadyGiven_ReturnsArgumentsUnchanged(string option)
    {
        string[] args = ["--filter", "*", option, "--job", "dry"];

        Assert.Equal(args, BenchmarkArguments.ForInProcessRun(args));
    }

    [Theory]
    [InlineData("-in")]
    [InlineData("--inProcessX")]
    [InlineData("*-i")]
    public void ForInProcessRun_OptionOnlyInsideAnotherArgument_AppendsIt(string argument)
        => Assert.Equal([argument, "--inProcess"], BenchmarkArguments.ForInProcessRun([argument]));
}
