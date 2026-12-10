using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Config;

/// <summary>
/// The player's <c>user://engine.json</c> (docs/design/runtime.md section 1, "Config file"): each key reaches what it
/// configures, code &lt; file &lt; command line, and a bad file or key is one warning and ignored.
/// </summary>
public sealed class EngineConfigFileTests
{
    // Profile A's settings, which no row's file repeats, and profile B's (the defaults with validation off).
    private const string A = "1024x768 BorderlessFullscreen adapter1 Mailbox validation:True Error/Error";
    private const string B = "1280x720 Windowed adapter0 Fifo validation:False Information/Information";

    [Theory]
    [InlineData(true, """{"window.size":"800x600"}""", "800x600 BorderlessFullscreen adapter1 Mailbox validation:True Error/Error")]
    [InlineData(true, """{"window.size":"16384x1"}""", "16384x1 BorderlessFullscreen adapter1 Mailbox validation:True Error/Error")]
    [InlineData(true, """{"window.size":"1x16384"}""", "1x16384 BorderlessFullscreen adapter1 Mailbox validation:True Error/Error")]
    [InlineData(true, """{"window.mode":"windowed"}""", "1024x768 Windowed adapter1 Mailbox validation:True Error/Error")]
    [InlineData(false, """{"window.mode":"borderless"}""", "1280x720 BorderlessFullscreen adapter0 Fifo validation:False Information/Information")]
    [InlineData(true, """{"graphics.adapter":"index:0"}""", "1024x768 BorderlessFullscreen adapter0 Mailbox validation:True Error/Error")]
    [InlineData(true, """{"graphics.adapter":"auto"}""", "1024x768 BorderlessFullscreen adapter0 Mailbox validation:True Error/Error")]
    [InlineData(false, """{"graphics.adapter":"name:GPU 1"}""", "1280x720 Windowed adapter1 Fifo validation:False Information/Information")]
    [InlineData(true, """{"graphics.presentMode":"fifo"}""", "1024x768 BorderlessFullscreen adapter1 Fifo validation:True Error/Error")]
    [InlineData(true, """{"graphics.presentMode":"fifo-relaxed"}""", "1024x768 BorderlessFullscreen adapter1 FifoRelaxed validation:True Error/Error")]
    [InlineData(true, """{"graphics.presentMode":"immediate"}""", "1024x768 BorderlessFullscreen adapter1 Immediate validation:True Error/Error")]
    [InlineData(false, """{"graphics.presentMode":"mailbox"}""", "1280x720 Windowed adapter0 Mailbox validation:False Information/Information")]
    [InlineData(true, """{"graphics.validation":false}""", "1024x768 BorderlessFullscreen adapter1 Mailbox validation:False Error/Error")]
    [InlineData(false, """{"graphics.validation":true}""", "1280x720 Windowed adapter0 Fifo validation:True Information/Information")]
    [InlineData(true, """{"log.level":"trace"}""", "1024x768 BorderlessFullscreen adapter1 Mailbox validation:True Trace/Trace")]
    [InlineData(true, """{"log.level":"debug"}""", "1024x768 BorderlessFullscreen adapter1 Mailbox validation:True Debug/Debug")]
    [InlineData(true, """{"log.level":"information"}""", "1024x768 BorderlessFullscreen adapter1 Mailbox validation:True Information/Information")]
    [InlineData(true, """{"log.level":"warning"}""", "1024x768 BorderlessFullscreen adapter1 Mailbox validation:True Warning/Warning")]
    [InlineData(true, """{"log.level":"critical"}""", "1024x768 BorderlessFullscreen adapter1 Mailbox validation:True Critical/Critical")]
    [InlineData(false, """{"log.level":"error"}""", "1280x720 Windowed adapter0 Fifo validation:False Error/Error")]
    [InlineData(false, """{"window\u002esize":"640x480"}""", "640x480 Windowed adapter0 Fifo validation:False Information/Information")] // escapes are read
    [InlineData(false, "\uFEFF{\"window.size\":\"640x480\"}", "640x480 Windowed adapter0 Fifo validation:False Information/Information")] // a byte order mark
    [InlineData(true, """ { "window.size" : "800x600" , "window.mode" : "windowed" , "graphics.adapter" : "index:0" , "graphics.presentMode" : "immediate" , "graphics.validation" : false , "log.level" : "debug" } """, "800x600 Windowed adapter0 Immediate validation:False Debug/Debug")]
    public void EachKey_Applies(bool profileA, string contents, string expected)
    {
        using ConfigFixture fixture = new(contents);

        HostRunResult result = fixture.Run(profileA ? ConfigFixture.ProfileA : ConfigFixture.ProfileB);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(expected, fixture.Effective());
        Assert.Empty(fixture.Warnings());
        Assert.Empty(result.Degradations);
    }

