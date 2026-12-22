using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers.Meta;

/// <summary>
/// A source asset's <c>.meta</c> sidecar (<c>hero.png.meta</c> beside <c>hero.png</c>): the importer that cooks the
/// source, that importer's settings, and the ids of the assets the source cooks to.
/// </summary>
/// <remarks>
/// <para>
/// The sidecar format is described in <c>docs/design/asset-pipeline.md</c>, section 1. Sidecars are committed source
/// files, written only by the importer library.
/// </para>
/// <para>
/// An instance as returned by <see cref="Read(ReadOnlySpan{byte}, VfsPath)"/> is immutable and safe to read from any
/// thread: its <see cref="Assets"/> list is read-only and its <see cref="Settings"/> bytes are a copy no caller has.
/// <see cref="CreateNew"/>'s are too. <see cref="WithAssets"/> and <see cref="WithSettings"/> check and copy what they are given and share the rest with the
/// instance they are called on, so what they return is immutable when that instance is. An instance built with an object
/// initialiser holds whatever values, list and memory the caller passed, unchecked until <see cref="ToJson"/>.
/// </para>
/// <para>
/// Equality is the compiler-generated record equality: <see cref="Settings"/> and <see cref="Assets"/> compare by
/// reference, not by content, so two reads of one file aren't equal. To compare contents, compare what
/// <see cref="ToJson"/> gives.
/// </para>
/// </remarks>
public sealed record AssetMeta
{
    /// <summary>Gets the id of the importer that cooks the source, for example <c>aseprite</c>.</summary>
    /// <value>The <c>importer</c> property of the sidecar.</value>
    public required string Importer { get; init; }

    /// <summary>Gets the version of the importer's settings schema that <see cref="Settings"/> follows.</summary>
    /// <value>The <c>settingsVersion</c> property of the sidecar.</value>
    public required int SettingsVersion { get; init; }

    /// <summary>Gets the importer's settings: the sidecar's <c>settings</c> object as UTF-8 JSON.</summary>
    /// <value>
    /// The settings object's JSON text as it was read, or as <see cref="WithSettings"/> was given it; <c>{}</c> from
    /// <see cref="CreateNew"/>. From each, the memory is a copy that never changes.
    /// </value>
    public required ReadOnlyMemory<byte> Settings { get; init; }

    /// <summary>Gets how the source's cooked assets are compressed in a pack.</summary>
    /// <value>
    /// The <c>compression</c> property of the sidecar; <see cref="AssetCompression.Auto"/>, the default, when it has none.
    /// </value>
    public AssetCompression Compression { get; init; }

    /// <summary>Gets the assets the source cooks to.</summary>
    /// <value>
    /// The <c>assets</c> list of the sidecar, the main asset (name <c>""</c>) first. As returned by
    /// <see cref="Read(ReadOnlySpan{byte}, VfsPath)"/> or set by <see cref="WithAssets"/>, it has 1 to 1,024 entries, the
    /// others in ordinal order of their names, and no two have the same name or id.
    /// </value>
    public required IReadOnlyList<AssetMetaEntry> Assets { get; init; }

    /// <summary>The largest sidecar <see cref="Read(ReadOnlySpan{byte}, VfsPath)"/> accepts, in bytes: 1 MiB.</summary>
    internal const int MaxBytes = 1024 * 1024;

    /// <summary>The deepest nesting <see cref="Read(ReadOnlySpan{byte}, VfsPath)"/> accepts: 32 objects or arrays, the root object included.</summary>
    internal const int MaxDepth = 32;

    /// <summary>
    /// The longest property name or string value <see cref="Read(ReadOnlySpan{byte}, VfsPath)"/> accepts, in bytes as
    /// the file writes it between its quotes.
    /// </summary>
    internal const int MaxStringBytes = 1024;

    /// <summary>The most <c>assets</c> entries <see cref="Read(ReadOnlySpan{byte}, VfsPath)"/> accepts.</summary>
    internal const int MaxAssets = 1024;

    /// <summary>The sidecar format version this reader understands.</summary>
    internal const int FormatVersion = 1;

