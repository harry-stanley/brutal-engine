using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace BrutalEngine.Cook.Assets;

/// <summary>
/// Parses the arguments of the <c>meta</c> verb, which will create the sidecars of source files
/// (docs/design/asset-pipeline.md, section 4). The dispatcher doesn't have the verb yet. Every token is matched exactly
/// (ordinal).
/// </summary>
internal static class MetaCommandLine
{
    /// <summary>The verb's usage text, for <c>--help</c> and after a usage error.</summary>
    public const string Usage = $"""
        Usage: brutal-cook meta [--importer <id>] [--settings <json>] [--importers <assembly>]... <source-file>...

        meta     Create the sidecar of each <source-file> that has none, with default settings or the given ones
                 (shaders, whose importer creates none automatically, need --settings with their entry points).
              --importer <id>          The importer. Default: the one claiming the file's extension.
              --settings <json>        The settings object, checked against the importer's schema.
              --importers <assembly>   As for assets. Repeatable.
              --help                   Print this text and exit 0.

        {AssetsArguments.ExitCodes}
        """;

    /// <summary>Whether the arguments ask for help: <c>--help</c> anywhere but as an option's value.</summary>
    /// <param name="args">The arguments after <c>meta</c>.</param>
    /// <returns>True when an argument in an option's place is exactly <c>--help</c>.</returns>
    public static bool AsksForHelp(ReadOnlySpan<string> args) => AssetsArguments.AsksForHelp(args, TakesValue);

    /// <summary>Parses the arguments after <c>meta</c>. No path is resolved or looked at.</summary>
    /// <param name="args">
    /// The source files and the options of <see cref="Usage"/>, in any order. An option's value is the next argument,
    /// whatever that looks like. <c>--help</c> isn't one of them here: ask <see cref="AsksForHelp"/> first.
    /// </param>
    /// <param name="options">The parsed command line on success; otherwise null.</param>
    /// <param name="error">
    /// On failure, one sentence for the first mistake, on one line; otherwise null. It quotes at most 200 characters of an
    /// argument.
    /// </param>
    /// <returns>
    /// False for an unknown option (<c>--name=value</c> is one, and so is <c>--help</c>); an option without a value; an empty
    /// source file or value; <c>--importer</c> or <c>--settings</c> given twice; a <c>--settings</c> that isn't one JSON
    /// object, or has a comment, a trailing comma or more than 64 levels; and, once every argument is read, no source file.
    /// Whether a sidecar can hold the settings and the importer knows them is for later steps to say.
    /// </returns>
    public static bool TryParse(
        ReadOnlySpan<string> args,
        [NotNullWhen(true)] out MetaOptions? options,
        [NotNullWhen(false)] out string? error)
    {
        options = null;
        string? importer = null;
        string? settings = null;
        List<string> sources = [];
        List<string> importers = [];
        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            if (!TakesValue(name))
            {
                error = name.StartsWith('-') ? $"unknown option {AssetsArguments.Quote(name)}." : AssetsArguments.Add(sources, name, "a source file");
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
                    "--importer" => AssetsArguments.Set(ref importer, value, name),
                    "--settings" => AssetsArguments.Set(ref settings, value, name) ?? CheckSettings(value),
                    _ => AssetsArguments.Add(importers, value, name),
                };
            }

            if (error is not null)
            {
                return false;
            }
        }

        if (sources.Count == 0)
        {
            error = "no source file given.";
            return false;
        }

        options = new MetaOptions(sources, importer, settings, importers);
        error = null;
        return true;
    }

    private static bool TakesValue(string name) => name is "--importer" or "--settings" or "--importers";

    /// <summary>Checks that a text is one JSON object, for which the parser's own rules are the ones wanted.</summary>
    /// <returns>What is wrong, with the line where the mistake is; or null.</returns>
    private static string? CheckSettings(string text)
    {
        long line;
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return null;
            }

            // It is something else, from its first character on.
            ReadOnlySpan<char> blank = text.AsSpan(0, text.Length - text.AsSpan().TrimStart(" \t\r\n").Length);
            line = blank.Count('\n') + 1;
        }
        catch (JsonException exception)
        {
            line = (exception.LineNumber ?? 0) + 1;
        }
        catch (ArgumentException)
        {
            return $"--settings {AssetsArguments.Quote(text)} has half of a surrogate pair, which isn't text.";
        }

        return $"--settings {AssetsArguments.Quote(text)} must be one JSON object of at most 64 levels, without comments or trailing commas: see line {line}.";
    }
}