    [Theory]
    [InlineData(null, "--size|640x480", "640x480 Windowed adapter0 Fifo validation:False Information/Information")]
    [InlineData("""{"window.size":"800x600"}""", "--size|640x480", "640x480 Windowed adapter0 Fifo validation:False Information/Information")]
    [InlineData("""{"graphics.adapter":"index:0"}""", "--gpu|index:1", "1280x720 Windowed adapter1 Fifo validation:False Information/Information")]
    [InlineData("""{"graphics.adapter":"index:1"}""", "--gpu|name:GPU 0", "1280x720 Windowed adapter0 Fifo validation:False Information/Information")]
    [InlineData("""{"graphics.validation":false}""", "--validation", "1280x720 Windowed adapter0 Fifo validation:True Information/Information")]
    [InlineData("""{"log.level":"debug"}""", "--log-level|warning", "1280x720 Windowed adapter0 Fifo validation:False Warning/Warning")]
    [InlineData("""{"log.level":"warning"}""", "--log-level|trace", "1280x720 Windowed adapter0 Fifo validation:False Trace/Trace")]
    // The command line wins only for what it sets: the file's other keys still apply.
    [InlineData("""{"window.size":"800x600","graphics.presentMode":"mailbox","log.level":"debug"}""", "--gpu|index:1", "800x600 Windowed adapter1 Mailbox validation:False Debug/Debug")]
    [InlineData("""{"window.size":"800x600","graphics.adapter":"index:1","graphics.validation":false,"log.level":"debug"}""", "--size|640x480|--gpu|index:0|--validation|--log-level|error", "640x480 Windowed adapter0 Fifo validation:True Error/Error")]
    public void Precedence_CodeFileCommandLine(string? contents, string commandLine, string expected)
    {
        using ConfigFixture fixture = new(contents);

        HostRunResult result = fixture.Run(ConfigFixture.ProfileB, commandLine.Split('|'));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(expected, fixture.Effective());
        Assert.Empty(fixture.Warnings());
    }

    [Fact]
    public void Precedence_FileOverCode_ContextOptionsHoldTheAppliedSettings()
    {
        using ConfigFixture fixture = new("""{"window.size":"800x600","graphics.presentMode":"immediate"}""");

        _ = fixture.Run(ConfigFixture.ProfileA, "--gpu", "index:0");

        EngineOptions options = fixture.Harness.Context!.Options;
        Assert.Equal(new WindowSize(800, 600), options.Window.ContentSize);
        Assert.Equal(WindowMode.BorderlessFullscreen, options.Window.Mode);
        Assert.Equal(Graphics.PresentMode.Immediate, options.Graphics.PresentMode);
        Assert.Equal(Graphics.AdapterSelection.ByIndex(0), options.Graphics.Adapter);
        Assert.Equal(["--gpu", "index:0"], options.CommandLine);
    }

    [Theory]
    [MemberData(nameof(BadFiles))]
    public void BadFile_WarnsAndIgnores(string? contents, string warning, string expected)
    {
        using ConfigFixture fixture = new(contents, directory: contents is null);

        HostRunResult result = fixture.Run(ConfigFixture.ProfileB);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(expected, fixture.Effective());
        string line = Assert.Single(fixture.Warnings());
        Assert.StartsWith("Warning Runtime ", line, StringComparison.Ordinal);
        Assert.Contains("user://engine.json", line, StringComparison.Ordinal);
        Assert.Contains(warning, line, StringComparison.Ordinal);
        Assert.Empty(result.Degradations);
    }

