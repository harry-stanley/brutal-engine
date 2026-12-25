using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Importers;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Cook.Assets;

/// <summary>
/// Writes the sidecars of an assets folder: the missing ones before anything is imported, and the changed ones afterwards
/// (docs/design/asset-pipeline.md, section 4, "Steps"). For the <c>meta</c> verb, which doesn't scan, it creates one sidecar.
/// </summary>
/// <remarks>
/// <para>
/// One for each scan, or for each file of the verb, and for one thread at a time. A file is looked at again right before it
/// is written, because editors change the folder while the tool runs. Between that look and the write there is still a
/// moment in which a change is lost: an <see cref="IFileSystem"/> can't create a file only if it is missing.
/// </para>
/// <para>A write that fails leaves the old sidecar, or none, as <see cref="DirectoryFileSystem"/> promises.</para>
/// </remarks>
/// <param name="folder">
/// The folder that was scanned, or that the source is in, writable: <see cref="AssetsFolder.OpenForWriting"/> gives it.
/// </param>
/// <param name="registry">The registry of the scan, or of the verb. No importer is asked anything.</param>
/// <param name="locked">
/// Whether nothing may be written after a scan. What would have been is a problem then. <see cref="Create"/> doesn't look
/// at it.
/// </param>
/// <param name="printer">Gets the problems, and an info for each new sidecar.</param>
internal sealed class MetaWriter(IFileSystem folder, ImporterRegistry registry, bool locked, DiagnosticPrinter printer)
{
    // The most orphans that a line names.
    private const int MaxNamed = 8;

    /// <summary>Gets what went wrong so far. What the scan found isn't among it.</summary>
    public CookFindings Findings { get; private set; }

    /// <summary>Creates the sidecars that sources need, with default settings and a new id each.</summary>
    /// <param name="scan">What is in the folder.</param>
    /// <param name="cancellation">Looked at before each source and at the end.</param>
    /// <returns>
    /// <para>
    /// The sources that can be imported, in the order of the scan: those that were ready, and those whose sidecar was
    /// written. A sidecar stays when its source can't be imported later, so that the next run doesn't make another id.
    /// </para>
    /// <para>Each source that is left out has its problem, and the others go on:</para>
    /// <list type="bullet">
    /// <item><description>
    /// <c>BEC1001</c>, <see cref="CookFindings.AssetErrors"/>: there is an orphan, which may be the sidecar of a source that
    /// was moved. No sidecar is created then, for any source. The message names the orphans that the source's importer
    /// claims, at most 8. The same goes for a scan that isn't complete, because it may have missed one.
    /// </description></item>
    /// <item><description>
    /// <c>BEC1001</c>, <see cref="CookFindings.LockedFindings"/>: the writer is locked. A scan that was locked too has
    /// reported these sources itself.
    /// </description></item>
    /// <item><description>
    /// <c>BEC1015</c>, <see cref="CookFindings.AssetErrors"/>: the source isn't a file any more. A sidecar would be an
    /// orphan, and bring back the folder if that has gone.
    /// </description></item>
    /// <item><description>
    /// <c>BEC1016</c>, <see cref="CookFindings.OutputFailed"/>: the sidecar can't be written, or has appeared since the
    /// scan. It isn't replaced, because its ids would be lost.
    /// </description></item>
    /// </list>
    /// <para>
    /// All lines are printed at the end, as those of the scan are: in the ordinal order of the paths that they show. After
    /// a cancellation, too, it is as after that of a scan: there is <see cref="CookFindings.Cancelled"/>, what was done
    /// until then stays, is printed and is in the result, and nothing is said about the other sources.
    /// </para>
    /// </returns>
    public IReadOnlyList<SourceEntry> CreateMissing(SourceScan scan, CancellationToken cancellation)
    {
        // By the importer that claims the orphan's file; without one, by null.
        ILookup<string?, VfsPath> orphans = scan.Orphans.ToLookup(o => VfsPath.TryParse(o.ToString()[..^".meta".Length], out VfsPath file) ? registry.FindForPath(file)?.Info.Id : null);
        List<SourceEntry> ready = [];
        List<CookDiagnostic> lines = [];
        for (int i = 0; !IsCancelled(cancellation) && i < scan.Sources.Count; i++)
        {
            SourceEntry source = scan.Sources[i];
            if (source.State == SourceState.Ready)
            {
                ready.Add(source);
                continue;
            }

            ImporterInfo importer = registry.FindForPath(source.Path)!.Info;
            if (locked)
            {
                lines.Add(Problem(source.Path, "BEC1001", "it has no .meta sidecar, and --locked creates none", CookFindings.LockedFindings));
            }
            else if (scan.Orphans.Count > 0 || !scan.IsComplete)
            {
                string reason = scan.Orphans.Count > 0 ? $"a sidecar has no file{Name([.. orphans[importer.Id]])}" : "a part of the folder can't be looked at";
                lines.Add(Problem(source.Path, "BEC1001", $"it has no .meta sidecar, and none is created while {reason}", CookFindings.AssetErrors));
            }
            else
            {
                var meta = AssetMeta.CreateNew(importer);
                lines.Add(TryCreate(source.Path, source.MetaPath, meta, out byte[]? bytes));
                if (bytes is not null)
                {
                    ready.Add(source with { State = SourceState.Ready, Meta = meta, MetaBytes = bytes });
                }
            }
        }

        foreach (CookDiagnostic line in lines.OrderBy(l => l.Diagnostic.File!.Value.RelativePath, StringComparer.Ordinal))
        {
            printer.Print(line);
        }

        return ready;
    }

