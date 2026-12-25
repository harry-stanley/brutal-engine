using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Cook.Assets;

/// <summary>What is in an assets folder, found before anything is imported (docs/design/asset-pipeline.md, section 4, "Steps").</summary>
/// <param name="Sources">The sources that can be imported or need a sidecar first, in the ordinal order of their paths.</param>
/// <param name="Orphans">The sidecars that have no file, in that order. They weren't read.</param>
/// <param name="Findings">What went wrong. After <see cref="CookFindings.Cancelled"/> the rest isn't complete.</param>
/// <param name="IsComplete">
/// Whether every sidecar was seen, and its source too. Not after a cancellation, a folder that couldn't be listed, is a link
/// or has a name that a path can't hold, a sidecar with such a name, or a source that has a sidecar and can't be found, as it
/// may have been moved during the scan. There can be orphans then that aren't in the list. A sidecar whose name isn't UTF-8,
/// which Linux allows, is never seen, because the file system doesn't list it, and doesn't count here.
/// </param>
internal sealed record SourceScan(IReadOnlyList<SourceEntry> Sources, IReadOnlyList<VfsPath> Orphans, CookFindings Findings, bool IsComplete)
{
    /// <summary>Says that a source isn't a file, or not any more.</summary>
    internal const string NotFound = "it can't be found: it was deleted, or is a link whose target is missing or can't be reached";

    /// <summary>Walks the folder at <c>res://</c> and reads its sidecars. Nothing is written.</summary>
    /// <param name="files">The mounted folder. Each folder in it is listed once.</param>
    /// <param name="registry">The importers, frozen. No importer is asked anything.</param>
    /// <param name="locked">Whether a sidecar that is missing is an error, because none may be created.</param>
    /// <param name="printer">
    /// Gets every problem at the end, in the ordinal order of the paths that the lines show, which is that of their UTF-16
    /// units, and the shared ids last. What was found before a cancellation is printed too.
    /// </param>
    /// <param name="cancellation">Looked at before each folder, each file in it and each sidecar that is read.</param>
    /// <returns>
    /// <para>
    /// The sources, the orphans and the findings, whatever order the file system lists files in. A source is a file that an
    /// importer claims or that has a sidecar. Names are compared letter by letter on every system. Other files are passed
    /// over, and so are those that <see cref="DirectoryFileSystem"/> makes while it writes and a file called just
    /// <c>.meta</c>.
    /// </para>
    /// <para>
    /// These are <see cref="CookFindings.AssetErrors"/>, and the scan goes on after each. The source isn't in the result then:
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// <c>BEC1015</c>: a folder that can't be listed or is a link (<see cref="CookFindings.MissingInput"/> when it is
    /// <c>res://</c> itself); a name that a <see cref="VfsPath"/> can't hold, unless it is a file's that would be passed over;
    /// a source that is a link and leads nowhere, or that is gone since its folder was listed; one whose sidecar's path would
    /// be too long; a folder with the name of a source's sidecar; and a sidecar that can't be read.
    /// </description></item>
    /// <item><description>
    /// <c>BEC1002</c> and <c>BEC1006</c>: a sidecar that is malformed, or of a newer version. <c>BEC1004</c>: one whose
    /// importer isn't registered.
    /// </description></item>
    /// <item><description>
    /// <c>BEC1005</c>: an orphan. That is a sidecar with no file, also when a folder has the file's name, one whose ending
    /// isn't in lower case, and a sidecar's own.
    /// </description></item>
    /// <item><description>
    /// <c>BEC1003</c>: an id in several sidecars, once per id, at the last of them. Each sidecar that has its file and could
    /// be parsed counts.
    /// </description></item>
    /// </list>
    /// <para>
    /// A source without a sidecar is <c>BEC1014</c>, an info and no finding, when its importer can't choose settings by
    /// itself. Otherwise it is <c>BEC1001</c> and <see cref="CookFindings.LockedFindings"/> with <paramref name="locked"/>, and
    /// in the result as <see cref="SourceState.NeedsMeta"/> without.
    /// </para>
    /// </returns>
    /// <exception cref="InvalidOperationException"><paramref name="registry"/> isn't frozen, which shows at the first file that could be a source.</exception>
    public static SourceScan Run(VirtualFileSystem files, ImporterRegistry registry, bool locked, DiagnosticPrinter printer, CancellationToken cancellation) =>
        new Scan(files, registry, locked, cancellation).Run(printer);

    /// <summary>One scan, and what it has found so far.</summary>
    private sealed class Scan(VirtualFileSystem files, ImporterRegistry registry, bool locked, CancellationToken cancellation)
    {
        private const string Sidecar = ".meta";