    /// <summary>Reads a <c>.meta</c> sidecar and checks it against the property table of the note's section 1.</summary>
    /// <param name="utf8Json">The sidecar's bytes: UTF-8 JSON without a byte-order mark.</param>
    /// <param name="path">The sidecar's path. Only used to name the file in error messages.</param>
    /// <returns>
    /// <para>The sidecar, or a failure whose message is <c>&lt;path&gt;: &lt;problem&gt; (line L, column C)</c>: the path, the
    /// problem in the importer's words naming the property, and the 1-based line and column (columns count bytes) of the
    /// offending token. That is the property's value (the second one for a repeated property), the string itself inside
    /// <c>settings</c>, the name itself when it is unknown, too long or isn't text, the object's <c>{</c> when a property
    /// is missing, the <c>[</c> of an empty <c>assets</c>, and the 1,025th entry of one with too many. The size limit has
    /// no position.
    /// The name of an unknown or repeated property, or of the one that holds a string that is too long (for a string in
    /// an array, the property that holds the array), is quoted as the file writes it, escapes included, and cut to 64
    /// bytes. In it, a character that could break the message's line or reorder its text (U+007F to U+009F, U+2028,
    /// U+2029, U+202A to U+202E and U+2066 to U+2069) is written as <c>\uXXXX</c>, and an empty name as <c>""</c>. A name
    /// that is too long or isn't text isn't quoted, and nor is a string that is too long. The failures, in the order they
    /// are checked (<see cref="ErrorKind.InvalidData"/> unless stated):</para>
    /// <list type="number">
    /// <item><description>
    /// Before anything is parsed: more than 1 MiB, then a leading UTF-8 byte-order mark.
    /// </description></item>
    /// <item><description>
    /// While the whole input is read once, the first of these reached, and at one token the first in this order:
    /// malformed JSON; a root that isn't an object; a property name longer than 1,024 bytes; a property name that isn't
    /// valid Unicode text; a property that appears twice in one object; a <c>version</c> that isn't a JSON integer or
    /// doesn't fit an <see cref="int"/>; a string value longer than 1,024 bytes; or nesting deeper than 32 objects or
    /// arrays. Names and strings are checked at any depth, <c>settings</c> included, and their bytes are counted as the
    /// file writes them between the quotes, escapes included.
    /// </description></item>
    /// <item><description>
    /// <c>version</c> missing, below 1, or above 1 (<see cref="ErrorKind.Unsupported"/>). This comes before the other
    /// properties, wherever <c>version</c> is, so a newer sidecar whose other properties this reader doesn't know is
    /// reported as newer.
    /// </description></item>
    /// <item><description>
    /// The other properties, in document order: an unknown top-level property; <c>importer</c> not a string matching
    /// <c>^[a-z][a-z0-9-]{0,31}$</c>; <c>settingsVersion</c> not a JSON integer from 1 to <see cref="int.MaxValue"/>
    /// (<c>1.0</c> and <c>"1"</c> included); <c>settings</c> not an object, or holding a string, at any depth, that isn't
    /// valid Unicode text; <c>compression</c>, when present, not exactly <c>auto</c>, <c>none</c>, <c>deflate</c> or
    /// <c>brotli</c>; or <c>assets</c> not an array or breaking an entry rule (below). A JSON <c>null</c> is never a value
    /// of these properties.
    /// </description></item>
    /// <item><description>
    /// The first missing of <c>importer</c>, <c>settingsVersion</c>, <c>settings</c> and <c>assets</c>.
    /// </description></item>
    /// </list>
    /// <para>The entry rules of <c>assets</c>, checked one whole entry after another, are in this order (messages name the
    /// entry by its 0-based index, as in <c>assets[3].name</c>):</para>
    /// <list type="number">
    /// <item><description>
    /// An empty list; or a 1,025th entry, found after the 1,024 before it are checked and before it is looked at itself.
    /// </description></item>
    /// <item><description>An entry that isn't an object.</description></item>
    /// <item><description>
    /// The entry's properties, in document order. One other than <c>name</c>, <c>id</c> and <c>kind</c>. A <c>name</c>
    /// that isn't a string of valid Unicode text; in the first entry, isn't <c>""</c>; in a later one, doesn't match
    /// <c>^[a-z0-9][a-z0-9._-]{0,63}$</c>, then equals the name of the entry before it or doesn't come after that name in
    /// ordinal order (<see cref="string.CompareOrdinal(string, string)"/>). An <c>id</c> that isn't an
    /// <see cref="AssetId"/> text form, then is the id of an earlier entry, in either letter case. A <c>kind</c> that
    /// isn't an <see cref="AssetKind"/> code.
    /// </description></item>
    /// <item><description>The first missing of <c>name</c>, <c>id</c> and <c>kind</c>.</description></item>
    /// </list>
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <c>default(VfsPath)</c>.</exception>
    /// <remarks>
    /// <para>
    /// Not checked here: whether the importer is in the registry, the settings version against the importer's, the
    /// settings against the importer's schema, unknown properties inside <c>settings</c>, and each entry's kind against
    /// the asset the importer produces.
    /// </para>
    /// <para>
    /// Deserialisation goes through source-generated metadata, never reflection, so it works under NativeAOT. Safe to
    /// call from any thread. Allocates the result, a JSON document for the settings and, while checking, the names and
    /// strings it reads and a table of the ids.
    /// </para>
    /// </remarks>
    public static Result<AssetMeta> Read(ReadOnlySpan<byte> utf8Json, VfsPath path) => Read(utf8Json, path, out _);

    /// <summary>
    /// Reads a sidecar as <see cref="Read(ReadOnlySpan{byte}, VfsPath)"/> does and gives its failure as a diagnostic,
    /// for the import seam.
    /// </summary>
    /// <param name="utf8Json">The sidecar's bytes.</param>
    /// <param name="path">The sidecar's path: the diagnostic's <see cref="ImportDiagnostic.File"/>.</param>
    /// <param name="diagnostic">
    /// <c>default</c> on success. On failure: <see cref="DiagnosticSeverity.Error"/>, code <c>BEC1002</c> (a malformed
    /// sidecar) or <c>BEC1006</c> (a newer version, <see cref="ErrorKind.Unsupported"/>), the problem as
    /// <see cref="ImportDiagnostic.Message"/>, and its line and column (0 for the size limit). The failure's message is
    /// this diagnostic as text.
    /// </param>
    /// <returns>The sidecar, or the failure.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <c>default(VfsPath)</c>.</exception>
    internal static Result<AssetMeta> Read(ReadOnlySpan<byte> utf8Json, VfsPath path, out ImportDiagnostic diagnostic)
    {
        if (path.IsDefault)
        {
            throw new ArgumentException("The sidecar path is default(VfsPath); pass the path the bytes were read from.", nameof(path));
        }

        if (Diagnose(utf8Json, settingsAlone: false) is { } found)
        {
            diagnostic = found with { File = path };
            ErrorKind kind = found.Code == NewerVersionCode ? ErrorKind.Unsupported : ErrorKind.InvalidData;
            return new Result<AssetMeta>(new EngineError(kind, $"{path}: {WithPosition(found)}"));
        }

        diagnostic = default;

        // Diagnose has proved the shape the document type declares, and that its names and strings are text, so this
        // neither fails nor returns null.
        MetaDocument document = JsonSerializer.Deserialize(utf8Json, MetaJsonContext.Default.MetaDocument)!;
        return new Result<AssetMeta>(FromDocument(document));
    }

