using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace BrutalEngine.Cook.Assets;

/// <summary>
/// Parses the arguments of the <c>assets</c> verb, which will cook a folder into a pack (docs/design/asset-pipeline.md,
/// section 4). The dispatcher doesn't have the verb yet. Every token is matched exactly (ordinal).
/// </summary>
internal static class AssetsCommandLine
{
    /// <summary>The verb's usage text, for <c>--help</c> and after a usage error.</summary>
    public const string Usage = $"""
        Usage: brutal-cook assets [options] <assets-dir>

        assets   Import every source under <assets-dir> and write one pack.
          -o, --output <file>          The pack to write (required). Replaced atomically; untouched when the cook fails.
              --cache <dir>            The incremental cache. Default: <output>.cache, next to the pack.
              --no-cache               Import every source; read and write no cache.
          -j, --jobs <n>               Parallel imports, 1-64. Default: the processor count, at most 16.
              --locked                 Never create, move or change a .meta file; one that would change is an error (for CI).
              --importers <assembly>   Load user importers from an assembly (a project's Editor/ one, or a tool). Repeatable.
              --reference-pack <file>  A pack whose ids this pack's assets may depend on. Repeatable.
              --compression <mode>     auto (default), none, deflate or brotli. A .meta's "compression" overrides it.
              --manifest <file>        Also write the pack's manifest (JSON).
              --diagnostics <format>   text (default, on stderr) or json (one object per line, on stdout).
              --warnings-as-errors     Fail on warnings too.
              --verbose                Also print infos, timings and exception stacks (text only).
              --help                   Print this text and exit 0.

        {AssetsArguments.ExitCodes}
        """;

    // The most imports at once that aren't asked for, and the most that may be.
    private const int MaxDefaultJobs = 16;
    private const int MaxJobs = 64;

    /// <summary>Whether the arguments ask for help: <c>--help</c> anywhere but as an option's value.</summary>
    /// <param name="args">The arguments after <c>assets</c>.</param>
    /// <returns>True when an argument in an option's place is exactly <c>--help</c>.</returns>
    public static bool AsksForHelp(ReadOnlySpan<string> args) => AssetsArguments.AsksForHelp(args, arg => TakesValue(LongForm(arg)));

