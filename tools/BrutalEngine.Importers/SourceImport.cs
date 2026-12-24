using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using BrutalEngine.Core;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers;

/// <summary>
/// Imports one source: takes its <c>.meta</c> sidecar and gives the cooked outputs, the sidecar as it should be, and
/// everything that was read (docs/design/asset-pipeline.md, section 2). The cook tool and a game's development build both
/// call it, so they always agree.
/// </summary>
/// <remarks>
/// Stateless, and safe to call from any thread: several threads can import at once, also the same source. It allocates,
/// because sources aren't imported in a frame.
/// </remarks>
public static class SourceImport
{
    /// <summary>What a sidecar's path ends with, after the source's own.</summary>
    private const string SidecarExtension = ".meta";

    /// <summary>The most characters of an exception's message that are shown.</summary>
    private const int MaxExceptionText = 1024;

    /// <summary>Runs one import, on the calling thread.</summary>
    /// <param name="request">What to import, with what and within which limits.</param>
    /// <returns>
    /// What the import made and read. When <see cref="SourceImportResult.Error"/> isn't <see langword="null"/>, it failed
    /// at the first of these steps that couldn't be done:
    /// <list type="number">
    /// <item><description>
    /// Read the sidecar. The file system's own failure, such as <see cref="ErrorKind.NotFound"/>; or what
    /// <see cref="AssetMeta.Read(ReadOnlySpan{byte}, VfsPath)"/> refuses, with a <c>BEC1002</c> or <c>BEC1006</c>
    /// diagnostic at its line and column. A sidecar over 1 MiB is refused too, with a <c>BEC1002</c> that has neither.
    /// </description></item>
    /// <item><description>
    /// Find its importer in the registry, by its id: <see cref="ErrorKind.Unsupported"/> with <c>BEC1004</c>, naming the
    /// importers there are.
    /// </description></item>
    /// <item><description>
    /// Compare its <c>settingsVersion</c> with the importer's: <see cref="ErrorKind.Unsupported"/> with <c>BEC1006</c> when
    /// it is higher.
    /// </description></item>
    /// <item><description>
    /// <see cref="IImporter.NormalizeSettings"/>: the importer's own failure. <see cref="ErrorKind.Unspecified"/> when it
    /// succeeds with settings that <see cref="AssetMeta.WithSettings"/> refuses, which is a mistake of the importer.
    /// Reading the settings that it returned counts as part of that call, because their memory is the importer's.
    /// </description></item>
    /// <item><description>
    /// <see cref="IImporter.Import"/>: the importer's own failure; or else the first error that was reported, as
    /// <see cref="ErrorKind.InvalidData"/> with its message; or else the first output that was refused for a limit, as
    /// <see cref="ImportContext.AddOutput"/> describes.
    /// </description></item>
    /// <item><description>
    /// Have the source read whole. If the importer never asked for its bytes, that is done now, held to
    /// <see cref="ImportLimits.MaxSourceBytes"/> alone. If it asked and never got them, the first failure it was told is the
    /// run's, whatever the reason (missing, too long, an I/O error, a cancelled token, no reads left), even though the
    /// importer returned success: its outputs were made without the source.
    /// </description></item>
    /// <item><description>
    /// Look for anything else that the importer asked for and never got. The first failure it was told for such a path is the
    /// run's, as <see cref="ImportContext.ReadFile"/> describes.
    /// </description></item>
    /// <item><description>
    /// Check the outputs together: <see cref="ErrorKind.InvalidData"/> for the first of these rules that they break, and an
    /// error diagnostic for every one. The main output was added (<c>BEC0004</c>). Each output has the kind that the sidecar
    /// lists it with (<c>BEC1007</c>). None depends on the default id or on itself, or lists a dependency twice
    /// (<c>BEC0004</c>); one may depend on another. An asset that the sidecar lists and that wasn't produced is no error.
    /// </description></item>
    /// <item><description>
    /// Write the new sidecar to memory: <see cref="ErrorKind.InvalidData"/> with <c>BEC1002</c> when it is more than a
    /// sidecar can hold, as settings close to the limits can be once they are written in the canonical form.
    /// </description></item>
    /// </list>
    /// An exception from either call into the importer fails the run too: <see cref="ErrorKind.OutOfMemory"/> for an
    /// <see cref="OutOfMemoryException"/> and <see cref="ErrorKind.Unspecified"/> for any other, with a <c>BEC0002</c>. Both
    /// name the exception's type and have the first 1,024 characters of its message, control characters escaped;
    /// <see cref="SourceImportResult.Exception"/> is the exception itself. An <see cref="OperationCanceledException"/> is
    /// <see cref="ErrorKind.Cancelled"/> while the request's token is cancelled, and so is an
    /// <see cref="AggregateException"/> that has nothing else in it, as <c>Task.Wait</c> throws it.
    /// Every failed run has an error among its <see cref="SourceImportResult.Diagnostics"/>. When nobody reported one, it is
    /// made from the run's error: a <c>BEC1001</c> when there is no sidecar, and a <c>BEC0004</c> otherwise.
    /// Before each of the two calls into the importer, a cancelled <see cref="SourceImportRequest.CancellationToken"/> is
    /// the failure <see cref="ErrorKind.Cancelled"/>. The sidecar was read by then. After <see cref="IImporter.Import"/> the
    /// token isn't looked at again: what is finished isn't thrown away, unless the importer was refused its source because
    /// of it.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="request"/>, or its <see cref="SourceImportRequest.Files"/>,
    /// <see cref="SourceImportRequest.Registry"/> or <see cref="SourceImportRequest.Limits"/>, is <see langword="null"/>; the
    /// registry isn't frozen; a limit is outside its range; or <see cref="SourceImportRequest.MetaPath"/> isn't the path of a
    /// sidecar. Nothing was read then.
    /// </exception>
    /// <remarks>
    /// <para>
    /// Nothing is written to a file. When <see cref="SourceImportResult.MetaChanged"/> is <see langword="true"/>, writing
    /// <see cref="SourceImportResult.Meta"/> is up to the caller.
    /// </para>
    /// <para>
    /// An error's message has the <c>res://</c> path of the source or of its sidecar. The importer's own message stays as it
    /// is when it quotes the source's path, and otherwise gets it in front.
    /// </para>
    /// <para>
    /// Any other exception reaches the caller, and there is no result: one that the file system throws while the run itself
    /// reads the sidecar or the source. What no code can catch, such as a stack overflow in an importer, ends the process.
    /// <see cref="IImporter.Info"/> isn't read: the registry has what the importer declared when it was added.
    /// </para>
    /// </remarks>
    public static SourceImportResult Run(SourceImportRequest request) => new Import(request, SourceOf(request)).Run();