    /// <summary>Writes the sidecar of a source again, when its import changed it. Its line is printed at once.</summary>
    /// <param name="source">The source, as the scan or <see cref="CreateMissing"/> gave it.</param>
    /// <param name="result">
    /// What its import made. Nothing is done after a failure, or when <see cref="SourceImportResult.MetaChanged"/> is false.
    /// </param>
    /// <remarks>
    /// With a locked writer this is <c>BEC1010</c> and <see cref="CookFindings.LockedFindings"/>, and the file isn't looked
    /// at. Otherwise it can be <c>BEC1016</c> and <see cref="CookFindings.OutputFailed"/>: the file doesn't have the bytes
    /// any more that <paramref name="source"/> has, or has gone, so it isn't overwritten; or it can't be read or written.
    /// </remarks>
    public void WriteChanged(SourceEntry source, SourceImportResult result)
    {
        if (result.Error is not null || !result.MetaChanged)
        {
            return;
        }

        if (locked)
        {
            printer.Print(Problem(source.MetaPath, "BEC1010", "the import would change it, and --locked changes none: cook without --locked and commit it", CookFindings.LockedFindings));
        }
        else if (FindObstacle(source) is { } obstacle)
        {
            printer.Print(Problem(source.MetaPath, "BEC1016", obstacle, CookFindings.OutputFailed));
        }
        else if (folder.WriteAllBytes(source.MetaPath.RelativePath, result.Meta!.ToJson()).TryGetError(out EngineError error))
        {
            printer.Print(Unwritten(source.MetaPath, error));
        }
    }

    /// <summary>
    /// Creates one sidecar for a source that was chosen without a scan, whether the writer is locked or not. Its line is
    /// printed at once: as in <see cref="CreateMissing"/> an info <c>BEC1012</c>, or <c>BEC1015</c> or <c>BEC1016</c>.
    /// </summary>
    /// <param name="source">The source.</param>
    /// <param name="sidecar">The path of its sidecar.</param>
    /// <param name="meta">The sidecar.</param>
    public void Create(VfsPath source, VfsPath sidecar, AssetMeta meta) => printer.Print(TryCreate(source, sidecar, meta, out _));

    /// <summary>Creates one sidecar, unless its source has gone or something is in its place by now.</summary>
    /// <param name="source">The source.</param>
    /// <param name="sidecar">The path of its sidecar.</param>
    /// <param name="meta">The sidecar.</param>
    /// <param name="bytes">What was written; or null when nothing was.</param>
    /// <returns>The line to print.</returns>
    private CookDiagnostic TryCreate(VfsPath source, VfsPath sidecar, AssetMeta meta, out byte[]? bytes)
    {
        bytes = null;
        Result<VfsEntryKind> file = folder.GetEntryKind(source.RelativePath);
        Result<VfsEntryKind> there = folder.GetEntryKind(sidecar.RelativePath);
        if (file.TryGetError(out EngineError error) || there.TryGetError(out error))
        {
            return Unwritten(sidecar, error);
        }

        if (file.Value != VfsEntryKind.File)
        {
            return Problem(source, "BEC1015", SourceScan.NotFound, CookFindings.AssetErrors);
        }

        if (there.Value != VfsEntryKind.None)
        {
            return Problem(sidecar, "BEC1016", "it has appeared while cooking: cook again", CookFindings.OutputFailed);
        }

        byte[] text = meta.ToJson();
        if (folder.WriteAllBytes(sidecar.RelativePath, text).TryGetError(out error))
        {
            return Unwritten(sidecar, error);
        }

        bytes = text;
        ImportDiagnostic created = new() { Severity = DiagnosticSeverity.Info, Code = "BEC1012", Message = $"created, for the importer '{meta.Importer}'", File = sidecar };
        return new CookDiagnostic(created, null, meta.Assets[0].Id, null);
    }

    /// <summary>Compares the sidecar on the disk with the one that was read, without reading more than one byte more.</summary>
    /// <returns>Why it can't be written; or null when it is still the same.</returns>
    private string? FindObstacle(SourceEntry source)
    {
        const string Changed = "it has changed while cooking: cook again";
        Result<Stream> opened = folder.OpenRead(source.MetaPath.RelativePath);
        if (!opened.TryGetValue(out Stream? stream))
        {
            return opened.Error.Kind == ErrorKind.NotFound ? Changed : $"it can't be written: {opened.Error.Message}";
        }

        byte[] now = new byte[source.MetaBytes!.Length + 1];
        try
        {
            using (stream)
            {
                int length = stream.ReadAtLeast(now, now.Length, throwOnEndOfStream: false);
                return now.AsSpan(0, length).SequenceEqual(source.MetaBytes) ? null : Changed;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"it can't be written: {exception.Message}";
        }
    }

    /// <summary>Names the orphans that can belong to a source, for the end of a sentence.</summary>
    private static string Name(VfsPath[] orphans) =>
        orphans.Length == 0 ? string.Empty
        : $": {string.Join(", ", orphans.Take(MaxNamed).Select(o => $"'{o.RelativePath}'"))}{(orphans.Length > MaxNamed ? $" and {orphans.Length - MaxNamed} more" : string.Empty)} may be its own";

    private bool IsCancelled(CancellationToken cancellation)
    {
        Findings |= cancellation.IsCancellationRequested ? CookFindings.Cancelled : CookFindings.None;
        return (Findings & CookFindings.Cancelled) != 0;
    }

    private CookDiagnostic Unwritten(VfsPath sidecar, EngineError error) =>
        Problem(sidecar, "BEC1016", $"it can't be written: {error.Message}", CookFindings.OutputFailed);

    private CookDiagnostic Problem(VfsPath file, string code, string message, CookFindings finding)
    {
        Findings |= finding;
        return new CookDiagnostic(new ImportDiagnostic { Severity = DiagnosticSeverity.Error, Code = code, Message = message, File = file }, null, default, null);
    }
}
