using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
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
/// An instance as returned by <see cref="Read"/> is immutable and safe to read from any thread: its
/// <see cref="Assets"/> list is read-only and its <see cref="Settings"/> bytes are its own copy. An instance built
/// with an object initialiser holds whatever list and memory the caller passed. Equality is the compiler-generated
/// record equality: <see cref="Settings"/> and <see cref="Assets"/> compare by reference, not by content.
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
    /// The settings object's JSON text as it was read. As returned by <see cref="Read"/>, the memory is a copy owned by
    /// this instance and never changed.
    /// </value>
    public required ReadOnlyMemory<byte> Settings { get; init; }

    /// <summary>Gets the assets the source cooks to.</summary>
    /// <value>The <c>assets</c> list of the sidecar, the main asset (name <c>""</c>) first.</value>
    public required IReadOnlyList<AssetMetaEntry> Assets { get; init; }

    /// <summary>The largest sidecar <see cref="Read"/> accepts, in bytes: 1 MiB.</summary>
    internal const int MaxBytes = 1024 * 1024;

    /// <summary>The deepest nesting <see cref="Read"/> accepts: 32 objects or arrays, the root object included.</summary>
    internal const int MaxDepth = 32;

    /// <summary>The sidecar format version this reader understands.</summary>
    internal const int FormatVersion = 1;

    /// <summary>Reads a <c>.meta</c> sidecar.</summary>
    /// <param name="utf8Json">The sidecar's bytes: UTF-8 JSON without a byte-order mark.</param>
    /// <param name="path">The sidecar's path. Only used to name the file in error messages.</param>
    /// <returns>
    /// <para>The sidecar, or a failure whose message names <paramref name="path"/>. Every failure except the size limit
    /// also names the line and column (1-based; columns count bytes) where reading stopped, and the property where one
    /// applies:</para>
    /// <list type="bullet">
    /// <item><description>
    /// <see cref="ErrorKind.InvalidData"/>: more than 1 MiB (checked before anything is parsed), a leading UTF-8
    /// byte-order mark, nesting deeper than 32 objects or arrays, malformed JSON (anything
    /// <see cref="System.Text.Json.Utf8JsonReader"/> refuses, a property that appears twice in one object, a JSON
    /// <c>null</c> where a value is required), a root that isn't an object, an unknown top-level property, a property of
    /// the wrong JSON type, <c>version</c> missing, 0 or negative, or an <c>assets</c> entry whose <c>name</c>,
    /// <c>id</c> or <c>kind</c> is missing, or whose <c>id</c> isn't an <see cref="AssetId"/> text form or whose
    /// <c>kind</c> isn't an <see cref="AssetKind"/> code.
    /// </description></item>
    /// <item><description>
    /// <see cref="ErrorKind.Unsupported"/>: <c>version</c> above 1. The version is checked as soon as the JSON is
    /// known to be well formed, before the properties, so a newer sidecar whose other properties this reader doesn't
    /// know is reported as newer.
    /// </description></item>
    /// </list>
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <c>default(VfsPath)</c>.</exception>
    /// <remarks>
    /// <para>
    /// This checks the format version and the reading limits only. A missing <c>importer</c> reads as <c>""</c>, a
    /// missing <c>settingsVersion</c> as 0, a missing <c>settings</c> as empty <see cref="Settings"/> and a missing
    /// <c>assets</c> as an empty list; the property values themselves, unknown properties inside <c>settings</c> or an
    /// entry, the order of the entries and <c>compression</c> (which is accepted as a property) aren't checked.
    /// </para>
    /// <para>
    /// Deserialisation goes through source-generated metadata, never reflection, so it works under NativeAOT. Safe to
    /// call from any thread. Allocates the result, and a JSON document for the settings while reading.
    /// </para>
    /// </remarks>
    public static Result<AssetMeta> Read(ReadOnlySpan<byte> utf8Json, VfsPath path)
    {
        if (path.IsDefault)
        {
            throw new ArgumentException("The sidecar path is default(VfsPath); pass the path the bytes were read from.", nameof(path));
        }

        if (utf8Json.Length > MaxBytes)
        {
            return Failure(ErrorKind.InvalidData, Invariant($"{path}: the sidecar is {utf8Json.Length} bytes, more than the limit of {MaxBytes} bytes"));
        }

        if (utf8Json.StartsWith(Utf8ByteOrderMark))
        {
            return Failure(ErrorKind.InvalidData, $"{path}: the sidecar starts with a UTF-8 byte-order mark (line 1, column 1)");
        }

        try
        {
            if (CheckVersion(utf8Json, path) is { } versionError)
            {
                return new Result<AssetMeta>(versionError);
            }

            // CheckVersion has read the whole input as one JSON object, so the document isn't null.
            MetaDocument document = JsonSerializer.Deserialize(utf8Json, MetaJsonContext.Default.MetaDocument)!;
            return new Result<AssetMeta>(FromDocument(document));
        }
        catch (JsonException exception)
        {
            string property = exception.Path is null ? string.Empty : exception.Path + ": ";
            long line = (exception.LineNumber ?? 0) + 1;
            long column = (exception.BytePositionInLine ?? 0) + 1;
            return Failure(ErrorKind.InvalidData, Invariant($"{path}: {property}{Reason(exception.Message)} (line {line}, column {column})"));
        }
    }

    private static ReadOnlySpan<byte> Utf8ByteOrderMark => [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// Reads the whole input once with the depth limit, so malformed JSON throws wherever it is, and checks the root is
    /// an object and its <c>version</c> is 1. Other properties are skipped: a newer sidecar is reported as newer
    /// before its properties are judged by this version's rules.
    /// </summary>
    /// <returns>The version error, or <see langword="null"/> when the version is 1.</returns>
    /// <exception cref="JsonException">The input isn't well-formed JSON, or nests deeper than <see cref="MaxDepth"/>.</exception>
    private static EngineError? CheckVersion(ReadOnlySpan<byte> utf8Json, VfsPath path)
    {
        Utf8JsonReader reader = new(utf8Json, new JsonReaderOptions { MaxDepth = MaxDepth });
        _ = reader.Read();
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return Error(ErrorKind.InvalidData, path, "the sidecar must be a JSON object", utf8Json, reader.TokenStartIndex);
        }

        long rootAt = reader.TokenStartIndex;
        long versionAt = -1;
        int version = 0;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            bool isVersion = reader.ValueTextEquals("version"u8);
            _ = reader.Read();
            if (!isVersion)
            {
                reader.Skip();
                continue;
            }

            if (versionAt >= 0)
            {
                return Error(ErrorKind.InvalidData, path, "version appears more than once", utf8Json, reader.TokenStartIndex);
            }

            versionAt = reader.TokenStartIndex;
            if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out version))
            {
                return Error(ErrorKind.InvalidData, path, "version must be a whole number", utf8Json, versionAt);
            }
        }

        // The rest of the input may only be whitespace: the reader throws on anything after the root object.
        while (reader.Read())
        {
        }

        return versionAt < 0 ? Error(ErrorKind.InvalidData, path, "version is missing", utf8Json, rootAt)
            : version > FormatVersion ? Error(ErrorKind.Unsupported, path, Invariant($"version {version} is newer than this reader"), utf8Json, versionAt)
            : version < FormatVersion ? Error(ErrorKind.InvalidData, path, Invariant($"version {version} isn't a sidecar version; the first is {FormatVersion}"), utf8Json, versionAt)
            : null;
    }

    private static AssetMeta FromDocument(MetaDocument document)
    {
        MetaEntryDocument[] entries = document.Assets ?? [];
        var assets = new AssetMetaEntry[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            assets[i] = new AssetMetaEntry(entries[i].Name, entries[i].Id, entries[i].Kind);
        }

        return new AssetMeta
        {
            Importer = document.Importer ?? string.Empty,
            SettingsVersion = document.SettingsVersion,
            Settings = document.Settings.ValueKind == JsonValueKind.Undefined
                ? ReadOnlyMemory<byte>.Empty
                : JsonMarshal.GetRawUtf8Value(document.Settings).ToArray(),
            Assets = Array.AsReadOnly(assets),
        };
    }

    /// <summary>An error naming the path and the 1-based line and byte column of <paramref name="offset"/>.</summary>
    private static EngineError Error(ErrorKind kind, VfsPath path, string reason, ReadOnlySpan<byte> utf8Json, long offset)
    {
        // The reader counts a line at each LF (a CR is whitespace), and so does this.
        ReadOnlySpan<byte> before = utf8Json[..(int)offset];
        int line = before.Count((byte)'\n') + 1;
        long column = offset - before.LastIndexOf((byte)'\n');
        return new EngineError(kind, Invariant($"{path}: {reason} (line {line}, column {column})"));
    }

    /// <summary>
    /// The reason in a <see cref="JsonException"/>'s message, without the position System.Text.Json appends
    /// (<c> Path: ... | LineNumber: ... | BytePositionInLine: ...</c>, 0-based): the caller adds its own, 1-based.
    /// </summary>
    private static string Reason(string message)
    {
        int cut = message.IndexOf(" Path: ", StringComparison.Ordinal);
        if (cut < 0)
        {
            cut = message.IndexOf(" LineNumber: ", StringComparison.Ordinal);
        }

        return cut < 0 ? message : message[..cut];
    }

    private static Result<AssetMeta> Failure(ErrorKind kind, string message) => new(new EngineError(kind, message));

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);
}