    /// <summary>Checks a request and gives the path of its source.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The sidecar's path without <c>.meta</c>.</returns>
    /// <exception cref="ArgumentException">As <see cref="Run"/> documents.</exception>
    private static VfsPath SourceOf(SourceImportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? missing = request.Files is null ? nameof(request.Files)
            : request.Registry is null ? nameof(request.Registry)
            : request.Limits is null ? nameof(request.Limits)
            : null;
        if (missing is not null)
        {
            throw new ArgumentException($"The request's {missing} is null.", nameof(request));
        }

        if (!request.Registry!.IsFrozen)
        {
            throw new ArgumentException("The request's Registry isn't frozen: add every importer, then call Freeze.", nameof(request));
        }

        request.Limits!.Validate();
        VfsPath sidecar = request.MetaPath;
        return !sidecar.IsDefault
            && string.Equals(sidecar.Scheme, "res", StringComparison.Ordinal)
            && sidecar.Name.Length > SidecarExtension.Length
            && sidecar.Name.EndsWith(SidecarExtension, StringComparison.Ordinal)
            && VfsPath.TryParse(sidecar.ToString()[..^SidecarExtension.Length], out VfsPath source)
            ? source
            : throw new ArgumentException($"The request's MetaPath is '{sidecar}', which isn't a sidecar such as res://hero.png.meta.", nameof(request));
    }

    /// <summary>One run: the steps, and what they have read and reported so far.</summary>
    private sealed class Import(SourceImportRequest request, VfsPath source)
    {
        private readonly ReadRecorder _reads = new();
        private readonly List<ImportDiagnostic> _diagnostics = [];