        // The limits that VfsPath documents, in UTF-8.
        private const int MaxNameBytes = 255;
        private const int MaxPathBytes = 1024;

        // The most sidecars that the line about a shared id names.
        private const int MaxNamed = 8;

        private static readonly SearchValues<char> _hexadecimal = SearchValues.Create("0123456789abcdef");

        private readonly List<SourceEntry> _sources = [];
        private readonly List<VfsPath> _orphans = [];
        private readonly List<CookDiagnostic> _problems = [];

        // The sources that have a sidecar, with its path; and the sidecars that could be parsed, in the order of the paths.
        private readonly List<(VfsPath Source, VfsPath Sidecar)> _unread = [];
        private readonly List<(VfsPath Sidecar, AssetMeta Meta)> _parsed = [];
        private CookFindings _findings;
        private bool _isComplete = true;

        public SourceScan Run(DiagnosticPrinter printer)
        {
            Walk();
            ReadSidecars();
            CookDiagnostic[] shared = [.. FindSharedIds()];
            foreach (CookDiagnostic problem in InOrder(_problems, p => p.Diagnostic.File!.Value).Concat(shared))
            {
                printer.Print(problem);
            }

            return new SourceScan([.. InOrder(_sources, s => s.Path)], [.. InOrder(_orphans, o => o)], _findings, _isComplete);
        }

        /// <summary>Sorts by path. What has the same path keeps its order.</summary>
        private static IEnumerable<T> InOrder<T>(IEnumerable<T> items, Func<T, VfsPath> pathOf) =>
            items.OrderBy(item => pathOf(item).RelativePath, StringComparer.Ordinal);

        /// <summary>Goes through every folder, with a stack of its own, because a tree can be deep.</summary>
        private void Walk()
        {
            Stack<VfsPath> folders = new([VfsPath.Parse("res://")]);
            while (folders.TryPop(out VfsPath folder) && !IsCancelled())
            {
                Result<IReadOnlyList<VfsEntry>> listed = files.List(folder);
                if (!listed.TryGetValue(out IReadOnlyList<VfsEntry>? entries))
                {
                    ReportUnlisted(folder, listed.Error);
                    continue;
                }

                Dictionary<string, VfsEntryKind> siblings = new(StringComparer.Ordinal);
                foreach (VfsEntry entry in entries)
                {
                    siblings[entry.Name] = entry.Kind;
                }

                // By name, so that several problems of one folder have the same order on every system.
                foreach ((string name, VfsEntryKind kind) in siblings.OrderBy(e => e.Key, StringComparer.Ordinal))
                {
                    if (IsCancelled())
                    {
                        return;
                    }

                    if (kind == VfsEntryKind.Directory)
                    {
                        if (PathIn(folder, name) is { } inner)
                        {
                            folders.Push(inner);
                        }
                        else
                        {
                            _isComplete = false;
                            ReportName(folder, name);
                        }
                    }
                    else if (!IsTemporary(name) && !name.Equals(Sidecar, StringComparison.OrdinalIgnoreCase))
                    {
                        LookAtFile(folder, name, siblings);
                    }
                }
            }
        }

        /// <summary>Decides what a file is, from its name and those beside it.</summary>
        private void LookAtFile(VfsPath folder, string name, Dictionary<string, VfsEntryKind> siblings)
        {
            VfsEntryKind sidecar = siblings.GetValueOrDefault(name + Sidecar);
            if (PathIn(folder, name) is not { } path)
            {
                _isComplete &= !IsSidecar(name);
                if (IsSidecar(name) || sidecar == VfsEntryKind.File || IsClaimed(name))
                {
                    ReportName(folder, name);
                }
            }
            else if (IsSidecar(name))
            {
                LookAtSidecar(path, siblings);
            }
            else if (registry.FindForPath(path) is { } claim)
            {
                LookAtSource(path, sidecar, claim);
            }
            else if (sidecar == VfsEntryKind.File)
            {
                LookAtSource(path, sidecar, null);
            }
        }

        /// <summary>Reports a sidecar that belongs to no file. One that does is read with its source.</summary>
        private void LookAtSidecar(VfsPath path, Dictionary<string, VfsEntryKind> siblings)
        {
            string source = path.Name[..^Sidecar.Length];
            string? problem = !path.Name.EndsWith(Sidecar, StringComparison.Ordinal) ? "a sidecar's name ends in .meta in lower case: rename it"
                : IsSidecar(source) ? $"'{source}' is a sidecar itself and can't have one: delete it"
                : siblings.GetValueOrDefault(source) != VfsEntryKind.File || IsTemporary(source) ? $"there is no file '{source}' beside it: move it to its file, or delete it"
                : null;
            if (problem is not null)
            {
                _orphans.Add(path);
                Report(path, "BEC1005", problem);
            }
        }

