using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Runtime.Internal;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Lifecycle;

// FatalErrorReporter.ReportBeforeOptions (docs/design/runtime.md section 16, "Failures before the options exist").
// Every row runs through the seam overload with a stand-in for the environment and for SDL's fatal-error box, so no
// test reads or sets a process environment variable and no real message box is shown.
public sealed class PreOptionsFailureTests
{
    private const string Title = "Rocket failed to start";
    private const string Message = "brutal.project.json not found in /home/me/Rocket (the build's project directory).";

    [Fact]
    public void Report_WritesMessageBeforeBox()
    {
        using Scenario scenario = new();

        // The box records what standard error held when it was asked: the message line must already be there.
        scenario.Report(["--frames", "3"]);

        Assert.Equal([$"box: {Title} | {Message} | stderr={Message}{Environment.NewLine}"], scenario.Events);
        Assert.Equal(Message + Environment.NewLine, scenario.Printed);
    }

    [Fact]
    public void Report_NoSuppression_ShowsBoxWithTitleAndMessage()
    {
        using Scenario scenario = new();

        scenario.Report(["--frames", "3", "--size", "1x1"]);

        Assert.Equal([(Title, Message)], scenario.Boxes);
        Assert.Empty(scenario.SdlBoxes);
        Assert.Equal([FatalErrorReporter.CiVariable], scenario.VariablesRead);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("1")]
    [InlineData(" ")]
    public void Report_CiSet_NoBox(string value)
    {
        using Scenario scenario = new() { Ci = value };

        scenario.Report(["--frames", "3"]);

        // The message still reaches standard error; neither the given box nor SDL's is asked.
        Assert.Equal(Message + Environment.NewLine, scenario.Printed);
        Assert.Empty(scenario.Boxes);
        Assert.Empty(scenario.SdlBoxes);
    }

    [Fact]
    public void Report_CiSet_NoSdlBox()
    {
        using Scenario scenario = new() { Ci = "true", UseSdlDefault = true };

        scenario.Report([]);

        Assert.Empty(scenario.SdlBoxes);
        Assert.Equal(Message + Environment.NewLine, scenario.Printed);
    }

    [Fact]
    public void Report_CiEmpty_ShowsBox()
    {
        // An empty value doesn't count as set, as the host's own rule has it.
        using Scenario scenario = new() { Ci = string.Empty };

        scenario.Report(["--frames", "3"]);

        Assert.Equal([(Title, Message)], scenario.Boxes);
    }

    [Theory]
    [InlineData("--headless")]
    [InlineData("--frames 3 --headless")]
    [InlineData("--headless --frames 3")]
    public void Report_Headless_NoBox(string arguments)
    {
        using Scenario scenario = new();

        // The suppressing argument alone, after another and before another.
        scenario.Report(arguments.Split(' '));

        Assert.Empty(scenario.Boxes);
        Assert.Equal(Message + Environment.NewLine, scenario.Printed);
    }

    [Theory]
    [InlineData("--no-graphics")]
    [InlineData("--frames 3 --no-graphics")]
    [InlineData("--no-graphics --frames 3")]
    public void Report_NoGraphics_NoBox(string arguments)
    {
        using Scenario scenario = new();

        // The suppressing argument alone, after another and before another.
        scenario.Report(arguments.Split(' '));

        Assert.Empty(scenario.Boxes);
        Assert.Equal(Message + Environment.NewLine, scenario.Printed);
    }

    [Theory]
    [InlineData("--HEADLESS")]
    [InlineData("--No-Graphics")]
    [InlineData("--headless=1")]
    [InlineData("-headless")]
    [InlineData("headless")]
    [InlineData("--no-graphicsx")]
    public void Report_SuppressionLookalike_ShowsBox(string argument)
    {
        // Only an exact, case-sensitive argument suppresses the box, as the host's command line knows only those.
        using Scenario scenario = new();

        scenario.Report(["--frames", "3", argument]);

        Assert.Equal([(Title, Message)], scenario.Boxes);
    }

    [Fact]
    public void Report_BoxFalse_OneLine()
    {
        using Scenario scenario = new() { BoxResult = false };

        scenario.Report([]);

        string[] lines = Lines(scenario.Printed);
        Assert.Equal(2, lines.Length);
        Assert.Equal(Message, lines[0]);
        Assert.Equal("The fatal error was shown in no message box: the fatal-error function returned false.", lines[1]);
    }