        // How much was reported that isn't among those.
        private int _dropped;

        // What the importer threw, unless it was a cancellation.
        private Exception? _exception;

        // The sidecar as it was read, and the file's bytes.
        private AssetMeta? _sidecar;
        private ReadOnlyMemory<byte> _sidecarBytes;

        /// <summary>Does every step, or stops at the first that fails.</summary>
        /// <returns>The result of the run, with what was read and reported either way.</returns>
        public SourceImportResult Run()
        {
            Result<SourceImportResult> run = RunSteps();
            if (run.TryGetError(out EngineError error) && !_diagnostics.Exists(d => d.Severity == DiagnosticSeverity.Error))
            {
                _diagnostics.Add(Describe(error));
            }

            if (_dropped > 0)
            {
                string message = $"not listed: {_dropped} more that the import reported";
                _diagnostics.Add(new ImportDiagnostic { Severity = DiagnosticSeverity.Info, Code = "BEC0004", Message = message, File = source });
            }

            SourceImportResult result = run.TryGetValue(out SourceImportResult? made)
                ? made
                : new SourceImportResult { Error = run.Error, Meta = _sidecar, Outputs = [], Reads = [], Diagnostics = [] };
            return result with { Exception = _exception, Reads = _reads.ToList(), Diagnostics = [.. _diagnostics] };
        }

        private Result<SourceImportResult> RunSteps()
        {
            if (ReadSidecar().TryGetError(out EngineError unreadable))
            {
                return unreadable;
            }

            AssetMeta sidecar = _sidecar!;
            if (request.Registry.FindById(sidecar.Importer) is not { } registered)
            {
                string known = string.Join(", ", request.Registry.Ids.Select(id => $"'{id}'"));
                return Refuse(
                    ErrorKind.Unsupported,
                    "BEC1004",
                    $"the importer '{sidecar.Importer}' isn't registered; {(known.Length == 0 ? "no importer is" : $"registered are {known}")}");
            }

            if (sidecar.SettingsVersion > registered.Info.SettingsVersion)
            {
                return Refuse(
                    ErrorKind.Unsupported,
                    "BEC1006",
                    $"settingsVersion {sidecar.SettingsVersion} is newer than the {registered.Info.SettingsVersion} of the importer '{sidecar.Importer}'");
            }

            Result<AssetMeta> normalized = NormalizeSettings(sidecar, registered);
            if (!normalized.TryGetValue(out AssetMeta? current))
            {
                return normalized.Error;
            }

            if (request.CancellationToken.IsCancellationRequested)
            {
                return Cancelled();
            }

            // Disposed after the call, so an importer that keeps the settings can't read them later.
            using var settings = JsonDocument.Parse(current.Settings);
            ImportContext context = new(
                request.Files,
                _reads,
                source,
                sidecar.Assets[0].Id,
                settings.RootElement,
                request.Limits,
                sidecar.Assets,
                registered.Info.MainKind,
                request.AllowNewOutputs,
                request.CancellationToken);
            Result imported = Result.Success;
            Exception? thrown = null;
            try
            {
                imported = registered.Importer.Import(context);
            }
#pragma warning disable CA1031 // Whatever an importer throws is a bug in it, and must not end the cook of the other sources.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                thrown = exception;
            }

            context.Close();
            _diagnostics.AddRange(context.Outputs.Diagnostics);
            _dropped = context.Outputs.DroppedDiagnostics;
            if (thrown is not null)
            {
                return Thrown(thrown, sidecar.Importer);
            }

            EngineError? failure = imported.TryGetError(out EngineError failed) ? failed
                : context.Outputs.FirstError is { } reported ? new EngineError(ErrorKind.InvalidData, reported.Message)
                : context.Outputs.Failure ?? FindUnread(context);
            return failure is { } error ? Named(source, error) : Finish(current, context.Outputs);
        }

        /// <summary>Finds what the outputs were made without although the importer asked for it, the source first.</summary>
        /// <returns>Why it couldn't be read, or <see langword="null"/>.</returns>
        private static EngineError? FindUnread(ImportContext context) =>
            context.RequireSource().TryGetError(out EngineError unread) ? unread
            : context.FindUnread() is { } other ? Named(other.Path, other.Failure)
            : null;