    public static TheoryData<string?, string, string> BadFiles()
    {
        const string Size = "800x600 Windowed adapter0 Fifo validation:False Information/Information";
        TheoryData<string?, string, string> rows = new()
        {
            // The whole file is ignored.
            { null, "can't be read", B },
            { "", "isn't valid JSON", B },
            { "   ", "isn't valid JSON", B },
            { "{", "isn't valid JSON", B },
            { """{"window.size":"800x600",}""", "isn't valid JSON", B },
            { """{"window.size":"800x600"} {}""", "isn't valid JSON", B },
            { "// a comment\n{\"window.size\":\"800x600\"}", "isn't valid JSON", B },
            { """{"window.size":'800x600'}""", "isn't valid JSON", B },
            { "{\"window.size\":\"800x600\",\"window.mode\":\"bad\"", "isn't valid JSON", B }, // only the file's warning
            { "[]", "must hold one JSON object", B },
            { """["window.size","800x600"]""", "must hold one JSON object", B },
            { "\"800x600\"", "must hold one JSON object", B },
            { "true", "must hold one JSON object", B },
            { "null", "must hold one JSON object", B },
            { "42", "must hold one JSON object", B },

            // Only the key is ignored; the file's other keys apply.
            { """{"window.title":"Rocket","window.size":"800x600"}""", "unknown key 'window.title'", Size },
            { """{"Window.Size":"640x480","window.size":"800x600"}""", "unknown key 'Window.Size'", Size },
            { """{"extra":{"window.size":"640x480","list":[1,{"a":[]}]},"window.size":"800x600"}""", "unknown key 'extra'", Size },
            { """{"window.size":"800x600","window.size":"640x480"}""", "'window.size' appears more than once", Size },
            { """{"window.size":800}""", "'window.size' must be a string", B },
            { """{"window.size":null}""", "'window.size' must be a string", B },
            { """{"window.mode":true}""", "'window.mode' must be a string", B },
            { """{"graphics.adapter":{"index":1},"window.size":"800x600"}""", "'graphics.adapter' must be a string", Size },
            { """{"graphics.presentMode":["mailbox"],"window.size":"800x600"}""", "'graphics.presentMode' must be a string", Size },
            { """{"graphics.validation":"true"}""", "'graphics.validation' must be true or false", B },
            { """{"graphics.validation":1}""", "'graphics.validation' must be true or false", B },
            { """{"log.level":2}""", "'log.level' must be a string", B },
            { """{"window.size":"0x600"}""", "'window.size' has the bad value '0x600'", B },
            { """{"window.size":"800x0"}""", "'window.size' has the bad value '800x0'", B },
            { """{"window.size":"16385x600"}""", "'window.size' has the bad value '16385x600'", B },
            { """{"window.size":"800x16385"}""", "'window.size' has the bad value '800x16385'", B },
            { """{"window.size":"800X600"}""", "'window.size' has the bad value '800X600'", B },
            { """{"window.size":"800x600x2"}""", "'window.size' has the bad value '800x600x2'", B },
            { """{"window.size":" 800x600"}""", "'window.size' has the bad value ' 800x600'", B },
            { """{"window.size":"+800x600"}""", "'window.size' has the bad value '+800x600'", B },
            { """{"window.size":"800x"}""", "'window.size' has the bad value '800x'", B },
            { """{"window.mode":"Borderless"}""", "'window.mode' has the bad value 'Borderless'", B },
            { """{"window.mode":"fullscreen"}""", "'window.mode' has the bad value 'fullscreen'", B },
            { """{"graphics.adapter":"gpu0"}""", "'graphics.adapter' has the bad value 'gpu0'", B },
            { """{"graphics.adapter":"index:-1"}""", "'graphics.adapter' has the bad value 'index:-1'", B },
            { """{"graphics.presentMode":"Fifo"}""", "'graphics.presentMode' has the bad value 'Fifo'", B },
            { """{"graphics.presentMode":"vsync"}""", "'graphics.presentMode' has the bad value 'vsync'", B },
            { """{"log.level":"Information"}""", "'log.level' has the bad value 'Information'", B },
            { """{"log.level":"none"}""", "'log.level' has the bad value 'none'", B },
        };
        return rows;
    }

