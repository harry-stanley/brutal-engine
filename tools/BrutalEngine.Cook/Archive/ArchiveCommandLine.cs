using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace BrutalEngine.Cook.Archive;

/// <summary>Parses the <c>archive</c> verb's arguments. Every token is matched exactly (ordinal).</summary>
internal static class ArchiveCommandLine
{
    /// <summary>Parses the arguments after <c>archive</c>.</summary>
    /// <param name="args">
    /// One folder and the options <c>--format zip|tar.gz</c>, <c>--root &lt;name&gt;</c>, <c>-o &lt;file&gt;</c>,
    /// <c>--executable &lt;relative path&gt;</c> (repeatable) and <c>--mtime &lt;unix seconds&gt;</c>, in any order.
    /// </param>
    /// <param name="options">The parsed command line on success; otherwise null.</param>
    /// <param name="error">On failure, one sentence naming the problem; otherwise null.</param>
    /// <returns>
    /// False for a missing, empty or second folder; a missing, empty or repeated <c>--format</c>, <c>--root</c>,
    /// <c>-o</c> or <c>--mtime</c>; a format other than exactly <c>zip</c> or <c>tar.gz</c>; a root that isn't one
    /// folder name (<c>.</c>, <c>..</c>, or holding <c>/</c> or <c>\</c>); an <c>--mtime</c> that
    /// <see cref="ArchiveTime.TryParse"/> rejects; an empty <c>--executable</c>; an option with no value; or an
    /// unknown option.
    /// </returns>
    public static bool TryParse(
        ReadOnlySpan<string> args,
        [NotNullWhen(true)] out ArchiveOptions? options,
        [NotNullWhen(false)] out string? error)
    {
        options = null;
        string? format = null;
        string? root = null;
        string? output = null;
        string? mtime = null;
        string? directory = null;
        var executables = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith('-'))
            {
                error = Set(ref directory, arg, "the folder");
            }
            else if (!TakesValue(arg))
            {
                error = $"unknown option '{arg}'.";
            }
            else if (++i == args.Length)
            {
                error = $"{arg} needs a value.";
            }
            else
            {
                error = arg switch
                {
                    "--format" => Set(ref format, args[i], arg),
                    "--root" => Set(ref root, args[i], arg),
                    "-o" => Set(ref output, args[i], arg),
                    "--mtime" => Set(ref mtime, args[i], arg),
                    _ => AddExecutable(executables, args[i]),
                };
            }

            if (error is not null)
            {
                return false;
            }
        }

        ArchiveFormat? parsed = format switch
        {
            "zip" => ArchiveFormat.Zip,
            "tar.gz" => ArchiveFormat.TarGz,
            _ => null,
        };
        long seconds = 0;
        error = format is null ? "--format is required."
            : parsed is null ? $"unknown format '{format}'; expected zip or tar.gz."
            : root is null ? "--root is required."
            : root is "." or ".." || root.AsSpan().ContainsAny('/', '\\') ? $"--root '{root}' must be one folder name, not '.' or '..', with no '/' or '\\'."
            : output is null ? "-o is required."
            : directory is null ? "no folder given."
            : mtime is not null && !ArchiveTime.TryParse(mtime, out seconds) ? ArchiveTime.Invalid("--mtime", mtime)
            : null;
        if (error is not null)
        {
            return false;
        }

        options = new ArchiveOptions(parsed!.Value, root!, output!, executables, mtime is null ? null : seconds, directory!);
        return true;
    }

    /// <summary>Whether the arguments ask for help: <c>--help</c> anywhere but as an option's value.</summary>
    /// <param name="args">The arguments after <c>archive</c>.</param>
    /// <returns>True when an argument in an option's place is exactly <c>--help</c>.</returns>
    public static bool AsksForHelp(ReadOnlySpan<string> args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--help")
            {
                return true;
            }

            if (TakesValue(args[i]))
            {
                i++;
            }
        }

        return false;
    }

    private static bool TakesValue(string arg) => arg is "--format" or "--root" or "-o" or "--executable" or "--mtime";

    private static string? Set(ref string? slot, string value, string what)
    {
        if (slot is not null)
        {
            return $"{what} is given twice.";
        }

        slot = value;
        return value.Length == 0 ? $"{what} is empty." : null;
    }

    private static string? AddExecutable(List<string> executables, string path)
    {
        executables.Add(path);
        return path.Length == 0 ? "--executable is empty." : null;
    }
}