        /// <summary>Notes a source: one whose sidecar is to be read, one that needs a sidecar, or a problem.</summary>
        /// <param name="path">The source.</param>
        /// <param name="sidecar">What has the sidecar's name.</param>
        /// <param name="claim">The importer that claims the source. Null only when there is a sidecar.</param>
        private void LookAtSource(VfsPath path, VfsEntryKind sidecar, RegisteredImporter? claim)
        {
            // First, so that no sidecar is made for a link that an editor uses as a lock and soon deletes. One that has a
            // sidecar is looked at when that is read.
            if (sidecar != VfsEntryKind.File && IsGone(path))
            {
                Report(path, "BEC1015", NotFound);
            }
            else if (!VfsPath.TryParse($"{path}{Sidecar}", out VfsPath metaPath))
            {
                Report(path, "BEC1015", "its name or path is too long for a .meta sidecar beside it");
            }
            else if (sidecar == VfsEntryKind.Directory)
            {
                Report(metaPath, "BEC1015", "a folder has the name of this sidecar: rename it");
            }
            else if (sidecar == VfsEntryKind.File || claim is null)
            {
                _unread.Add((path, metaPath));
            }
            else if (!claim.Info.CreatesMetaAutomatically)
            {
                string message = $"the importer '{claim.Info.Id}' needs settings for it: run brutal-cook meta <file> --settings <json>";
                Add(new ImportDiagnostic { Severity = DiagnosticSeverity.Info, Code = "BEC1014", Message = message, File = path }, CookFindings.None);
            }
            else if (locked)
            {
                Report(path, "BEC1001", "it has no .meta sidecar, and --locked creates none", CookFindings.LockedFindings);
            }
            else
            {
                _sources.Add(new SourceEntry(path, metaPath, SourceState.NeedsMeta, claim.Importer, null, null));
            }
        }

        /// <summary>Whether there is nothing at a source's path, or a link that leads nowhere.</summary>
        private bool IsGone(VfsPath source) => files.GetEntryKind(source).TryGetValue(out VfsEntryKind kind) && kind == VfsEntryKind.None;

        /// <summary>
        /// Reads the sidecars of the sources that have one, in the order of the sidecars' own paths: a.png-b.png.meta comes
        /// before a.png.meta, although a.png comes before a.png-b.png.
        /// </summary>
        private void ReadSidecars()
        {
            foreach ((VfsPath source, VfsPath sidecar) in InOrder(_unread, u => u.Sidecar))
            {
                if (IsCancelled())
                {
                    return;
                }

                // Every folder has been listed now. So when a source was moved to a folder that was listed after its own, and
                // is a new source there, it is gone here, and this sidecar is an orphan by now.
                if (IsGone(source))
                {
                    _isComplete = false;
                    Report(source, "BEC1015", NotFound);
                    continue;
                }

                // Reads no more than the limit, however long the file is.
                ReadRecorder reads = new();
                Result<ReadOnlyMemory<byte>> read = ImportContext.ReadWhole(files, reads, sidecar, AssetMeta.MaxBytes, nameof(AssetMeta.MaxBytes));
                if (!read.TryGetValue(out ReadOnlyMemory<byte> bytes))
                {
                    // Only a file that is too long is recorded without having been read.
                    bool isTooLong = reads.Find(sidecar) is { Kind: ImportReadKind.File };
                    Report(
                        sidecar,
                        isTooLong ? "BEC1002" : "BEC1015",
                        isTooLong ? $"the sidecar is longer than the limit of {AssetMeta.MaxBytes} bytes" : $"it can't be read: {read.Error.Message}");
                }
                else if (!AssetMeta.Read(bytes.Span, sidecar, out ImportDiagnostic problem).TryGetValue(out AssetMeta? meta))
                {
                    Add(problem, CookFindings.AssetErrors);
                }
                else
                {
                    _parsed.Add((sidecar, meta));
                    if (registry.FindById(meta.Importer) is { } registered)
                    {
                        _sources.Add(new SourceEntry(source, sidecar, SourceState.Ready, registered.Importer, meta, bytes.ToArray()));
                    }
                    else
                    {
                        string known = string.Join(", ", registry.Ids.Select(id => $"'{id}'"));
                        Report(sidecar, "BEC1004", $"the importer '{meta.Importer}' isn't registered; {(known.Length == 0 ? "no importer is" : $"registered are {known}")}");
                    }
                }
            }
        }

