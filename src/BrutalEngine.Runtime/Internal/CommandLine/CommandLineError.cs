using System.Text;
using BrutalEngine.Core;

namespace BrutalEngine.Runtime.Internal.CommandLine;

/// <summary>
/// A usage error in the engine's command line: the argument at fault and a one-line message that names it
/// (docs/design/runtime.md section 1, "Command line"). The host prints the message and the usage text to standard error
/// and ends the run with <see cref="HostExitCode.Usage"/>.
/// </summary>
/// <remarks>
/// Immutable and thread-safe. Created only on the error path; creating one allocates. Control characters (C0 and C1)
/// and the Unicode line and paragraph separators (U+2028, U+2029) in a quoted argument are each shown as <c>?</c>, so
/// the message is always one line and carries no escape sequence.
/// </remarks>
internal sealed class CommandLineError
{
    private CommandLineError(string argument, string message)
    {
        Argument = argument;
        Message = message;
    }

    /// <summary>The argument at fault, as given: an option name, or the value that broke its option's rule.</summary>
    public string Argument { get; }

    /// <summary>The one-line message, which quotes <see cref="Argument"/>.</summary>
    public string Message { get; }

    /// <summary>An argument that isn't one of the engine's options (names match exactly, ordinal).</summary>
    /// <param name="argument">The argument.</param>
    /// <returns>The error.</returns>
    public static CommandLineError UnknownOption(string argument) =>
        new(argument, $"Unknown option {Quote(argument)}.");

    /// <summary>An option given a second time.</summary>
    /// <param name="option">The option's name.</param>
    /// <returns>The error.</returns>
    public static CommandLineError Repeated(string option) =>
        new(option, $"Option {Quote(option)} appears more than once.");

    /// <summary>An option that takes a value, given as the last argument.</summary>
    /// <param name="option">The option's name.</param>
    /// <returns>The error.</returns>
    public static CommandLineError MissingValue(string option) =>
        new(option, $"Option {Quote(option)} needs a value.");

    /// <summary>An option's value that breaks the option's rule.</summary>
    /// <param name="option">The option's name.</param>
    /// <param name="value">The value given.</param>
    /// <param name="expected">What the option accepts, as a phrase.</param>
    /// <returns>The error, whose <see cref="Argument"/> is <paramref name="value"/>.</returns>
    public static CommandLineError BadValue(string option, string value, string expected) =>
        new(value, $"Option {Quote(option)} got {Quote(value)}: expected {expected}.");

    /// <summary>Two options that choose different headless modes.</summary>
    /// <param name="option">The option given second.</param>
    /// <param name="other">The option given first.</param>
    /// <returns>The error.</returns>
    public static CommandLineError ModeConflict(string option, string other) =>
        new(option, $"Option {Quote(option)} can't be combined with {Quote(other)}: they choose different headless modes.");

    /// <summary>The error as the run's <see cref="HostFailure"/> carries it: <see cref="ErrorKind.InvalidData"/> with <see cref="Message"/>.</summary>
    /// <returns>The engine error.</returns>
    public EngineError ToEngineError() => new(ErrorKind.InvalidData, Message);

    // Quotes an argument for the message, replacing control characters (C0 and C1, line breaks included) and the Unicode
    // line and paragraph separators (U+2028, U+2029) with '?'.
    private static string Quote(string argument)
    {
        StringBuilder quoted = new(argument.Length + 2);
        _ = quoted.Append('\'');
        foreach (char c in argument)
        {
            _ = quoted.Append(char.IsControl(c) || c is '\u2028' or '\u2029' ? '?' : c);
        }

        return quoted.Append('\'').ToString();
    }
}
