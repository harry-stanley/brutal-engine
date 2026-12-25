using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

/// <summary>The key bindings a player changed in one input map, which a game saves for the player and reads back.</summary>
/// <remarks>
/// <para>
/// Only data: it doesn't know the map, so an override may name an action, a binding or a part that the map doesn't have, or
/// a control that doesn't fit there. A new version of the game can have another map than the one the player saved for.
/// </para>
/// <para>
/// <see cref="InputService.GetUserBindings"/> takes them out of a service and <see cref="InputService.ApplyUserBindings"/> puts
/// them into one. <see cref="UserBindingsFile"/> does both with a file.
/// </para>
/// <para>Immutable and safe to use from any thread. There is nothing to dispose.</para>
/// </remarks>
public sealed class UserBindings
{
    private readonly UserBindingsEntry[] _entries;

    /// <summary>Makes bindings from entries that are known to be good. Allocates.</summary>
    /// <param name="mapName">The name of the map, by the rule for names (<see cref="InputMapRules.IsName"/>).</param>
    /// <param name="entries">
    /// The entries, whose action names keep that rule and whose controls have a text form. Kept: the caller gives it away.
    /// </param>
    internal UserBindings(string mapName, UserBindingsEntry[] entries)
    {
        _entries = entries;
        MapName = mapName;

        // The compiler's read-only list, which never hands out its array.
        Overrides = [.. entries.Where(entry => entry.UnknownControl is null).Select(entry => entry.Override)];
    }

    /// <summary>The name of the input map that the bindings are for. Doesn't allocate.</summary>
    public string MapName { get; }

    /// <summary>
    /// What the player changed, in the order of the file, or as <see cref="InputService.GetUserBindings"/> gives it. Doesn't
    /// allocate, and no cast can write to it.
    /// </summary>
    /// <remarks>
    /// An entry whose control this version of the game doesn't know, such as one of a device that a newer version supports,
    /// isn't in the list, and nothing else here tells that there is one, but <see cref="ToJson"/> writes it. Two entries for the same place are both in it.
    /// </remarks>
    public IReadOnlyList<BindingOverride> Overrides { get; }

    /// <summary>Every entry of the file, in its order: <see cref="Overrides"/> and those with an unknown control.</summary>
    internal ReadOnlySpan<UserBindingsEntry> Entries => _entries;

    /// <summary>Reads the bindings of a player from a file's JSON, which may be damaged or from another version of the game.</summary>
    /// <remarks>
    /// <para>
    /// The root is an object with <c>version</c> (1), <c>map</c>, the map's name, and <c>overrides</c>, a list that may be
    /// left out. Each entry has <c>action</c>, <c>binding</c>, <c>part</c> and <c>control</c>, the properties of a
    /// <see cref="BindingOverride"/>, in any order. A <c>part</c> is the name of a <see cref="CompositePart"/>, in its exact
    /// spelling, and is left out for a simple binding. A <c>control</c> is its text form (<see cref="InputControl.TryParse"/>), or
    /// <see langword="null"/> for none.
    /// </para>
    /// <para>
    /// Read all the same: a property that the format doesn't have, which is dropped, a name with bytes that aren't UTF-8
    /// included; any <see cref="int"/>, written as a whole number, as <c>binding</c>; two entries for the same place; and a
    /// text that isn't a control's, whose entry is kept for <see cref="ToJson"/> but isn't in <see cref="Overrides"/>. A UTF-8
    /// byte-order mark is skipped, since some editors write one.
    /// </para>
    /// <para>The failures, in the order they are checked, <see cref="ErrorKind.InvalidData"/> unless stated:</para>
    /// <list type="number">
    /// <item><description>More than 1 MiB, a byte-order mark included, before anything is parsed.</description></item>
    /// <item><description>
    /// Malformed JSON anywhere (a comment and a trailing comma included), nesting deeper than 32 objects and arrays, a root
    /// that isn't an object or has a property name with an escaped lone surrogate (<c>"\ud800"</c>), or a second
    /// <c>version</c> or <c>overrides</c>.
    /// </description></item>
    /// <item><description>
    /// <c>version</c> missing, below 1 or not an <see cref="int"/> written as a whole number; a higher one is
    /// <see cref="ErrorKind.Unsupported"/>, whatever else the file holds.
    /// </description></item>
    /// <item><description>More than 4,096 overrides, those with an unknown control included, before any is read.</description></item>
    /// <item><description>
    /// A property of the format that is there twice, has a value of the wrong JSON type or a string that isn't valid text, or
    /// an entry's property name with an escaped lone surrogate.
    /// </description></item>
    /// <item><description>
    /// Entry by entry, after the map's name: <c>map</c>, <c>action</c>, <c>binding</c> or <c>control</c> missing, a name that
    /// doesn't match <c>[a-z0-9][a-z0-9._-]{0,63}</c>, an unknown <c>part</c>, or <see langword="null"/> as an entry.
    /// </description></item>
    /// </list>
    /// <para>
    /// The message starts with <c>user bindings JSON: </c>, then names the place where it has one, then the problem, for example
    /// <c>user bindings JSON: overrides[2].part: 'up', expected Negative, Positive, Up, Down, Left, Right, X or Y</c>. A
    /// failure of the second or fifth item, but for a root of <see langword="null"/>, also has the position where the parser
    /// stopped, as <see cref="InputMap.FromJson"/> gives it; columns are counted after a byte-order mark. A text from the file
    /// is quoted up to its 128th character, with control characters escaped, so a message has fewer than 1,024 characters.
    /// </para>
    /// <para>
    /// Safe to call from any thread. Never throws because of the input. Reads through source-generated metadata, not
    /// reflection, so it works under NativeAOT. Allocates.
    /// </para>
    /// </remarks>
    /// <param name="utf8Json">The file's bytes. Not kept.</param>
    /// <returns>The bindings, or an error naming the first failure.</returns>
    public static Result<UserBindings> FromJson(ReadOnlySpan<byte> utf8Json) => UserBindingsJson.Read(utf8Json);