    /// <summary>Makes the sidecar of a source that has none yet: an importer's defaults and a new id.</summary>
    /// <param name="importer">The declaration of the importer that will cook the source.</param>
    /// <returns>
    /// A sidecar with the importer's <see cref="ImporterInfo.Id"/> and <see cref="ImporterInfo.SettingsVersion"/>,
    /// <c>{}</c> as its <see cref="Settings"/>, which leaves every setting at its default,
    /// <see cref="AssetCompression.Auto"/>, and one entry: the main asset, named <c>""</c>, with a new random id
    /// (<see cref="AssetId.NewId"/>) on every call and the importer's <see cref="ImporterInfo.MainKind"/>.
    /// <see cref="ToJson"/> can always write it.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="importer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="importer"/> breaks a rule in the descriptions of its properties. The message is the first broken
    /// rule, in the order <see cref="ImporterInfo.Id"/>, <see cref="ImporterInfo.Version"/>,
    /// <see cref="ImporterInfo.SettingsVersion"/>, <see cref="ImporterInfo.Extensions"/>,
    /// <see cref="ImporterInfo.MainKind"/> and <see cref="ImporterInfo.Fingerprint"/>.
    /// </exception>
    /// <remarks>
    /// <see cref="ImporterInfo.CreatesMetaAutomatically"/> isn't looked at: whether to create a sidecar is the caller's
    /// decision. Safe to call from any thread. Allocates the result and what checking the declaration takes.
    /// </remarks>
    public static AssetMeta CreateNew(ImporterInfo importer)
    {
        ArgumentNullException.ThrowIfNull(importer);
        return ImporterInfoRules.Check(importer) is { } brokenRule
            ? throw new ArgumentException(brokenRule, nameof(importer))
            : new AssetMeta
            {
                Importer = importer.Id,
                SettingsVersion = importer.SettingsVersion,
                Settings = "{}"u8.ToArray(),
                Assets = [new AssetMetaEntry(string.Empty, AssetId.NewId(), importer.MainKind)],
            };
    }

    /// <summary>Gives this sidecar with other assets, as after an import that found new outputs.</summary>
    /// <param name="assets">
    /// The new list, copied. It follows the rules of a sidecar's <c>assets</c>: 1 to 1,024 entries; the first named
    /// <c>""</c>, the others by names that match <c>^[a-z0-9][a-z0-9._-]{0,63}$</c>, in strictly ascending ordinal order;
    /// no id twice; and no default id or kind.
    /// </param>
    /// <returns>A new instance with the copy as its <see cref="Assets"/>. Everything else is this instance's.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="assets"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="assets"/> breaks a rule. The count is checked first; then the message names the first bad entry by
    /// its index and, in the order name, id and kind, its first bad property (<c>assets[2].id must be unique, but
    /// assets[0] has the same id</c>).
    /// </exception>
    /// <remarks>Safe to call from any thread while nothing changes the list. Allocates the instance, the copy and a table of the ids.</remarks>
    public AssetMeta WithAssets(IReadOnlyList<AssetMetaEntry> assets)
    {
        ArgumentNullException.ThrowIfNull(assets);
        IReadOnlyList<AssetMetaEntry> copy = [.. assets];
        if (copy.Count is 0 or > MaxAssets)
        {
            throw new ArgumentException(EntryCountRule(Invariant($"{copy.Count}")), nameof(assets));
        }

        string previousName = string.Empty;
        Dictionary<AssetId, int> ids = [];
        for (int i = 0; i < copy.Count; i++)
        {
            (string name, AssetId id, AssetKind kind) = copy[i];
            (string property, string? expected) = ExpectedName(name, i, previousName) is { } nameRule ? ("name", nameRule)
                : ExpectedId(id, i, ids) is { } idRule ? ("id", idRule)
                : ("kind", ExpectedKind(kind));
            if (expected is not null)
            {
                throw new ArgumentException(Invariant($"assets[{i}].{property} must be {expected}"), nameof(assets));
            }

            previousName = name;
        }

        return this with { Assets = copy };
    }

