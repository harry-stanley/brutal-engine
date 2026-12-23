using System;
using System.Text.Json;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

/// <summary>
/// Reads a user-bindings file (docs/design/input.md, section 5) for <see cref="UserBindings.FromJson"/>. The file is the
/// player's, so its size, its version and the number of its entries are checked before any entry becomes an object, and a
/// text from it reaches a message only through <see cref="InputMessageText.Quote"/>. Problems travel as in
/// <see cref="InputMapJson"/>, whose helpers it uses. Allocates; not used in a frame. Stateless and thread-safe.
/// </summary>
internal static class UserBindingsJson
{
    /// <summary>The largest file <see cref="Read"/> takes, in bytes: 1 MiB, a byte-order mark included.</summary>
    public const int MaxBytes = 1024 * 1024;

    /// <summary>The most entries a file has, those with an unknown control included.</summary>
    public const int MaxOverrides = 4096;

    /// <summary>The version of the format that <see cref="Read"/> reads and <see cref="UserBindingsJsonWriter"/> writes.</summary>
    public const int FormatVersion = 1;

    // Of a name or a path. At 6 characters for each when all are escaped, a message stays under 1,024.
    private const int MaxQuotedChars = 128;

    /// <summary>Reads the bindings.</summary>
    /// <param name="utf8Json">The file's bytes.</param>
    /// <returns>The bindings, or the first failure as <see cref="UserBindings.FromJson"/> documents.</returns>
    public static Result<UserBindings> Read(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.Length > MaxBytes)
        {
            return Error(ErrorKind.InvalidData, FormattableString.Invariant($"{utf8Json.Length} bytes, expected at most {MaxBytes}"));
        }

        ReadOnlySpan<byte> mark = "\uFEFF"u8;
        ReadOnlySpan<byte> json = utf8Json.StartsWith(mark) ? utf8Json[mark.Length..] : utf8Json;
        try
        {
            // On its own first: this reads the whole file but keeps nothing of it, so a newer or an endless one is refused
            // before its entries become objects.
            UserBindingsHead head = JsonSerializer.Deserialize(json, UserBindingsJsonContext.Default.UserBindingsHead)
                ?? throw InputMapJson.Problem("", "null, expected an object");
            int version = InputMapJson.Version(head.Version, FormatVersion);
            if (version > FormatVersion)
            {
                return Error(
                    ErrorKind.Unsupported, FormattableString.Invariant($"version {version}, written by a newer version of the game"));
            }

            if (head.Overrides > MaxOverrides)
            {
                return Error(
                    ErrorKind.InvalidData, FormattableString.Invariant($"{head.Overrides} overrides, expected at most {MaxOverrides}"));
            }

            // Not null: the version was read from an object.
            UserBindingsDocument file = JsonSerializer.Deserialize(json, UserBindingsJsonContext.Default.UserBindingsDocument)!;
            return new UserBindings(Name(file.Map, "map"), InputMapJson.Map(file.Overrides, "overrides", Entry));
        }
        catch (JsonException exception)
        {
            return Error(
                ErrorKind.InvalidData,
                InputMapJson.Describe(exception, "a repeated property, or a value of the wrong type", MaxQuotedChars));
        }
    }

    private static UserBindingsEntry Entry(BindingOverrideDocument entry, string path)
    {
        string action = Name(entry.Action, path + ".action");
        int binding = entry.Binding ?? throw InputMapJson.Problem(path + ".binding", "missing or null, expected a whole number");
        CompositePart part = entry.Part is null ? CompositePart.None : Part(entry.Part, path + ".part");
        if (!entry.HasControl)
        {
            throw InputMapJson.Problem(path + ".control", "missing, expected a control or null");
        }

        // A newer version of the game may know the control, so its text is kept and doesn't refuse the file.
        InputControl control = default;
        bool known = entry.Control is null || InputControl.TryParse(entry.Control, out control);
        return new(new(action, binding, part, control), known ? null : entry.Control);
    }

    private static string Name(string? name, string path) =>
        InputMapRules.IsName(InputMapJson.Required(name, path))
            ? name!
            : throw InputMapJson.Problem(path, $"'{Quote(name!)}' doesn't match {InputMapRules.NameGrammar}");

    // The value has to be a member, and the name has to come back out of it. So a number is refused whether it has a member
    // or not, and so are a list of names and white space.
    private static CompositePart Part(string name, string path) =>
        Enum.TryParse(name, out CompositePart part) && part != CompositePart.None && Enum.IsDefined(part) && part.ToString() == name
            ? part
            : throw InputMapJson.Problem(path, $"'{Quote(name)}', expected Negative, Positive, Up, Down, Left, Right, X or Y");

    private static string Quote(string text) => InputMessageText.Quote(text, MaxQuotedChars);

    private static EngineError Error(ErrorKind kind, string message) => new(kind, "user bindings JSON: " + message);
}