        /// <summary>Reads, records and parses the sidecar.</summary>
        /// <returns>Success, with the sidecar in <see cref="_sidecar"/>; or why there is none.</returns>
        private Result ReadSidecar()
        {
            VfsPath path = request.MetaPath;
            Result<ReadOnlyMemory<byte>> read = ImportContext.ReadWhole(request.Files, _reads, path, AssetMeta.MaxBytes, ImportContext.SidecarLimit);
            if (!read.TryGetValue(out _sidecarBytes))
            {
                // Only a file that is too long is recorded without having been read.
                return _reads.Find(path) is { Kind: ImportReadKind.File }
                    ? Refuse(ErrorKind.InvalidData, "BEC1002", $"the sidecar is longer than the limit of {AssetMeta.MaxBytes} bytes")
                    : Named(path, read.Error);
            }

            Result<AssetMeta> parsed = AssetMeta.Read(_sidecarBytes.Span, path, out ImportDiagnostic problem);
            if (!parsed.TryGetValue(out _sidecar))
            {
                _diagnostics.Add(problem);
                return parsed.Error;
            }

            return Result.Success;
        }

        /// <summary>Has the importer check the sidecar's settings and bring them to its current version.</summary>
        /// <returns>The sidecar with the canonical settings, or why there are none.</returns>
        private Result<AssetMeta> NormalizeSettings(AssetMeta sidecar, RegisteredImporter registered)
        {
            if (request.CancellationToken.IsCancellationRequested)
            {
                return Cancelled();
            }

            using var settings = JsonDocument.Parse(sidecar.Settings);
            Result<ReadOnlyMemory<byte>> normalized;
            ReadOnlyMemory<byte> canonical;
            try
            {
                normalized = registered.Importer.NormalizeSettings(settings.RootElement, sidecar.SettingsVersion);

                // The memory is the importer's own, so reading it can throw too.
                canonical = normalized.TryGetValue(out ReadOnlyMemory<byte> given) ? given.ToArray() : default;
            }
#pragma warning disable CA1031 // As around Import.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                return Thrown(exception, sidecar.Importer);
            }

            if (normalized.TryGetError(out EngineError refused))
            {
                return Named(source, refused);
            }