    /// <summary>Parses the arguments after <c>assets</c>. No path is resolved or looked at.</summary>
    /// <param name="args">
    /// One folder and the options of <see cref="Usage"/> except <c>--help</c>, in any order. An option's value is the next
    /// argument, whatever that looks like.
    /// </param>
    /// <param name="processorCount">The machine's number of processors, which decides how many imports run at once by default.</param>
    /// <param name="options">The parsed command line on success; otherwise null.</param>
    /// <param name="error">
    /// On failure, one sentence for the first mistake, on one line; otherwise null. It names an option by its long form, and
    /// quotes at most 200 characters of an argument.
    /// </param>
    /// <returns>
    /// False for an unknown option (<c>--name=value</c> is one); an option without a value; an empty folder or value; a
    /// second folder; an option given twice, except <c>--importers</c> and <c>--reference-pack</c>; <c>--cache</c> together
    /// with <c>--no-cache</c>; a <c>--jobs</c> that isn't 1 to 64 in plain ASCII digits; a <c>--compression</c> or
    /// <c>--diagnostics</c> that isn't exactly one of its values; and, once every argument is read, no <c>--output</c> or
    /// no folder.
    /// </returns>
    public static bool TryParse(
        ReadOnlySpan<string> args,
        int processorCount,
        [NotNullWhen(true)] out AssetsOptions? options,
        [NotNullWhen(false)] out string? error)
    {
        options = null;
        string? directory = null;
        string? output = null;
        string? cache = null;
        string? manifest = null;
        int? jobs = null;
        AssetsCompression? compression = null;
        DiagnosticsFormat? diagnostics = null;
        bool noCache = false;
        bool locked = false;
        bool warningsAsErrors = false;
        bool verbose = false;
        List<string> importers = [];
        List<string> referencePacks = [];
        for (int i = 0; i < args.Length; i++)
        {
            string name = LongForm(args[i]);
            if (!TakesValue(name))
            {
                error = name switch
                {
                    "--no-cache" => Set(ref noCache, name),
                    "--locked" => Set(ref locked, name),
                    "--warnings-as-errors" => Set(ref warningsAsErrors, name),
                    "--verbose" => Set(ref verbose, name),
                    _ => name.StartsWith('-') ? $"unknown option {AssetsArguments.Quote(name)}." : AssetsArguments.Set(ref directory, name, "the folder"),
                };
            }
            else if (++i == args.Length)
            {
                error = $"{name} needs a value.";
            }
            else
            {
                string value = args[i];
                error = name switch
                {
                    "--output" => AssetsArguments.Set(ref output, value, name),
                    "--cache" => AssetsArguments.Set(ref cache, value, name),
                    "--manifest" => AssetsArguments.Set(ref manifest, value, name),
                    "--jobs" => Set(ref jobs, ParseJobs(value), value, name, "a whole number from 1 to 64, in digits only and without leading zeros"),
                    "--compression" => Set(ref compression, ParseCompression(value), value, name, "auto, none, deflate or brotli"),
                    "--diagnostics" => Set(ref diagnostics, ParseDiagnostics(value), value, name, "text or json"),
                    "--importers" => AssetsArguments.Add(importers, value, name),
                    _ => AssetsArguments.Add(referencePacks, value, name),
                };
            }

            error ??= cache is not null && noCache ? "--cache and --no-cache can't be given together." : null;
            if (error is not null)
            {
                return false;
            }
        }

        error = output is null ? "--output is required." : directory is null ? "no folder given." : null;
        if (error is not null)
        {
            return false;
        }

        options = new AssetsOptions(
            directory!,
            output!,
            noCache ? null : cache ?? output + ".cache",
            !noCache,
            jobs ?? Math.Clamp(processorCount, 1, MaxDefaultJobs),
            locked,
            importers,
            referencePacks,
            compression ?? AssetsCompression.Auto,
            manifest,
            diagnostics ?? DiagnosticsFormat.Text,
            warningsAsErrors,
            verbose);
        return true;
    }

    private static string LongForm(string arg) => arg switch
    {
        "-o" => "--output",
        "-j" => "--jobs",
        _ => arg,
    };

    private static bool TakesValue(string name) => name is "--output" or "--cache" or "--manifest" or "--jobs" or "--compression"
        or "--diagnostics" or "--importers" or "--reference-pack";

    private static int? ParseJobs(string value) =>
        value is [>= '1' and <= '9'] or [>= '1' and <= '9', >= '0' and <= '9']
        && int.Parse(value, CultureInfo.InvariantCulture) is int jobs and <= MaxJobs ? jobs : null;

    private static AssetsCompression? ParseCompression(string value) => value switch
    {
        "auto" => AssetsCompression.Auto,
        "none" => AssetsCompression.None,
        "deflate" => AssetsCompression.Deflate,
        "brotli" => AssetsCompression.Brotli,
        _ => null,
    };

    private static DiagnosticsFormat? ParseDiagnostics(string value) => value switch
    {
        "text" => DiagnosticsFormat.Text,
        "json" => DiagnosticsFormat.Json,
        _ => null,
    };

    private static string? Set(ref bool flag, string name)
    {
        bool isRepeated = flag;
        flag = true;
        return isRepeated ? $"{name} is given twice." : null;
    }

    private static string? Set<T>(ref T? slot, T? parsed, string value, string name, string expected)
        where T : struct
    {
        if (slot is not null)
        {
            return $"{name} is given twice.";
        }

        slot = parsed;
        return value.Length == 0 ? $"{name} is empty."
            : parsed is null ? $"{name} {AssetsArguments.Quote(value)} must be {expected}."
            : null;
    }
}
