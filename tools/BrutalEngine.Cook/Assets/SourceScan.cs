using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Importers;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Cook.Assets;

/// <summary>What is in an assets folder, found before anything is imported (docs/design/asset-pipeline.md, section 4, "Steps").</summary>
/// <param name="Sources">The files that an importer claims, in the ordinal order of their paths.</param>
/// <param name="Findings">What went wrong. After <see cref="CookFindings.Cancelled"/> the rest isn't complete.</param>
internal sealed record SourceScan(IReadOnlyList<VfsPath> Sources, CookFindings Findings)
{
    /// <summary>Walks the folder at <c>res://</c>. Nothing is written.</summary>
    /// <param name="files">The mounted folder. Each folder in it is listed once.</param>
    /// <param name="registry">The importers, frozen.</param>
    /// <param name="printer">
    /// Gets every problem at the end, in the ordinal order of the paths that the lines show, which is that of their UTF-16
    /// units. What was found before a cancellation is printed too.
    /// </param>
    /// <param name="cancellation">Looked at before each folder and each file.</param>
    /// <returns>
    /// The sources, whatever order the file system lists them in, and the findings. A folder that can't be listed or is a
    /// link is a <c>BEC1015</c>, and so is a name that a <see cref="VfsPath"/> can't hold, unless it is a file's that no
    /// importer would claim. The walk goes on after each. They are <see cref="CookFindings.AssetErrors"/>, but
    /// <see cref="CookFindings.MissingInput"/> when it is <c>res://</c> itself that can't be listed. Files that no importer
    /// claims, and those that <see cref="DirectoryFileSystem"/> makes while it writes, are passed over.
    /// </returns>
    /// <exception cref="InvalidOperationException"><paramref name="registry"/> isn't frozen, which shows at the first file.</exception>
    public static SourceScan Run(VirtualFileSystem files, ImporterRegistry registry, DiagnosticPrinter printer, CancellationToken cancellation) =>
        new Scan(files, registry, cancellation).Run(printer);

    /// <summary>One scan, and what it has found so far.</summary>
    private sealed class Scan(VirtualFileSystem files, ImporterRegistry registry, CancellationToken cancellation)
    {
        private static readonly SearchValues<char> _hexadecimal = SearchValues.Create("0123456789abcdef");

        private readonly List<VfsPath> _sources = [];
        private readonly List<CookDiagnostic> _problems = [];
        private CookFindings _findings;

        public SourceScan Run(DiagnosticPrinter printer)
        {
            Walk();
            foreach (CookDiagnostic problem in InOrder(_problems, p => p.Diagnostic.File!.Value))
            {
                printer.Print(problem);
            }

            return new SourceScan([.. InOrder(_sources, s => s)], _findings);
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

                // By name, so that several problems of one folder have the same order on every system.
                foreach (VfsEntry entry in entries.OrderBy(e => e.Name, StringComparer.Ordinal))
                {
                    if (IsCancelled())
                    {
                        return;
                    }

                    bool isFolder = entry.Kind == VfsEntryKind.Directory;
                    if (!isFolder && IsTemporary(entry.Name))
                    {
                        continue;
                    }

                    if (PathIn(folder, entry.Name) is not { } path)
                    {
                        if (isFolder || IsClaimed(entry.Name))
                        {
                            Report(folder, $"'{entry.Name}' can't be part of a path: rename it");
                        }
                    }
                    else if (isFolder)
                    {
                        folders.Push(path);
                    }
                    else if (registry.TryGetForPath(path, out _))
                    {
                        _sources.Add(path);
                    }
                }
            }
        }

        /// <summary>Gives the path of an entry, or null when its name or the path breaks a rule of <see cref="VfsPath"/>.</summary>
        private static VfsPath? PathIn(VfsPath folder, string name)
        {
            // The parser would take a name such as "." or "a/b" for something else.
            string start = folder.RelativePath.Length == 0 ? "res://" : $"{folder}/";
            return VfsPath.TryParse(start + name, out VfsPath path) && string.Equals(path.Name, name, StringComparison.Ordinal) ? path : null;
        }

        /// <summary>Whether an importer would claim a file, if its name could be part of a path.</summary>
        private bool IsClaimed(string name)
        {
            for (int dot = name.IndexOf('.', 1); dot > 0; dot = name.IndexOf('.', dot + 1))
            {
                if (VfsPath.TryParse($"res://x{name.AsSpan(dot)}", out VfsPath path) && registry.TryGetForPath(path, out _))
                {
                    return true;
                }
            }

            return false;
        }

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
            return true;
        }

        private void ReportUnlisted(VfsPath folder, EngineError error) => Report(
            folder,
            error.Kind == ErrorKind.Unsupported ? error.Message : $"the folder can't be listed: {error.Message}",
            folder.RelativePath.Length == 0 ? CookFindings.MissingInput : CookFindings.AssetErrors);

        private void Report(VfsPath file, string message, CookFindings finding = CookFindings.AssetErrors)
        {
            ImportDiagnostic diagnostic = new() { Severity = DiagnosticSeverity.Error, Code = "BEC1015", Message = message, File = file };
            _problems.Add(new CookDiagnostic(diagnostic, null, default, null));
            _findings |= finding;
        }
    }
}
