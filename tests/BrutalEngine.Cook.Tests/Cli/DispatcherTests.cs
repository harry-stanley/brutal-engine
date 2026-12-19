using System;
using System.IO;
using BrutalEngine.Cook.Cli;
using Xunit;

namespace BrutalEngine.Cook.Tests.Cli;

public sealed class DispatcherTests : IDisposable
{
    private readonly StringWriter _stdout = new();
    private readonly StringWriter _stderr = new();

    public void Dispose()
    {
        _stdout.Dispose();
        _stderr.Dispose();
    }

    [Fact]
    public void Run_NoVerb_ReturnsUsage()
    {
        CookExitCode exit = Dispatcher.Run([], _stdout, _stderr);

        Assert.Equal(CookExitCode.Usage, exit);
        Assert.Equal(64, (int)exit);
        Assert.Contains("no verb given", _stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("Usage: brutal-cook <verb>", _stderr.ToString(), StringComparison.Ordinal);
        Assert.Empty(_stdout.ToString());
    }

    [Theory]
    [InlineData("assets")]
    [InlineData("Shader")]
    [InlineData("shader ")]
    [InlineData("--help", "shader")]
    [InlineData("build", "--help")]
    public void Run_UnknownVerb_ReturnsUsage(params string[] args)
    {
        CookExitCode exit = Dispatcher.Run(args, _stdout, _stderr);

        Assert.Equal(CookExitCode.Usage, exit);
        Assert.Contains($"unknown verb '{args[0]}'", _stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("Usage: brutal-cook <verb>", _stderr.ToString(), StringComparison.Ordinal);
        Assert.Empty(_stdout.ToString());
    }

    [Fact]
    public void Run_Help_ReturnsSuccess()
    {
        CookExitCode exit = Dispatcher.Run(["--help"], _stdout, _stderr);

        Assert.Equal(CookExitCode.Success, exit);
        Assert.Contains("Usage: brutal-cook <verb>", _stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("shader", _stdout.ToString(), StringComparison.Ordinal);
        Assert.Empty(_stderr.ToString());
    }

    [Fact]
    public void Run_ShaderHelp_ReturnsSuccess()
    {
        CookExitCode exit = Dispatcher.Run(["shader", "--help"], _stdout, _stderr);

        Assert.Equal(CookExitCode.Success, exit);
        Assert.Contains("Usage: brutal-cook shader <source.slang>", _stdout.ToString(), StringComparison.Ordinal);
        Assert.Empty(_stderr.ToString());
    }

    [Fact]
    public void Usage_ListsArchive()
    {
        CookExitCode exit = Dispatcher.Run(["--help"], _stdout, _stderr);

        Assert.Equal(CookExitCode.Success, exit);
        Assert.Contains("  archive   Write a deterministic zip or tar.gz of a folder.", _stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("  shader    Compile a Slang source", _stdout.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Run_ArchiveHelp_ReturnsSuccess()
    {
        CookExitCode exit = Dispatcher.Run(["archive", "--help"], _stdout, _stderr);

        Assert.Equal(CookExitCode.Success, exit);
        Assert.Contains("Usage: brutal-cook archive --format <zip|tar.gz>", _stdout.ToString(), StringComparison.Ordinal);
        Assert.Empty(_stderr.ToString());
    }

    [Fact]
    public void Run_ArchiveVerb_PassesOnlyTheArgumentsAfterTheVerb()
    {
        // Were the verb passed on too, "archive" would parse as the folder, and the error would be that it's missing.
        CookExitCode exit = Dispatcher.Run(["archive", "--format", "zip", "--root", "r", "-o", "out.zip"], _stdout, _stderr);

        Assert.Equal(CookExitCode.Usage, exit);
        Assert.Contains("brutal-cook archive: no folder given.", _stderr.ToString(), StringComparison.Ordinal);
        Assert.Empty(_stdout.ToString());
    }

    [Fact]
    public void Run_ShaderVerb_PassesOnlyTheArgumentsAfterTheVerb()
    {
        // Were the verb passed on too, "shader" would parse as the source and the error would be the missing --entry.
        CookExitCode exit = Dispatcher.Run(["shader"], _stdout, _stderr);

        Assert.Equal(CookExitCode.Usage, exit);
        Assert.Contains("brutal-cook shader: no source file given.", _stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("Usage: brutal-cook shader <source.slang>", _stderr.ToString(), StringComparison.Ordinal);
        Assert.Empty(_stdout.ToString());
    }
}
