using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Importers.Meta;

namespace BrutalEngine.Importers;

/// <summary>
/// The rules of an <see cref="ImporterInfo"/>, in one place for everything that takes one
/// (docs/design/asset-pipeline.md, section 2).
/// </summary>
internal static class ImporterInfoRules
{
    private const int MaxExtensions = 32;

    private const int MaxExtensionLength = 32;

    private const int MaxFingerprintLength = 256;

    /// <summary>Finds the first rule a declaration breaks, in the order of its properties.</summary>
    /// <param name="info">The declaration. Its properties can hold anything, <see langword="null"/> included.</param>
    /// <returns>
    /// The rule, naming the property and, for an extension, its index (<c>Extensions[2] must ...</c>); or
    /// <see langword="null"/> when the declaration follows them all.
    /// </returns>
    public static string? Check(ImporterInfo info) =>
        !AssetMeta.IsImporterId(info.Id) ? "Id must be " + AssetMeta.ImporterRule
        : info.Version < 1 ? Invariant($"Version must be at least 1, but it is {info.Version}")
        : info.SettingsVersion < 1 ? Invariant($"SettingsVersion must be at least 1, but it is {info.SettingsVersion}")
        : CheckExtensions(info.Extensions) is { } problem ? problem
        : info.MainKind.IsDefault ? "MainKind must be an asset kind, not default"
        : info.Fingerprint is not { Length: <= MaxFingerprintLength } || info.Fingerprint.Any(char.IsControl)
            ? Invariant($"Fingerprint must be text of at most {MaxFingerprintLength} characters, none of them a control character")
        : null;

    private static string? CheckExtensions(IReadOnlyList<string>? extensions)
    {
        if (extensions is not { Count: >= 1 and <= MaxExtensions })
        {
            return Invariant($"Extensions must have 1 to {MaxExtensions} entries, found {extensions?.Count ?? 0}");
        }

        Dictionary<string, int> seen = new(StringComparer.Ordinal);
        for (int i = 0; i < extensions.Count; i++)
        {
            string extension = extensions[i];
            string? rule = !IsExtension(extension)
                    ? Invariant($"be an extension: 2 to {MaxExtensionLength} characters, one or more parts of '.' followed by lower-case ASCII letters, digits, '_' or '-'")
                : extension.EndsWith(".meta", StringComparison.Ordinal) ? "not end in .meta, the extension of sidecars"
                : seen.TryAdd(extension, i) ? null
                : Invariant($"be unique, but Extensions[{seen[extension]}] is the same");
            if (rule is not null)
            {
                return Invariant($"Extensions[{i}] must {rule}");
            }
        }

        return null;
    }

    /// <summary>Whether <paramref name="extension"/> has 2 to 32 characters and matches <c>^(\.[a-z0-9_-]+)+$</c>.</summary>
    private static bool IsExtension(string? extension)
    {
        if (extension is not { Length: >= 2 and <= MaxExtensionLength } || extension[0] != '.' || extension[^1] == '.')
        {
            return false;
        }

        for (int i = 1; i < extension.Length; i++)
        {
            char c = extension[i];
            if (c == '.' ? extension[i - 1] == '.' : !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c is not ('_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);
}
