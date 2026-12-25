using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

/// <summary>An input map: a checked, immutable copy of an <see cref="InputMapDefinition"/>.</summary>
/// <remarks>
/// <para>
/// <see cref="Create"/> copies the definition and checks it, and <see cref="FromJson"/> reads one from a file and does
/// the same. A map holds only what passed the checks, and nothing changes it afterwards.
/// </para>
/// <para>
/// Immutable and safe to use from any thread. <see cref="Create"/> allocates (the copied definition, the tables its
/// checks use and the JSON it hashes) and so do <see cref="FromJson"/> and <see cref="ToJson"/>, so none of them runs in
/// a frame; no other member allocates.
/// </para>
/// </remarks>
public sealed class InputMap
{
    private readonly byte[] _contentHash;

    private InputMap(InputMapDefinition definition, int actionCount, byte[] contentHash)
    {
        Definition = definition;
        ActionCount = actionCount;
        _contentHash = contentHash;
    }

    /// <summary>
    /// The definition the map was created from, as copied by <see cref="Create"/>: every list in it is a read-only copy
    /// the map owns, so changing the lists given to <see cref="Create"/> doesn't change it, and writing to a list
    /// through a cast to <see cref="IList{T}"/> throws <see cref="NotSupportedException"/>.
    /// </summary>
    public InputMapDefinition Definition { get; }

    /// <summary>The map's name, <see cref="InputMapDefinition.Name"/> of <see cref="Definition"/>.</summary>
    public string Name => Definition.Name;

    /// <summary>The number of actions in the map, across all its contexts: 0 to 4,096.</summary>
    public int ActionCount { get; }

    /// <summary>
    /// The SHA-256 hash of the bytes <see cref="ToJson"/> returns, 32 bytes: it identifies the map's content. Computed
    /// once, by <see cref="Create"/>.
    /// </summary>
    /// <remarks>
    /// Maps with the same content have the same hash on every machine, whether they were created in code or read from a
    /// file, and whatever the file's layout.
    /// </remarks>
    public ReadOnlySpan<byte> ContentHash => _contentHash;