    /// <summary>Gives this sidecar with other settings, as after an edit in the inspector.</summary>
    /// <param name="settingsVersion">The version of the importer's settings schema the settings follow, from 1.</param>
    /// <param name="settings">
    /// The new settings, copied: one JSON object as UTF-8, in any layout. Pass them as the importer normalises them: its
    /// schema isn't checked here.
    /// </param>
    /// <returns>
    /// A new instance with <paramref name="settingsVersion"/> and the copy as its <see cref="Settings"/>. Everything else
    /// is this instance's.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="settingsVersion"/> is below 1. This is checked first.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="settings"/> are something <see cref="Read(ReadOnlySpan{byte}, VfsPath)"/> would refuse as a
    /// sidecar's settings: malformed JSON, a value that isn't an object, a name twice in one object, a name or string that
    /// is longer than 1,024 bytes or isn't valid Unicode text, or nesting that is deeper than 32 levels in the file, where
    /// the settings are at level 2. Anything after the object is refused too. The message ends with the line and column in
    /// <paramref name="settings"/>. Two limits also depend on how the settings are written, so <see cref="ToJson"/> checks
    /// them: 1 MiB for the whole sidecar, and 1,024 bytes for a name or string that is longer once it is escaped.
    /// </exception>
    /// <remarks>Safe to call from any thread while nothing changes the memory. Allocates the instance, the copy and what checking it takes.</remarks>
    public AssetMeta WithSettings(int settingsVersion, ReadOnlyMemory<byte> settings)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(settingsVersion, 1);
        byte[] copy = settings.ToArray();
        return Diagnose(copy, settingsAlone: true) is { } problem
            ? throw new ArgumentException(WithPosition(problem), nameof(settings))
            : this with { SettingsVersion = settingsVersion, Settings = copy };
    }

    /// <summary>Writes the sidecar in its canonical form, the only form the importer library writes to a file.</summary>
    /// <returns>
    /// <para>
    /// A new array on every call: UTF-8 JSON without a byte-order mark, indented by two spaces, with LF line ends and one
    /// at the end. The properties are, in this order, <c>version</c>, <c>importer</c>, <c>settingsVersion</c>,
    /// <c>settings</c>, <c>compression</c> (only when it isn't <see cref="AssetCompression.Auto"/>) and <c>assets</c>,
    /// and an entry's are <c>name</c>, <c>id</c> (in lower case) and <c>kind</c>.
    /// </para>
    /// <para>
    /// <see cref="Settings"/> are written again in the same layout, whatever their own: their properties keep their
    /// order, and numbers their digits (<c>1.0</c> stays <c>1.0</c>). Text is written as
    /// <see cref="JavaScriptEncoder.UnsafeRelaxedJsonEscaping"/> writes it: letters of any language and <c>&lt;</c>,
    /// <c>&gt;</c>, <c>&amp;</c>, <c>'</c> and <c>+</c> as they are, and a character above U+FFFF as two <c>\uXXXX</c>
    /// escapes. Don't embed the result in HTML.
    /// </para>
    /// <para>
    /// <see cref="Read(ReadOnlySpan{byte}, VfsPath)"/> accepts the result, and what it returns gives the same bytes again.
    /// </para>
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// <see cref="Read(ReadOnlySpan{byte}, VfsPath)"/> would refuse the result, for the reason in the message. An instance
    /// built with an object initialiser can hold any value. One that was read can pass a limit its file didn't: 1 MiB
    /// once the settings are indented, or 1,024 bytes once a name or string is escaped.
    /// </exception>
    /// <remarks>
    /// Safe to call from any thread while nothing changes the list and memory the instance holds. Allocates the result,
    /// the buffers it is written to, and what checking it takes.
    /// </remarks>
    public byte[] ToJson()
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", FormatVersion);
            writer.WriteString("importer", WithinLimit("importer", Importer));
            writer.WriteNumber("settingsVersion", SettingsVersion);
            writer.WritePropertyName("settings");
            if (!TryCopySettings(writer, Settings.Span))
            {
                // What stops the copy is a problem of the settings themselves, so there is one to report.
                throw new InvalidOperationException(
                    "The settings can't be written: " + WithPosition(Diagnose(Settings.Span, settingsAlone: true)!.Value));
            }

            if (Compression != AssetCompression.Auto)
            {
                writer.WriteString("compression", Compression switch
                {
                    AssetCompression.None => "none",
                    AssetCompression.Deflate => "deflate",
                    AssetCompression.Brotli => "brotli",
                    _ => "undefined", // Refused below.
                });
            }

            writer.WriteStartArray("assets");
            foreach (AssetMetaEntry entry in Assets ?? [])
            {
                writer.WriteStartObject();
                writer.WriteString("name", WithinLimit("name", entry.Name));
                writer.WriteString("id", entry.Id.ToString());

                // default(AssetKind) reads "none", which is a valid code: write what the check below refuses.
                writer.WriteString("kind", entry.Kind.IsDefault ? string.Empty : entry.Kind.ToString());
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        buffer.Write("\n"u8);

        // The position is left out: it is in bytes the caller never sees.
        return Diagnose(buffer.WrittenSpan, settingsAlone: false) is { } problem
            ? throw new InvalidOperationException("The sidecar can't be written: " + problem.Message)
            : buffer.WrittenSpan.ToArray();
    }

    /// <summary>The most bytes of a property name that a message quotes.</summary>
    private const int MaxQuotedBytes = 64;

    /// <summary>What <c>version</c> and <c>settingsVersion</c> must be.</summary>
    private const string VersionRule = "a whole number from 1 to 2147483647";

    /// <summary>What an importer's id must be, after "must be".</summary>
    internal const string ImporterRule =
        "an importer id: a lower-case ASCII letter, then at most 31 lower-case ASCII letters, digits or '-'";

    private const string AssetNameRule =
        "an asset name: a lower-case ASCII letter or digit, then at most 63 lower-case ASCII letters, digits, '.', '_' or '-'";

    private const string AssetIdRule =
        "an asset id: 32 hexadecimal digits with hyphens at indices 8, 13, 18 and 23, not all zero";

    /// <summary>The diagnostic code of a sidecar with a version above <see cref="FormatVersion"/>.</summary>
    private const string NewerVersionCode = "BEC1006";

    private static ReadOnlySpan<byte> Utf8ByteOrderMark => [0xEF, 0xBB, 0xBF];

    /// <summary>One level deeper than <see cref="MaxDepth"/>, so the checks report the deeper level in their own words.</summary>
    private static JsonReaderOptions ReaderOptions => new() { MaxDepth = MaxDepth + 1 };

    /// <summary>The canonical form's layout. People read sidecars in diffs, so text isn't escaped where JSON allows it raw.</summary>
    private static JsonWriterOptions WriterOptions => new()
    {
        Indented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// The first problem of a sidecar, or of settings on their own, as an error without a file; or
    /// <see langword="null"/> when <see cref="Read(ReadOnlySpan{byte}, VfsPath)"/> accepts it.
    /// </summary>
    private static ImportDiagnostic? Diagnose(ReadOnlySpan<byte> utf8Json, bool settingsAlone)
    {
        Problem problem;
        (int Line, int Column) at;
        try
        {
            if ((settingsAlone ? CheckSettingsAlone(utf8Json) : Check(utf8Json)) is not { } found)
            {
                return null;
            }

            problem = found;
            at = found.Offset < 0 ? (0, 0) : Position(utf8Json, found.Offset);
        }
        catch (JsonException exception)
        {
            // Utf8JsonReader refused the input. Its own reason names reader internals, so only the position is kept.
            problem = new Problem("malformed JSON", -1);
            at = ((int)(exception.LineNumber ?? 0) + 1, (int)(exception.BytePositionInLine ?? 0) + 1);
        }

        return new ImportDiagnostic
        {
            Severity = DiagnosticSeverity.Error,
            Code = problem.Kind == ErrorKind.Unsupported ? NewerVersionCode : "BEC1002",
            Message = problem.Message,
            Line = at.Line,
            Column = at.Column,
        };
    }

    /// <summary>A diagnostic's message, then its line and column when it has them.</summary>
    private static string WithPosition(in ImportDiagnostic diagnostic) =>
        diagnostic.Message + (diagnostic.Line == 0 ? string.Empty : Invariant($" (line {diagnostic.Line}, column {diagnostic.Column})"));

    /// <summary>
    /// Gives <paramref name="text"/> back, or throws when it has more characters than a sidecar's string has bytes. The
    /// check of the output would refuse it too, but the writer itself throws <see cref="ArgumentException"/> for a very
    /// long string. Every character takes at least one byte, so nothing the output could hold is refused here.
    /// </summary>
    private static string? WithinLimit(string property, string? text) => text?.Length > MaxStringBytes
        ? throw new InvalidOperationException(
            Invariant($"The sidecar can't be written: {property} holds a string of {text.Length} characters, more than the limit of {MaxStringBytes} bytes"))
        : text;

    /// <summary>
    /// Writes <paramref name="settings"/> token by token as the writer's next value, in the writer's own layout.
    /// </summary>
    /// <returns>
    /// <see langword="false"/> when they aren't one well-formed JSON value, or hold a name or string that isn't text or
    /// has more than <see cref="MaxStringBytes"/> characters (<see cref="WithinLimit"/> says why). The output then stops
    /// short of the problem.
    /// </returns>
    private static bool TryCopySettings(Utf8JsonWriter writer, ReadOnlySpan<byte> settings)
    {
        try
        {
            Utf8JsonReader reader = new(settings, ReaderOptions);
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject:
                        writer.WriteStartObject();
                        break;
                    case JsonTokenType.EndObject:
                        writer.WriteEndObject();
                        break;
                    case JsonTokenType.StartArray:
                        writer.WriteStartArray();
                        break;
                    case JsonTokenType.EndArray:
                        writer.WriteEndArray();
                        break;
                    case JsonTokenType.PropertyName or JsonTokenType.String:
                        if (Text(ref reader) is not { Length: <= MaxStringBytes } text)
                        {
                            return false;
                        }

                        if (reader.TokenType == JsonTokenType.PropertyName)
                        {
                            writer.WritePropertyName(text);
                        }
                        else
                        {
                            writer.WriteStringValue(text);
                        }

                        break;
                    default:
                        // A number, true, false or null. An element keeps a number's digits; WriteRawValue would too,
                        // but it doesn't indent the items of an array.
                        JsonElement.ParseValue(ref reader).WriteTo(writer);
                        break;
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The first problem of the input, or <see langword="null"/> when it is a sidecar this reader accepts.</summary>
    /// <exception cref="JsonException">The input isn't well-formed JSON.</exception>
    private static Problem? Check(ReadOnlySpan<byte> utf8Json) =>
        utf8Json.Length > MaxBytes ? new Problem(Invariant($"the sidecar is {utf8Json.Length} bytes, more than the limit of {MaxBytes} bytes"), -1)
        : utf8Json.StartsWith(Utf8ByteOrderMark) ? new Problem("the sidecar starts with a UTF-8 byte-order mark", 0)
        : CheckVersion(utf8Json) ?? CheckProperties(utf8Json);

    /// <summary>
    /// Checks that the root is an object, then walks the whole input (<see cref="Walk"/>), then checks that the
    /// <c>version</c> is 1. The other properties are judged only afterwards: a newer sidecar is reported as newer before
    /// this version's rules.
    /// </summary>
    /// <returns>The problem, or <see langword="null"/> when the input is well formed and its version is 1.</returns>
    /// <exception cref="JsonException">The input isn't well-formed JSON.</exception>
    private static Problem? CheckVersion(ReadOnlySpan<byte> utf8Json)
    {
        Utf8JsonReader reader = new(utf8Json, ReaderOptions);
        _ = reader.Read();
        long rootAt = reader.TokenStartIndex;
        return reader.TokenType != JsonTokenType.StartObject ? new Problem("the sidecar must be a JSON object", rootAt)
            : Walk(ref reader, utf8Json, levelsAbove: 0, out long versionAt, out int version) is { } problem ? problem
            : versionAt < 0 ? new Problem("version is missing", rootAt)
            : version > FormatVersion ? new Problem(Invariant($"version {version} is newer than this reader"), versionAt, ErrorKind.Unsupported)
            : version < FormatVersion ? new Problem(Invariant($"version {version} isn't a sidecar version; the first is {FormatVersion}"), versionAt)
            : null;
    }

    /// <summary>
    /// The first problem of settings on their own: what <see cref="Check"/> would refuse in them inside a sidecar, and
    /// anything after them.
    /// </summary>
    /// <exception cref="JsonException">The input isn't one well-formed JSON value.</exception>
    private static Problem? CheckSettingsAlone(ReadOnlySpan<byte> settings)
    {
        Utf8JsonReader reader = new(settings, ReaderOptions);
        _ = reader.Read();
        Utf8JsonReader walker = reader;
        return reader.TokenType == JsonTokenType.StartObject && Walk(ref walker, settings, levelsAbove: 1, out _, out _) is { } problem
            ? problem
            : CheckSettings(ref reader);
    }

    /// <summary>
    /// Reads the rest of the input once, so malformed JSON throws wherever it is, and checks the nesting depth, the
    /// length of every name and string, that every name is text, repeated property names in every object, and that a
    /// sidecar's <c>version</c> is an integer.
    /// </summary>
    /// <param name="reader">The reader, at the <c>{</c> of the input's root object.</param>
    /// <param name="utf8Json">The whole input.</param>
    /// <param name="levelsAbove">How deep in the sidecar the root object is: 0 for the sidecar's own, 1 for its settings'.</param>
    /// <param name="versionAt">Where the sidecar's <c>version</c> value is, or -1 when there is none.</param>
    /// <param name="version">The sidecar's <c>version</c>.</param>
    /// <exception cref="JsonException">The input isn't well-formed JSON.</exception>
    private static Problem? Walk(ref Utf8JsonReader reader, ReadOnlySpan<byte> utf8Json, int levelsAbove, out long versionAt, out int version)
    {
        versionAt = -1;
        version = 0;

        // The property names of each open object or array, the innermost last; null for an array.
        List<HashSet<string>?> open = [new HashSet<string>(StringComparer.Ordinal)];

        // Where the name of each open object's current property is in the input; an array has its holder's.
        var holders = new Range[MaxDepth];
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueSpan.Length > MaxStringBytes)
                {
                    return TooLong(ref reader, "a property name is");
                }

                string? name = Text(ref reader);
                if (name is null)
                {
                    return new Problem("a property name isn't valid Unicode text", reader.TokenStartIndex);
                }

                // The token starts at the name's opening quote.
                int nameAt = (int)reader.TokenStartIndex + 1;
                Range rawName = nameAt..(nameAt + reader.ValueSpan.Length);
                holders[open.Count - 1] = rawName;
                bool repeated = !open[^1]!.Add(name);
                bool isVersion = levelsAbove + open.Count == 1 && name == "version";
                _ = reader.Read();
                if (repeated)
                {
                    return new Problem(Quote(utf8Json[rawName]) + " appears more than once", reader.TokenStartIndex);
                }

                if (isVersion)
                {
                    versionAt = reader.TokenStartIndex;
                    if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out version))
                    {
                        return Expected(ref reader, "version", VersionRule, JsonTokenType.Number);
                    }
                }
            }

            if (reader.TokenType == JsonTokenType.String && reader.ValueSpan.Length > MaxStringBytes)
            {
                return TooLong(ref reader, Quote(utf8Json[holders[open.Count - 1]]) + " holds a string of");
            }

            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
            {
                if (levelsAbove + open.Count == MaxDepth)
                {
                    return new Problem(Invariant($"the sidecar nests deeper than {MaxDepth} objects or arrays"), reader.TokenStartIndex);
                }

                holders[open.Count] = holders[open.Count - 1];
                open.Add(reader.TokenType == JsonTokenType.StartObject ? new HashSet<string>(StringComparer.Ordinal) : null);
            }
            else if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray)
            {
                open.RemoveAt(open.Count - 1);
            }
        }

        return null;
    }

    /// <summary>
    /// The problem of a name or string longer than <see cref="MaxStringBytes"/>, at the reader's current token.
    /// <paramref name="what"/> is the message up to the length.
    /// </summary>
    private static Problem TooLong(ref Utf8JsonReader reader, string what) =>
        new(Invariant($"{what} {reader.ValueSpan.Length} bytes, more than the limit of {MaxStringBytes} bytes"), reader.TokenStartIndex);

    /// <summary>
    /// Checks the top-level properties of input <see cref="CheckVersion"/> has accepted: each known, of its JSON type
    /// and following its rule, in document order; then that the required ones are present.
    /// </summary>
    private static Problem? CheckProperties(ReadOnlySpan<byte> utf8Json)
    {
        Utf8JsonReader reader = new(utf8Json, ReaderOptions);
        _ = reader.Read();
        long rootAt = reader.TokenStartIndex;
        MetaProperty found = MetaProperty.None;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            MetaProperty property = Identify(ref reader);
            if (property == MetaProperty.None)
            {
                return new Problem(
                    Quote(reader.ValueSpan) + " isn't a sidecar property; the properties are version, importer, settingsVersion, settings, compression and assets",
                    reader.TokenStartIndex);
            }

            found |= property;
            _ = reader.Read();
            Problem? problem = property switch
            {
                MetaProperty.Importer => CheckImporter(ref reader),
                MetaProperty.SettingsVersion => CheckSettingsVersion(ref reader),
                MetaProperty.Settings => CheckSettings(ref reader),
                MetaProperty.Compression => CheckCompression(ref reader),
                MetaProperty.Assets => CheckAssets(ref reader),
                _ => null, // version: CheckVersion has checked it.
            };
            if (problem is not null)
            {
                return problem;
            }
        }

        string? missing = (found & MetaProperty.Importer) == 0 ? "importer"
            : (found & MetaProperty.SettingsVersion) == 0 ? "settingsVersion"
            : (found & MetaProperty.Settings) == 0 ? "settings"
            : (found & MetaProperty.Assets) == 0 ? "assets"
            : null;
        return missing is null ? null : new Problem(missing + " is missing", rootAt);
    }

    private static MetaProperty Identify(ref Utf8JsonReader reader) => Text(ref reader) switch
    {
        "version" => MetaProperty.Version,
        "importer" => MetaProperty.Importer,
        "settingsVersion" => MetaProperty.SettingsVersion,
        "settings" => MetaProperty.Settings,
        "compression" => MetaProperty.Compression,
        "assets" => MetaProperty.Assets,
        _ => MetaProperty.None,
    };

    private static Problem? CheckImporter(ref Utf8JsonReader reader) =>
        Text(ref reader) is { } id && IsImporterId(id)
            ? null
            : Expected(ref reader, "importer", ImporterRule, JsonTokenType.String);

    /// <summary>Whether <paramref name="id"/> matches <c>^[a-z][a-z0-9-]{0,31}$</c>.</summary>
    internal static bool IsImporterId(string? id)
    {
        if (id is not { Length: >= 1 and <= 32 } || !char.IsAsciiLetterLower(id[0]))
        {
            return false;
        }

        foreach (char c in id.AsSpan(1))
        {
            if (!char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-')
            {
                return false;
            }
        }

        return true;
    }

    private static Problem? CheckSettingsVersion(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int settingsVersion) && settingsVersion >= 1
            ? null
            : Expected(ref reader, "settingsVersion", VersionRule, JsonTokenType.Number);

    /// <summary>
    /// Checks that <c>settings</c> is an object and that every string in it is text, which is what a writer needs to
    /// write it back. <see cref="Walk"/> has checked the names in it.
    /// </summary>
    /// <param name="reader">The reader, at the value's first token. On success, left at its last.</param>
    private static Problem? CheckSettings(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return Expected(ref reader, "settings", "an object", JsonTokenType.StartObject);
        }

        int depth = reader.CurrentDepth;
        while (reader.Read() && reader.CurrentDepth > depth)
        {
            if (reader.TokenType == JsonTokenType.String && Text(ref reader) is null)
            {
                return new Problem("settings holds a string that isn't valid Unicode text", reader.TokenStartIndex);
            }
        }

        return null;
    }

    private static Problem? CheckCompression(ref Utf8JsonReader reader) =>
        Text(ref reader) is "auto" or "none" or "deflate" or "brotli"
            ? null
            : Expected(ref reader, "compression", "\"auto\", \"none\", \"deflate\" or \"brotli\"", JsonTokenType.String);

    private static Problem? CheckAssets(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            return Expected(ref reader, "assets", "an array", JsonTokenType.StartArray);
        }

        long arrayAt = reader.TokenStartIndex;
        string previousName = string.Empty;
        Dictionary<AssetId, int> ids = [];
        int index = 0;
        for (; reader.Read() && reader.TokenType != JsonTokenType.EndArray; index++)
        {
            if (index == MaxAssets)
            {
                return new Problem(EntryCountRule("more"), reader.TokenStartIndex);
            }

            if (CheckEntry(ref reader, index, ref previousName, ids) is { } problem)
            {
                return problem;
            }
        }

        return index > 0 ? null : new Problem(EntryCountRule("none"), arrayAt);
    }

    private static string EntryCountRule(string found) => Invariant($"assets must have 1 to {MaxAssets} entries, found {found}");

    /// <summary>Checks one <c>assets</c> entry: an object with exactly a <c>name</c>, an <c>id</c> and a <c>kind</c>, each following its rule.</summary>
    /// <param name="reader">The reader, at the entry's first token. On success, left at its last.</param>
    /// <param name="index">The entry's index.</param>
    /// <param name="previousName">The name of the entry before. On success, this entry's name.</param>
    /// <param name="ids">The ids of the entries before, with their indices. This entry's id is added.</param>
    private static Problem? CheckEntry(ref Utf8JsonReader reader, int index, ref string previousName, Dictionary<AssetId, int> ids)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return Expected(ref reader, Invariant($"assets[{index}]"), "an object", JsonTokenType.StartObject);
        }

        long entryAt = reader.TokenStartIndex;
        string? name = null;
        bool hasId = false;
        bool hasKind = false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            string? property = Text(ref reader);
            if (property is not ("name" or "id" or "kind"))
            {
                return new Problem(
                    Invariant($"assets[{index}].{Quote(reader.ValueSpan)} isn't an entry property; the properties are name, id and kind"),
                    reader.TokenStartIndex);
            }

            _ = reader.Read();
            string? text = Text(ref reader);
            string? expected = property switch
            {
                "name" => ExpectedName(text, index, previousName),
                "id" => ExpectedId(AssetId.TryParse(text, out AssetId id) ? id : default, index, ids),
                _ => ExpectedKind(AssetKind.TryFromCode(text, out AssetKind kind) ? kind : default),
            };
            if (expected is not null)
            {
                return Expected(ref reader, Invariant($"assets[{index}].{property}"), expected, JsonTokenType.String);
            }

            name = property == "name" ? text : name;
            hasId |= property == "id";
            hasKind |= property == "kind";
        }

        if (name is null || !hasId || !hasKind)
        {
            string missing = name is null ? "name" : !hasId ? "id" : "kind";
            return new Problem(Invariant($"assets[{index}].{missing} is missing"), entryAt);
        }

        previousName = name;
        return null;
    }

    /// <summary>What the name of entry <paramref name="index"/> must be, or <see langword="null"/> when it follows its rules.</summary>
    /// <remarks>
    /// Every name after the first must come after the one before it, so comparing neighbours also proves that no two are
    /// equal. A message quotes a name only once the grammar has passed it, so it needs no escaping or cutting.
    /// </remarks>
    private static string? ExpectedName(string? name, int index, string previousName)
    {
        if (name is null)
        {
            return "a string";
        }

        if (index == 0)
        {
            return name.Length == 0 ? null : "\"\": the first entry is the main asset";
        }

        if (!IsAssetName(name))
        {
            return AssetNameRule;
        }

        int order = string.CompareOrdinal(name, previousName);
        return order > 0 ? null
            : order == 0 ? Invariant($"unique, but \"{name}\" is a duplicate name: assets[{index - 1}] has it")
            : Invariant($"after \"{previousName}\", the name of assets[{index - 1}], in ordinal order");
    }

    /// <summary>
    /// What the id of entry <paramref name="index"/> must be, or <see langword="null"/> when it follows its rules and is
    /// added to <paramref name="ids"/>, the ids of the entries before with their indices.
    /// </summary>
    private static string? ExpectedId(AssetId id, int index, Dictionary<AssetId, int> ids) =>
        id.IsNone ? AssetIdRule
        : ids.TryAdd(id, index) ? null
        : Invariant($"unique, but assets[{ids[id]}] has the same id");

    /// <summary>What an entry's kind must be, or <see langword="null"/> when it is one.</summary>
    private static string? ExpectedKind(AssetKind kind) => kind.IsDefault ? "an asset kind: four ASCII letters or digits" : null;

    /// <summary>Whether <paramref name="name"/> matches <c>^[a-z0-9][a-z0-9._-]{0,63}$</c>.</summary>
    private static bool IsAssetName(string name)
    {
        if (name.Length is 0 or > 64 || name[0] is '.' or '_' or '-')
        {
            return false;
        }

        foreach (char c in name)
        {
            if (!char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The problem at the reader's current value: "<paramref name="property"/> must be <paramref name="expected"/>", and
    /// what was found when the value isn't a <paramref name="type"/> token or is a string that isn't text.
    /// </summary>
    private static Problem Expected(ref Utf8JsonReader reader, string property, string expected, JsonTokenType type)
    {
        string found = reader.TokenType != type ? ", found " + Describe(reader.TokenType)
            : type == JsonTokenType.String && Text(ref reader) is null ? ", found text that isn't valid Unicode"
            : string.Empty;
        return new Problem($"{property} must be {expected}{found}", reader.TokenStartIndex);
    }

    /// <summary>
    /// The text of the reader's current name or string, or <see langword="null"/> when the token is neither or isn't
    /// valid Unicode: the reader accepts an escaped lone surrogate and bytes that aren't UTF-8, and only throws when the
    /// text is asked for. Every name and string is read through this, so that such text fails at its position.
    /// </summary>
    private static string? Text(ref Utf8JsonReader reader)
    {
        try
        {
            return reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName ? reader.GetString() : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// A property name as a message quotes it: as the file writes it, still escaped (JSON allows no raw LF, CR, ESC or
    /// other character below U+0020 in a name), and at most <see cref="MaxQuotedBytes"/> bytes of it, then <c>...</c>
    /// when it is longer. The cut never splits a character, but it can fall inside a JSON escape. The control characters
    /// JSON does allow raw are escaped here, after the cut, and an empty name is <c>""</c>.
    /// </summary>
    private static string Quote(ReadOnlySpan<byte> rawName)
    {
        if (rawName.IsEmpty)
        {
            return "\"\"";
        }

        int end = Math.Min(rawName.Length, MaxQuotedBytes);
        while (end < rawName.Length && (rawName[end] & 0xC0) == 0x80)
        {
            end--; // The first byte left out continues a UTF-8 sequence: leave out its start too.
        }

        StringBuilder quoted = new();
        foreach (char c in Encoding.UTF8.GetString(rawName[..end]))
        {
            // DEL and the C1 controls, the line and paragraph separators, and the bidirectional controls.
            _ = c is (>= '\u007F' and <= '\u009F') or '\u2028' or '\u2029' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')
                ? quoted.Append(Invariant($"\\u{(int)c:X4}"))
                : quoted.Append(c);
        }

        return quoted.Append(end < rawName.Length ? "..." : string.Empty).ToString();
    }

    /// <summary>A value token's JSON type in words.</summary>
    private static string Describe(JsonTokenType token) => token switch
    {
        JsonTokenType.String => "a string",
        JsonTokenType.Number => "a number",
        JsonTokenType.True or JsonTokenType.False => "a boolean",
        JsonTokenType.Null => "null",
        JsonTokenType.StartObject => "an object",
        _ => "an array",
    };

    private static AssetMeta FromDocument(MetaDocument document)
    {
        var assets = new AssetMetaEntry[document.Assets.Length];
        for (int i = 0; i < assets.Length; i++)
        {
            assets[i] = new AssetMetaEntry(document.Assets[i].Name, document.Assets[i].Id, document.Assets[i].Kind);
        }

        return new AssetMeta
        {
            Importer = document.Importer,
            SettingsVersion = document.SettingsVersion,
            Settings = JsonMarshal.GetRawUtf8Value(document.Settings).ToArray(),
            Compression = document.Compression switch
            {
                "none" => AssetCompression.None,
                "deflate" => AssetCompression.Deflate,
                "brotli" => AssetCompression.Brotli,
                _ => AssetCompression.Auto, // "auto" or left out: Check has refused any other text.
            },
            Assets = Array.AsReadOnly(assets),
        };
    }

    /// <summary>The 1-based line and byte column of <paramref name="offset"/>.</summary>
    private static (int Line, int Column) Position(ReadOnlySpan<byte> utf8Json, long offset)
    {
        // The reader counts a line at each LF (a CR is whitespace), and so does this.
        ReadOnlySpan<byte> before = utf8Json[..(int)offset];
        return (before.Count((byte)'\n') + 1, before.Length - before.LastIndexOf((byte)'\n'));
    }

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);

    /// <summary>A problem the checks found: its message, the byte offset of the offending token (-1: none) and its kind.</summary>
    private readonly record struct Problem(string Message, long Offset, ErrorKind Kind = ErrorKind.InvalidData);

    /// <summary>The top-level properties of a sidecar, as flags so the checks can note which are present.</summary>
    [Flags]
    private enum MetaProperty
    {
        None = 0,
        Version = 1,
        Importer = 2,
        SettingsVersion = 4,
        Settings = 8,
        Compression = 16,
        Assets = 32,
    }
}