        /// <summary>Takes the sources that share an id out, and gives the problem of each such id.</summary>
        /// <returns>The problems, by the last sidecar that has the id and then by the id's place in it.</returns>
        private List<CookDiagnostic> FindSharedIds()
        {
            Dictionary<AssetId, List<VfsPath>> sidecarsOf = [];
            foreach ((VfsPath sidecar, AssetId id) in _parsed.SelectMany(p => p.Meta.Assets, (p, asset) => (p.Sidecar, asset.Id)))
            {
                if (!sidecarsOf.TryAdd(id, [sidecar]))
                {
                    sidecarsOf[id].Add(sidecar);
                }
            }

            HashSet<VfsPath> sharing = [];
            List<CookDiagnostic> problems = [];
            foreach ((VfsPath sidecar, AssetId id) in _parsed.SelectMany(p => p.Meta.Assets, (p, asset) => (p.Sidecar, asset.Id)))
            {
                List<VfsPath> all = sidecarsOf[id];
                if (all.Count > 1 && all[^1] == sidecar)
                {
                    sharing.UnionWith(all);
                    string named = string.Join(", ", all.Take(MaxNamed).Select(s => $"'{s.RelativePath}'"));
                    string message = $"the id {id} is in {all.Count} sidecars: {named}{(all.Count > MaxNamed ? $" and {all.Count - MaxNamed} more" : string.Empty)}";
                    ImportDiagnostic diagnostic = new() { Severity = DiagnosticSeverity.Error, Code = "BEC1003", Message = message, File = sidecar };
                    problems.Add(new CookDiagnostic(diagnostic, null, id, null));
                    _findings |= CookFindings.AssetErrors;
                }
            }

            _ = _sources.RemoveAll(s => sharing.Contains(s.MetaPath));
            return problems;
        }

        /// <summary>Gives the path of an entry, or null when its name or the path breaks a rule of <see cref="VfsPath"/>.</summary>
        private static VfsPath? PathIn(VfsPath folder, string name)
        {
            // The parser would take a name such as "." or "a/b" for something else.
            return VfsPath.TryParse(StartOf(folder) + name, out VfsPath path) && string.Equals(path.Name, name, StringComparison.Ordinal) ? path : null;
        }

        /// <summary>Gives what stands in front of a name in a folder.</summary>
        private static string StartOf(VfsPath folder) => folder.RelativePath.Length == 0 ? "res://" : $"{folder}/";

        /// <summary>Whether an importer would claim a file, if its name could be part of a path.</summary>
        private bool IsClaimed(string name)
        {
            for (int dot = name.IndexOf('.', 1); dot > 0; dot = name.IndexOf('.', dot + 1))
            {
                if (VfsPath.TryParse($"res://x{name.AsSpan(dot)}", out VfsPath path) && registry.FindForPath(path) is not null)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether a name has a sidecar's ending, in whatever letters.</summary>
        private static bool IsSidecar(string name) => name.EndsWith(Sidecar, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Whether a name is one that <see cref="DirectoryFileSystem"/> gives a file until it is written: a dot, 16
        /// hexadecimal digits in lower case and <c>.betmp</c>.
        /// </summary>
        private static bool IsTemporary(string name) =>
            name.Length == 23
            && name[0] == '.'
            && !name.AsSpan(1, 16).ContainsAnyExcept(_hexadecimal)
            && name.EndsWith(".betmp", StringComparison.Ordinal);

        private bool IsCancelled()
        {
            if (!cancellation.IsCancellationRequested)
            {
                return false;
            }

            _findings |= CookFindings.Cancelled;
            _isComplete = false;
            return true;
        }

        private void ReportUnlisted(VfsPath folder, EngineError error)
        {
            _isComplete = false;
            string message = error.Kind == ErrorKind.Unsupported ? error.Message : $"the folder can't be listed: {error.Message}";
            Report(folder, "BEC1015", message, folder.RelativePath.Length == 0 ? CookFindings.MissingInput : CookFindings.AssetErrors);
        }

        private void ReportName(VfsPath folder, string name)
        {
            int bytes = Encoding.UTF8.GetByteCount(name);
            bool isTooLong = bytes > MaxNameBytes || Encoding.UTF8.GetByteCount(StartOf(folder)) + bytes > MaxPathBytes;
            Report(folder, "BEC1015", $"'{name}' can't be part of a path: {(isTooLong ? "its name or path is too long" : "rename it")}");
        }

        private void Report(VfsPath file, string code, string message, CookFindings finding = CookFindings.AssetErrors) =>
            Add(new ImportDiagnostic { Severity = DiagnosticSeverity.Error, Code = code, Message = message, File = file }, finding);

        private void Add(in ImportDiagnostic diagnostic, CookFindings finding)
        {
            _problems.Add(new CookDiagnostic(diagnostic, null, default, null));
            _findings |= finding;
        }
    }
}