    /// <summary>
    /// Copies a definition and checks the rules of the map, its actions and their bindings, creating a map from the copy.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The definition records are immutable, but the lists they hold may not be, so the copy is a new definition whose
    /// every list (the contexts, each context's actions, each action's bindings and processors, each binding's parts,
    /// modifiers and processors) is a read-only copy the map owns; every other property is kept as given.
    /// </para>
    /// <para>
    /// The rules, checked in this order so the first failure is always the same one: the map's name; 1 to 64
    /// contexts; at most 4,096 actions across all contexts; then context by context, its name and that no earlier
    /// context has it, followed by its actions one by one, each action's name, that no earlier action in the map, in
    /// any context, has it, and the action's own rules below. Names (the map's, each context's and each action's) match
    /// <c>[a-z0-9][a-z0-9._-]{0,63}</c>. A context and an action, or the map and either, may share a name.
    /// </para>
    /// <para>
    /// An action's own rules, each checked over the whole action before the next: at most 16 bindings; at most 4
    /// modifiers in each binding; at most 8 processors in the action's list, then in each binding's;
    /// <see cref="InputActionDefinition.PressThreshold"/> above 0 and at most 1, whatever the action's kind;
    /// <see cref="InputActionDefinition.KeyRepeat"/> on a <see cref="ActionKind.Button"/> only; a defined
    /// <see cref="ActionKind"/>; and bindings that kind takes. A <see cref="ActionKind.Button"/> takes simple bindings of
    /// button-like controls (<see cref="InputControl.IsButtonLike"/>), an <see cref="ActionKind.Axis1D"/> simple bindings and
    /// <see cref="CompositeKind.Axis1D"/> composites, and an <see cref="ActionKind.Axis2D"/>
    /// <see cref="CompositeKind.Axis2D"/> and <see cref="CompositeKind.Vector2"/> composites.
    /// </para>
    /// <para>
    /// Then the structure of its bindings, each rule again checked over every binding before the next.
    /// <see cref="InputBinding.Control"/> is <c>default</c> exactly when <see cref="InputBinding.Composite"/> isn't
    /// <see cref="CompositeKind.None"/>. A composite has each part of its kind exactly once, in any order, and no
    /// other; a simple binding has no parts. The parts of an <see cref="CompositeKind.Axis1D"/> or
    /// <see cref="CompositeKind.Axis2D"/> are button-like. Those of a <see cref="CompositeKind.Vector2"/> aren't, and
    /// are all delta controls (<see cref="InputControl.IsDelta"/>) or all level controls
    /// (<see cref="ControlKind.MousePosition"/>); a part of kind <see cref="ControlKind.None"/> or an undefined one is
    /// left to the next rule. Every control (a simple binding's own, then the parts', then the modifiers) has a defined
    /// kind other than <see cref="ControlKind.None"/> and a code in the kind's range, as the <see cref="InputControl"/>
    /// factories make it. Modifiers are button-like.
    /// </para>
    /// <para>
    /// Last, the processors, the action's and then each binding's: first that every kind is defined and not
    /// <see cref="ProcessorKind.None"/>, then that the arguments are ones an <see cref="InputProcessor"/> factory makes: a
    /// dead zone's <c>0 &lt;= lower &lt; upper &lt;= 1</c>, a scale's finite, an invert's 0 or 1 and a normalize's both 0.
    /// </para>
    /// <para>
    /// After all of these, the map as a whole: what <see cref="ToJson"/> would write is at most 1 MiB, the most that
    /// <see cref="FromJson"/> reads. Only a map with hundreds of actions, or many processors, comes near it.
    /// </para>
    /// <para>
    /// A failure's message starts with the map and where the rule failed (down to the index of a binding, and of a part,
    /// modifier or processor), then names the rule, for example
    /// <c>input map 'player': context 'gameplay' action 3: name 'Jump' doesn't match [a-z0-9][a-z0-9._-]{0,63}</c>,
    /// <c>input map 'player': context 'gameplay' action 3 binding 0: 5 modifiers, expected at most 4</c> or
    /// <c>input map 'player': context 'gameplay' action 3 binding 2 part 1: Up part, expected each of X, Y once</c>. A
    /// refused name is quoted up to its 256th character, then <c>...</c>, with control characters and lone surrogates
    /// written as <c>\uXXXX</c>.
    /// </para>
    /// </remarks>
    /// <param name="definition">The definition. Not changed, and not kept.</param>
    /// <returns>The map, or an <see cref="ErrorKind.InvalidData"/> error naming the first rule that failed.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="definition"/>, one of its names or lists, or a context, action or binding in a list is
    /// <see langword="null"/>. Checked before any rule.
    /// </exception>
    public static Result<InputMap> Create(InputMapDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        InputMapDefinition copy = InputMapCopy.Copy(definition, out int actionCount);
        if (InputMapRules.FirstError(copy, actionCount) is { } error)
        {
            return error;
        }

        byte[] json = InputMapJsonWriter.Write(copy);
        if (json.Length > InputMapJson.MaxBytes)
        {
            return new EngineError(
                ErrorKind.InvalidData,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"input map '{copy.Name}': {json.Length} bytes of canonical JSON, expected at most {InputMapJson.MaxBytes}"));
        }