    [Fact]
    public void Report_BoxThrows_OneLineNoThrow()
    {
        // A message with line breaks of both kinds still gives exactly one line.
        using Scenario scenario = new() { BoxThrows = new InvalidOperationException("no display\nat all\r\nhere") };

        Exception? thrown = Record.Exception(() => scenario.Report([]));

        Assert.Null(thrown);
        string[] lines = Lines(scenario.Printed);
        Assert.Equal(2, lines.Length);
        Assert.Equal(Message, lines[0]);
        Assert.Equal(
            "The fatal error was shown in no message box: the fatal-error function threw System.InvalidOperationException: no display at all here",
            lines[1]);
    }

    [Fact]
    public void Report_NullShowFatalError_UsesSdlDefault()
    {
        using Scenario scenario = new() { UseSdlDefault = true };

        scenario.Report(["--frames", "3"]);

        Assert.Equal([(Title, Message)], scenario.SdlBoxes);
        Assert.Empty(scenario.Boxes);
        Assert.Equal(Message + Environment.NewLine, scenario.Printed);
    }

    [Fact]
    public void Report_SdlDefaultFalse_OneLine()
    {
        using Scenario scenario = new() { UseSdlDefault = true, BoxResult = false };

        scenario.Report([]);

        string[] lines = Lines(scenario.Printed);
        Assert.Equal(2, lines.Length);
        Assert.Equal("The fatal error was shown in no message box: the fatal-error function returned false.", lines[1]);
    }

    [Theory]
    [InlineData("title")]
    [InlineData("message")]
    [InlineData("arguments")]
    public void Report_NullField_ThrowsBeforeWriting(string field)
    {
        using Scenario scenario = new();
        PreOptionsFailure failure = scenario.Failure(["--frames", "3"]);
        failure = field switch
        {
            "title" => failure with { Title = null! },
            "message" => failure with { Message = null! },
            _ => failure with { Arguments = null! },
        };

        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => FatalErrorReporter.ReportBeforeOptions(failure, scenario.GetVariable, scenario.ShowSdl));

        Assert.Equal("failure", exception.ParamName);
        string name = field switch { "title" => "Title", "message" => "Message", _ => "Arguments" };
        Assert.Contains($"The failure's {name} is null.", exception.Message, StringComparison.Ordinal);
        Assert.Empty(scenario.Printed);
        Assert.Empty(scenario.Boxes);
        Assert.Empty(scenario.VariablesRead);
    }

    [Fact]
    public void Report_Default_Throws()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => FatalErrorReporter.ReportBeforeOptions(default, _ => null, (_, _) => true));

        Assert.Equal("failure", exception.ParamName);
    }

    private static string[] Lines(string printed)
    {
        Assert.EndsWith(Environment.NewLine, printed, StringComparison.Ordinal);
        return printed[..^Environment.NewLine.Length].Split(Environment.NewLine);
    }

    // One report's stand-ins: the environment, the given box, SDL's box and standard error, recording what each saw.
    private sealed class Scenario : IDisposable
    {
        private readonly StringWriter _error = new();

        public string? Ci { get; init; }

        public bool BoxResult { get; init; } = true;

        public Exception? BoxThrows { get; init; }

        public bool UseSdlDefault { get; init; }

        public List<string> Events { get; } = [];

        public List<(string Title, string Message)> Boxes { get; } = [];

        public List<(string Title, string Message)> SdlBoxes { get; } = [];

        public List<string> VariablesRead { get; } = [];

        public string Printed => _error.ToString();

        public void Dispose() => _error.Dispose();

        public PreOptionsFailure Failure(IReadOnlyList<string> arguments) =>
            new(Title, Message, arguments, UseSdlDefault ? null : ShowGiven, _error);

        public void Report(IReadOnlyList<string> arguments) =>
            FatalErrorReporter.ReportBeforeOptions(Failure(arguments), GetVariable, ShowSdl);

        public string? GetVariable(string name)
        {
            VariablesRead.Add(name);
            return name == FatalErrorReporter.CiVariable ? Ci : null;
        }

        public bool ShowSdl(string title, string message)
        {
            SdlBoxes.Add((title, message));
            return Show(title, message);
        }

        private bool ShowGiven(string title, string message)
        {
            Boxes.Add((title, message));
            return Show(title, message);
        }

        private bool Show(string title, string message)
        {
            Events.Add($"box: {title} | {message} | stderr={_error}");
            if (BoxThrows is not null)
            {
                throw BoxThrows;
            }

            return BoxResult;
        }
    }
}