    [Theory]
    [InlineData(new byte[] { 0x7B, 0x22, 0x77, 0x69, 0x6E, 0x64, 0x6F, 0x77, 0x2E, 0x6D, 0x6F, 0x64, 0x65, 0x22, 0x3A, 0x22, 0xFF, 0x22, 0x7D })] // {"window.mode":"<FF>"}
    [InlineData(new byte[] { 0x7B, 0x22, 0xC3, 0x22, 0x3A, 0x74, 0x72, 0x75, 0x65, 0x7D })] // {"<C3>":true}, a cut two-byte sequence in a key
    public void BadFile_InvalidUtf8_WarnsAndIgnores(byte[] bytes)
    {
        using ConfigFixture fixture = new(contents: null, bytes: bytes);

        HostRunResult result = fixture.Run(ConfigFixture.ProfileB);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(B, fixture.Effective());
        Assert.Contains("'user://engine.json' isn't valid JSON", Assert.Single(fixture.Warnings()), StringComparison.Ordinal);
    }

    [Fact]
    public void BadValue_WarningNamesTheAcceptedValues()
    {
        using ConfigFixture fixture = new("""{"graphics.presentMode":"vsync"}""");

        _ = fixture.Run(ConfigFixture.ProfileB);

        Assert.Contains("fifo, fifo-relaxed, mailbox or immediate", Assert.Single(fixture.Warnings()), StringComparison.Ordinal);
    }

    [Fact]
    public void BadKeys_EachWarnOnce_InFileOrder()
    {
        using ConfigFixture fixture = new("""{"window.mode":"huge","log.level":"debug","graphics.validation":"yes","x":1}""");

        _ = fixture.Run(ConfigFixture.ProfileB);

        List<string> warnings = fixture.Warnings();
        Assert.Equal(3, warnings.Count);
        Assert.Contains("'window.mode'", warnings[0], StringComparison.Ordinal);
        Assert.Contains("'graphics.validation'", warnings[1], StringComparison.Ordinal);
        Assert.Contains("'x'", warnings[2], StringComparison.Ordinal);
        Assert.Equal("1280x720 Windowed adapter0 Fifo validation:False Debug/Debug", fixture.Effective());
    }

    [Fact]
    public void LogLevel_AppliesBeforeTheFilesWarnings()
    {
        // From code the minimum is Error, so the file's warnings show only once its log.level (debug) is applied.
        using ConfigFixture fixture = new("""{"window.mode":"huge","log.level":"debug"}""");

        _ = fixture.Run(ConfigFixture.ProfileA);

        Assert.Contains("'window.mode' has the bad value 'huge'", Assert.Single(fixture.Warnings()), StringComparison.Ordinal);
        Assert.EndsWith(" Debug/Debug", fixture.Effective(), StringComparison.Ordinal);
    }

    [Fact]
    public void NoFile_NothingChangesAndNothingIsLogged()
    {
        using ConfigFixture fixture = new(contents: null);

        HostRunResult result = fixture.Run(ConfigFixture.ProfileA);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(A, fixture.Effective());
        Assert.Empty(fixture.Warnings());
        Assert.DoesNotContain(GraphicsHarnessLines(fixture), line => line.Contains("engine.json", StringComparison.Ordinal));
    }

    [Fact]
    public void NoUserData_FileIsNotRead_AndOnlyUserDataWarns()
    {
        using ConfigFixture fixture = new(
            """{"window.size":"800x600"}""",
            setup: platform => platform.FailNextGetUserDataDirectory(new EngineError(ErrorKind.Unavailable, "no user data")));

        HostRunResult result = fixture.Run(ConfigFixture.ProfileB);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(B, fixture.Effective());
        Assert.Contains("no user data", Assert.Single(fixture.Warnings()), StringComparison.Ordinal);
        Assert.Equal(HostStep.UserData, Assert.Single(result.Degradations).Step);
    }

    [Fact]
    public void LogLevel_AppliesToLaterCategories()
    {
        using ConfigFixture fixture = new("""{"log.level":"debug"}""");

        _ = fixture.Run(ConfigFixture.ProfileA);

        // "Runtime" was created at the Logging step at Error, before the file was read; "Game" after, in Initialize.
        Assert.EndsWith(" Debug/Debug", fixture.Effective(), StringComparison.Ordinal);
    }

    private static string[] GraphicsHarnessLines(ConfigFixture fixture) =>
        Rendering.GraphicsHarness.LogLines(fixture.Harness.Context!.LogTail).ToArray();
}