        return new InputMap(copy, actionCount, SHA256.HashData(json));
    }

    /// <summary>Reads an input map from its JSON form, the input-map asset, and checks it as <see cref="Create"/> does.</summary>
    /// <remarks>
    /// <para>
    /// The root is an object with <c>version</c> (1), <c>name</c> and <c>contexts</c>. Each object in it holds the
    /// properties of its definition record under their camelCase names, in any order, and a property left out has the
    /// record's default. Only <c>version</c>, the names, an action's or a processor's <c>kind</c> and a processor's arguments must be
    /// there. The kinds are <c>button</c>, <c>axis1d</c> and <c>axis2d</c>. A control is its text form
    /// (<see cref="InputControl.TryParse"/>). A binding has either a <c>control</c>, or a <c>composite</c> (<c>axis1d</c>,
    /// <c>axis2d</c> or <c>vector2</c>) and its parts, each a property named after its <see cref="CompositePart"/>
    /// (<c>negative</c> to <c>y</c>); the map has them in that enum's order. The processors are
    /// <c>{"kind": "deadzone", "lower", "upper"}</c>, <c>{"kind": "scale", "x", "y"}</c>,
    /// <c>{"kind": "invert", "x", "y"}</c> with <c>true</c> or <c>false</c>, and <c>{"kind": "normalize"}</c>. A number is
    /// read as the nearest <see cref="float"/>, an infinity when it's too large for one.
    /// </para>
    /// <para>The failures, in the order they are checked, <see cref="ErrorKind.InvalidData"/> unless stated:</para>
    /// <list type="number">
    /// <item><description>More than 1 MiB, before anything is parsed.</description></item>
    /// <item><description>
    /// Malformed JSON anywhere (a byte-order mark, a comment and a trailing comma included), nesting deeper than 32 objects
    /// and arrays, a root that isn't an object or has a property name with an escaped lone surrogate, or a second
    /// <c>version</c>.
    /// </description></item>
    /// <item><description>
    /// <c>version</c> missing, below 1 or not an <see cref="int"/> written as a whole number; a higher one is
    /// <see cref="ErrorKind.Unsupported"/>, whatever else the map holds.
    /// </description></item>
    /// <item><description>
    /// An unknown property (names are case-sensitive), a repeated one, a value of the wrong JSON type,
    /// <see langword="null"/> included, or a name or string that isn't valid text.
    /// </description></item>
    /// <item><description>
    /// A missing name, kind or argument, an unknown kind, a <see langword="null"/> in a list, a text that isn't a
    /// control's, a binding with both or neither of <c>control</c> and <c>composite</c>, a part beside a <c>control</c>, or
    /// an argument of another kind of processor or of the wrong JSON type.
    /// </description></item>
    /// <item><description>
    /// A rule of <see cref="Create"/>, with the error it returns. The last one measures the map as <see cref="ToJson"/>
    /// writes it, so it can refuse a file below 1 MiB that was written without line breaks and indentation.
    /// </description></item>
    /// </list>
    /// <para>
    /// The message of a failure before the last starts with <c>input map JSON: </c>, then names the JSON path where it has
    /// one, then the problem, for example
    /// <c>input map JSON: contexts[0].actions[1].bindings[0].up: 'key:Up arrow', expected a control such as key:Space</c>.
    /// A failure of the second or fourth item, but for a root of <see langword="null"/>, also has the position where the
    /// parser stopped, as in <c>(line 3, column 14)</c>: at the bad character, just past the refused name or value or, for
    /// an object or array where another type is expected, just past its opening bracket. Both count from 1, columns in
    /// bytes. A path and any other text from the file is quoted as <see cref="Create"/> quotes a name.
    /// </para>
    /// <para>
    /// Pure and safe to call from any thread. Never throws because of the input. Reads through source-generated metadata,
    /// not reflection, so it works under NativeAOT. Allocates.
    /// </para>
    /// </remarks>
    /// <param name="utf8Json">The input map as UTF-8 JSON, without a byte-order mark. Not kept.</param>
    /// <returns>The map, or an error naming the first failure.</returns>
    public static Result<InputMap> FromJson(ReadOnlySpan<byte> utf8Json)
    {
        Result<InputMapDefinition> definition = InputMapJson.Read(utf8Json);
        return definition.IsSuccess ? Create(definition.Value) : definition.Error;
    }

    /// <summary>
    /// Writes the map as JSON in its canonical form: maps with the same content give the same bytes, on every machine.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The format is the one <see cref="FromJson"/> reads, indented by 2 spaces, with <c>\n</c> line breaks, none after
    /// the last bracket, and no byte-order mark. <c>version</c> comes first, then each object's properties in the order
    /// its definition record declares them, with a composite's parts in the order of <see cref="CompositePart"/>, whatever
    /// their order in <see cref="Definition"/>. A property at its default is left out, but a processor always has all its
    /// arguments. A number is the shortest that reads back as the same <see cref="float"/>, and <c>-0</c>, which equals 0,
    /// is written as <c>0</c>. A character of a control's text that isn't ASCII, or is one of
    /// <c>" ' &amp; + &lt; &gt; `</c>, is written as <c>\uXXXX</c>, and a <c>\</c> as <c>\\</c>.
    /// </para>
    /// <para>
    /// <see cref="FromJson"/> reads the result back as a map with the same content and the same bytes. It is at most 1 MiB:
    /// <see cref="Create"/> refuses a larger map.
    /// </para>
    /// <para>Safe to call from any thread. Allocates.</para>
    /// </remarks>
    /// <returns>The JSON as UTF-8, in a new array on each call.</returns>
    public byte[] ToJson() => InputMapJsonWriter.Write(Definition);
}