            try
            {
                return sidecar.WithSettings(registered.Info.SettingsVersion, canonical);
            }
            catch (ArgumentException exception)
            {
                // The runtime adds the name of WithSettings' parameter at the end of the message.
                string end = $" (Parameter '{exception.ParamName}')";
                string why = exception.Message.EndsWith(end, StringComparison.Ordinal) ? exception.Message[..^end.Length] : exception.Message;
                return new EngineError(
                    ErrorKind.Unspecified,
                    $"{request.MetaPath}: the importer '{sidecar.Importer}' gave settings that a sidecar can't have: {why}");
            }
        }

        /// <summary>Checks the outputs, writes the new sidecar to memory, and compares it with the file.</summary>
        /// <returns>
        /// The successful result, still without what was read and reported; or the first rule that the outputs break; or why
        /// the sidecar can't be written.
        /// </returns>
        private Result<SourceImportResult> Finish(AssetMeta current, OutputCollector collected)
        {
            IReadOnlyList<ImportOutput> outputs = collected.GetOutputs();
            IReadOnlyList<AssetMetaEntry> entries = collected.GetEntries();
            IReadOnlyList<ImportDiagnostic> broken = OutputRules.Check(outputs, entries, source, request.MetaPath);
            _diagnostics.AddRange(broken);
            if (broken.Count > 0)
            {
                return new EngineError(ErrorKind.InvalidData, $"{broken[0].File}: {broken[0].Message}");
            }

            AssetMeta meta = current.WithAssets(entries);
            byte[] canonical;
            try
            {
                canonical = meta.ToJson();
            }
            catch (InvalidOperationException exception)
            {
                return Refuse(ErrorKind.InvalidData, "BEC1002", exception.Message);
            }

            return new SourceImportResult
            {
                Meta = meta,
                MetaChanged = !_sidecarBytes.Span.SequenceEqual(canonical),
                Outputs = outputs,
                Reads = [],
                Diagnostics = [],
            };
        }

        /// <summary>Reports a problem of the sidecar as an error, and gives it as the failure of the run.</summary>
        private EngineError Refuse(ErrorKind kind, string code, string message)
        {
            _diagnostics.Add(new ImportDiagnostic { Severity = DiagnosticSeverity.Error, Code = code, Message = message, File = request.MetaPath });
            return new EngineError(kind, $"{request.MetaPath}: {message}");
        }

        /// <summary>Gives the diagnostic of a failure that nobody reported.</summary>
        /// <returns>An error for the file that the message begins with, without that path; for the sidecar while it hasn't been read.</returns>
        private ImportDiagnostic Describe(EngineError error)
        {
            bool isUnread = _sidecar is null;
            VfsPath file = isUnread || error.Message.StartsWith($"{request.MetaPath}: ", StringComparison.Ordinal) ? request.MetaPath : source;
            string prefix = $"{file}: ";
            return new ImportDiagnostic
            {
                Severity = DiagnosticSeverity.Error,
                Code = isUnread && error.Kind == ErrorKind.NotFound ? "BEC1001" : "BEC0004",
                Message = error.Message.StartsWith(prefix, StringComparison.Ordinal) ? error.Message[prefix.Length..] : error.Message,
                File = file,
            };
        }

        /// <summary>Puts a path in front of an error's message, unless the message quotes it already.</summary>
        private static EngineError Named(VfsPath path, EngineError error) => error.Message.Contains($"'{path}'", StringComparison.Ordinal)
            ? error
            : new EngineError(error.Kind, $"{path}: {(error.Message.Length == 0 ? "it failed without a message" : error.Message)}", error.NativeCode);

        /// <summary>Gives an exception of the importer as the failure of the run, and reports it unless it is a cancellation.</summary>
        private EngineError Thrown(Exception exception, string importer)
        {
            if (request.CancellationToken.IsCancellationRequested && IsCancellation(exception))
            {
                return Cancelled();
            }

            _exception = exception;
            string text = TextOf(exception);
            string message = $"the importer '{importer}' threw {exception.GetType()}{(text.Length == 0 ? string.Empty : ": ")}{text}";
            _diagnostics.Add(new ImportDiagnostic { Severity = DiagnosticSeverity.Error, Code = "BEC0002", Message = message, File = source });
            return new EngineError(exception is OutOfMemoryException ? ErrorKind.OutOfMemory : ErrorKind.Unspecified, $"{source}: {message}");
        }

        /// <summary>Whether an exception says that something was cancelled, and nothing else.</summary>
        /// <remarks>
        /// <see cref="AggregateException.Flatten"/> reads the message of a derived type, which is the importer's code and can
        /// throw, so a plain one is flattened.
        /// </remarks>
        private static bool IsCancellation(Exception exception) => exception is OperationCanceledException
            || (exception is AggregateException several
                && new AggregateException(several.InnerExceptions).Flatten().InnerExceptions is { Count: > 0 } all
                && all.All(e => e is OperationCanceledException));

        /// <summary>Gives the start of an exception's message, on one line.</summary>
        /// <returns>
        /// At most <see cref="MaxExceptionText"/> characters of it, with every character that could break the line or
        /// reorder its text as <c>\uXXXX</c>. Empty when there is no message, or reading it throws.
        /// </returns>
        private static string TextOf(Exception exception)
        {
            string message;
            try
            {
                message = exception.Message ?? string.Empty;
            }
#pragma warning disable CA1031 // The message is the importer's own code too, and the type still says what was thrown.
            catch (Exception)
#pragma warning restore CA1031
            {
                return string.Empty;
            }

            // Not cut between the two halves of a character.
            int length = Math.Min(message.Length, MaxExceptionText);
            length -= length < message.Length && char.IsHighSurrogate(message[length - 1]) ? 1 : 0;
            StringBuilder text = new(length);
            foreach (char c in message.AsSpan(0, length))
            {
                bool isUnsafe = char.IsControl(c) || c is '\u2028' or '\u2029' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
                _ = isUnsafe ? text.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}") : text.Append(c);
            }

            return text.ToString();
        }

        private EngineError Cancelled() => new(ErrorKind.Cancelled, $"'{source}' wasn't imported: the import was cancelled");
    }
}
