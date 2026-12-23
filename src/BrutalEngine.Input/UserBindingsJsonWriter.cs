using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;

namespace BrutalEngine.Input;

/// <summary>
/// Writes a user-bindings file in its canonical form (docs/design/input.md, section 5) for
/// <see cref="UserBindings.ToJson"/>: the form <see cref="UserBindingsJson"/> reads, with one text for each content. The
/// layout, an entry to a line, is written here, because <c>Utf8JsonWriter</c> has none like it. Allocates; not used in a
/// frame. Stateless and thread-safe.
/// </summary>
internal static class UserBindingsJsonWriter
{
    /// <summary>Writes the bindings.</summary>
    /// <param name="bindings">The bindings.</param>
    /// <returns>The JSON as UTF-8, in a new array.</returns>
    public static byte[] Write(UserBindings bindings)
    {
        // The names go in as they are: their rule leaves no character that JSON escapes.
        CultureInfo invariant = CultureInfo.InvariantCulture;
        StringBuilder json = new();
        _ = json.Append(
            invariant,
            $"{{\n  \"version\": {UserBindingsJson.FormatVersion},\n  \"map\": \"{bindings.MapName}\",\n  \"overrides\": [");
        string separator = "\n";
        foreach (UserBindingsEntry entry in bindings.Entries)
        {
            BindingOverride item = entry.Override;
            _ = json.Append(invariant, $"{separator}    {{ \"action\": \"{item.Action}\", \"binding\": {item.Binding}");
            if (item.Part != CompositePart.None)
            {
                _ = json.Append(invariant, $", \"part\": \"{item.Part}\"");
            }

            _ = json.Append(invariant, $", \"control\": {Control(entry)} }}");
            separator = ",\n";
        }

        _ = json.Append(bindings.Entries.IsEmpty ? "]\n}" : "\n  ]\n}");
        return Encoding.UTF8.GetBytes(json.ToString());
    }

    // The relaxed encoder leaves a + or an é as it is: the file isn't put into a web page, and a player may read it.
    private static string Control(UserBindingsEntry entry)
    {
        InputControl control = entry.Override.Control;
        string? text = entry.UnknownControl ?? (control == default ? null : control.ToString());
        return text is null ? "null" : $"\"{JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(text)}\"";
    }
}