    /// <summary>
    /// Writes the bindings as JSON in the form <see cref="FromJson"/> reads. The same content gives the same bytes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Indented by 2 spaces, with an entry to a line, <c>\n</c> line breaks, none after the last bracket, and no byte-order
    /// mark. <c>version</c> comes first, then <c>map</c> and <c>overrides</c>, which is there even when it is empty. An
    /// entry has <c>action</c>, <c>binding</c>, <c>part</c> unless it is <see cref="CompositePart.None"/>, and
    /// <c>control</c>, which is <see langword="null"/> for none. A control's text is escaped by
    /// <see cref="System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping"/>, which leaves a <c>+</c> or an
    /// <c>é</c> readable.
    /// </para>
    /// <para>
    /// The entries keep the order of the file or the service they are from. Those with a control this version doesn't know are
    /// among them, in their places and with the same text, so a player who goes back to a newer version keeps them. A known
    /// control is written in its usual spelling (<see cref="InputControl.ToString"/>), and a property the format doesn't
    /// have is gone.
    /// </para>
    /// <para>
    /// <see cref="FromJson"/> reads the result back with the same content, unless it is over a limit there: unknown controls with
    /// very long texts can take it over 1 MiB, and <see cref="InputService.GetUserBindings"/> can have more than 4,096 entries.
    /// Safe to call from any thread. Allocates.
    /// </para>
    /// </remarks>
    /// <returns>The JSON as UTF-8, in a new array on each call.</returns>
    public byte[] ToJson() => UserBindingsJsonWriter.Write(this);

    /// <summary><see cref="ToJson"/>, unless <see cref="FromJson"/> would refuse the result.</summary>
    /// <returns>
    /// The JSON, or <see cref="ErrorKind.InvalidData"/> for more than 4,096 entries or more than 1 MiB of JSON.
    /// </returns>
    internal Result<byte[]> ToReadableJson()
    {
        if (_entries.Length > UserBindingsJson.MaxOverrides)
        {
            return TooMuch($"{_entries.Length} overrides, expected at most {UserBindingsJson.MaxOverrides}");
        }

        byte[] json = ToJson();
        return json.Length > UserBindingsJson.MaxBytes
            ? TooMuch($"{json.Length} bytes of JSON, expected at most {UserBindingsJson.MaxBytes}")
            : json;
    }

    private EngineError TooMuch(FormattableString problem) =>
        new(ErrorKind.InvalidData, $"user bindings of input map '{MapName}': {FormattableString.Invariant(problem)}");
}

/// <summary>An entry of a user-bindings file. An immutable value, safe to use from any thread.</summary>
/// <param name="Override">The override. Its control is <c>default</c> when <paramref name="UnknownControl"/> is set.</param>
/// <param name="UnknownControl">The control's text when it isn't one this version knows, or <see langword="null"/>.</param>
internal readonly record struct UserBindingsEntry(BindingOverride Override, string? UnknownControl);
