using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Assets.Internal;

/// <summary>
/// Finds the assets that the <c>.meta</c> sidecars at <c>res://</c> declare, when a database in development mode is created
/// (docs/design/assets.md section 7, "Sources"). The cook tool's scan has the same rules for names, so that both agree about
/// one folder.
/// </summary>
/// <param name="files">The files.</param>
/// <param name="importer">The importer that reads the sidecars.</param>
internal sealed class SourceScan(VirtualFileSystem files, IAssetImporter importer)
{
    private const string Sidecar = ".meta";

    // res:// is one of them.
    private const int MaxFolders = 100_000;

    // The most paths that one line of the log names.
    private const int MaxNamed = 8;

    // The most characters of an exception's text in the log.
    private const int MaxExceptionChars = 1_024;

    private static readonly SearchValues<char> _hexadecimal = SearchValues.Create("0123456789abcdef");

    // The path that each line names, and the line.
    private readonly List<(string Path, string Line)> _problems = [];

    // The path of a sidecar is made only after the walk: one that comes to no end finds the same sidecars again and again.
    private readonly List<(VfsPath Folder, string Name)> _sidecars = [];

    // The first files without a sidecar, one more than are named at most, and the number of all.
    private readonly SortedSet<string> _others = new(StringComparer.Ordinal);
    private int _otherCount;

    /// <summary>Walks <c>res://</c>, reads every sidecar, and logs what is wrong with them. Imports nothing.</summary>
    /// <param name="files">The files.</param>
    /// <param name="importer">The importer that reads the sidecars, in the ordinal order of their paths.</param>
    /// <param name="log">
    /// Gets an error for each problem, in the ordinal order of the paths they name, then one for each id that is declared more
    /// than once, and then one line about the files that have no sidecar.
    /// </param>
    /// <returns>
    /// The assets. Or the file system's error when <c>res://</c> can't be listed, or <see cref="ErrorKind.Unsupported"/> when
    /// there are too many folders. Nothing is logged then.
    /// </returns>
    /// <remarks>An exception from the importer is one of the problems. One from the file system or the log reaches the caller.</remarks>
    internal static Result<SourceCatalogue> Run(VirtualFileSystem files, IAssetImporter importer, LogCategory log)
    {
        SourceScan scan = new(files, importer);
        if (scan.Walk().TryGetError(out EngineError error))
        {
            return error;
        }

        List<(AssetSource Asset, VfsPath MetaPath)> declared = scan.ReadSidecars();
        foreach ((string _, string line) in scan._problems.OrderBy(problem => problem.Path, StringComparer.Ordinal))
        {
            log.Error($"{line}");
        }

        Dictionary<AssetId, SourceAsset> assets = [];
        foreach (IGrouping<AssetId, (AssetSource Asset, VfsPath MetaPath)> same in declared.GroupBy(d => d.Asset.Id))
        {
            string? clash = null;
            int count = same.Count();
            if (count > 1)
            {
                clash = $"is declared {count} times: in {Name(same.Take(MaxNamed).Select(d => d.MetaPath.ToString()), count)}";
                log.Error($"Asset {same.Key} can't be loaded, because it {clash}");
            }

            AssetSource first = same.First().Asset;
            assets.Add(same.Key, new SourceAsset(first.Kind, first.SourcePath, clash));
        }

        if (scan._otherCount > 0)
        {
            log.Information($"Files under res:// without a {Sidecar} sidecar, which aren't assets: {scan._otherCount}: {Name(scan._others.Take(MaxNamed), scan._otherCount)}");
        }

        Dictionary<string, AssetId> firstIds = [];
        foreach ((AssetSource asset, _) in declared)
        {
            firstIds.TryAdd(asset.SourcePath.RelativePath, asset.Id);
        }

        return new SourceCatalogue(assets, firstIds);
    }

    /// <summary>Goes through every folder, with a stack of its own, because a tree can be deep.</summary>
    private Result Walk()
    {
        Stack<VfsPath> folders = new([VfsPath.Parse("res://")]);
        for (int count = 1; folders.TryPop(out VfsPath folder); count++)
        {
            if (count > MaxFolders)
            {
                return new EngineError(ErrorKind.Unsupported, string.Create(
                    CultureInfo.InvariantCulture,
                    $"res:// has more than {MaxFolders} folders, as when two links lead to a folder above them: the scan stopped at {folder}"));
            }

            Result<IReadOnlyList<VfsEntry>> listed = files.List(folder);
            if (!listed.TryGetValue(out IReadOnlyList<VfsEntry>? entries))
            {
                if (count == 1)
                {
                    return listed.Error;
                }

                Report(folder, $"the folder can't be listed, so nothing in it is an asset: {listed.Error.Message}");
                continue;
            }

            // The last one comes off the stack first, so this is the ordinal order of the names.
            foreach (VfsEntry inner in entries.Where(entry => entry.Kind == VfsEntryKind.Directory).OrderByDescending(entry => entry.Name, StringComparer.Ordinal))
            {
                if (TryPathOrReport(folder, inner.Name, out VfsPath path))
                {
                    folders.Push(path);
                }
            }

            var names = entries.Where(entry => entry.Kind == VfsEntryKind.File).Select(entry => entry.Name).ToHashSet(StringComparer.Ordinal);
            foreach (string name in names)
            {
                LookAtFile(folder, name, names);
            }
        }

        return Result.Success;
    }

    /// <summary>Decides what a file is, from its name and those of the files beside it.</summary>
    private void LookAtFile(VfsPath folder, string name, HashSet<string> names)
    {
        if (IsTemporary(name) || name.Equals(Sidecar, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!IsSidecar(name))
        {
            // One with a sidecar needs a path too, or its sidecar would be read for nothing.
            if (names.Contains(name + Sidecar))
            {
                _ = TryPathOrReport(folder, name, out _);
            }
            else if (TryPath(folder, name, out VfsPath other))
            {
                _otherCount++;
                _others.Add(other.ToString());
                if (_others.Count > MaxNamed)
                {
                    _others.Remove(_others.Max!);
                }
            }

            return;
        }

        string source = name[..^Sidecar.Length];
        if (!TryPathOrReport(folder, name, out VfsPath path))
        {
            return;
        }

        string? problem = !name.EndsWith(Sidecar, StringComparison.Ordinal) ? "a sidecar's name ends in .meta in lower case, so this one isn't read: rename it"
            : IsSidecar(source) ? $"'{source}' is a sidecar itself and can't have one, so this one isn't read: delete it"
            : !names.Contains(source) || IsTemporary(source) ? $"there is no file '{source}' beside it, so this sidecar isn't read: move it to its file, or delete it"
            : null;
        if (problem is not null)
        {
            Report(path, problem);
        }
        else if (TryPath(folder, source, out _))
        {
            // Otherwise the file's own name is reported.
            _sidecars.Add((folder, name));
        }
    }

    /// <summary>Reads the sidecars in the ordinal order of their paths.</summary>
    /// <returns>Every asset that they declare, in that order and then in that of the sidecar.</returns>
    private List<(AssetSource Asset, VfsPath MetaPath)> ReadSidecars()
    {
        List<(AssetSource Asset, VfsPath MetaPath)> declared = [];
        foreach (string text in _sidecars.Select(sidecar => TextOf(sidecar.Folder, sidecar.Name)).Order(StringComparer.Ordinal))
        {
            var metaPath = VfsPath.Parse(text);
            Result<AssetSource[]> read = ReadSidecar(metaPath, VfsPath.Parse(text[..^Sidecar.Length]));
            if (read.TryGetValue(out AssetSource[]? assets))
            {
                declared.AddRange(assets.Select(asset => (asset, metaPath)));
            }
            else
            {
                Report(metaPath, $"the assets of this sidecar aren't loaded: {read.Error.Message}");
            }
        }

        return declared;
    }

    /// <summary>Asks the importer for one sidecar, and takes whatever breaks its contract for a failure.</summary>
    private Result<AssetSource[]> ReadSidecar(VfsPath metaPath, VfsPath source)
    {
        try
        {
            Result<IReadOnlyList<AssetSource>> read = importer.ReadMeta(files, metaPath);
            if (!read.IsSuccess)
            {
                return read.Error;
            }

            if (read.Value is null)
            {
                return new EngineError(ErrorKind.InvalidData, $"{importer.GetType()} returned null");
            }

            // A copy, because the list is the importer's code too.
            AssetSource[] copy = [.. read.Value];
            int bad = Array.FindIndex(copy, asset => asset.Id.IsNone || asset.Kind.IsDefault || asset.SourcePath != source);
            return bad < 0 ? copy : new EngineError(ErrorKind.InvalidData, $"{importer.GetType()} gave an asset without an id or a kind, or of another source: {copy[bad]}");
        }
#pragma warning disable CA1031 // An importer that throws is a bug in it, and the game goes on without this sidecar's assets.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            return new EngineError(ErrorKind.Unspecified, $"{importer.GetType()} threw: {ExceptionText.Cut(ExceptionText.Full(exception), MaxExceptionChars)}");
        }
    }

    /// <summary>Gives the path of an entry, when its name can be part of one.</summary>
    private static bool TryPath(VfsPath folder, string name, out VfsPath path) =>

        // The parser would take a name such as "." or "a/b" for something else.
        VfsPath.TryParse(TextOf(folder, name), out path) && string.Equals(path.Name, name, StringComparison.Ordinal);

    /// <summary>Gives the path of an entry, or reports that its name can't be part of one.</summary>
    private bool TryPathOrReport(VfsPath folder, string name, out VfsPath path)
    {
        if (TryPath(folder, name, out path))
        {
            return true;
        }

        string text = TextOf(folder, name);
        string problem = $"The file system lists '{name}' as one name.";
        try
        {
            _ = VfsPath.Parse(text);
        }
        catch (ArgumentException broken)
        {
            // Names the rule, and escapes the name.
            problem = broken.Message;
        }

        _problems.Add((text, $"{folder}: an entry is left out, because its name can't be part of a path: rename it. {problem}"));
        return false;
    }

    private void Report(VfsPath path, string problem) => _problems.Add((path.ToString(), $"{path}: {problem}"));

    private static string TextOf(VfsPath folder, string name) => folder.RelativePath.Length == 0 ? $"{folder}{name}" : $"{folder}/{name}";

    /// <summary>Whether a name has a sidecar's ending, in whatever letters.</summary>
    private static bool IsSidecar(string name) => name.EndsWith(Sidecar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a name is one that <see cref="DirectoryFileSystem"/> gives a file until it is written: a dot, 16 hexadecimal
    /// digits in lower case and <c>.betmp</c>.
    /// </summary>
    private static bool IsTemporary(string name) =>
        name.Length == 23
        && name[0] == '.'
        && !name.AsSpan(1, 16).ContainsAnyExcept(_hexadecimal)
        && name.EndsWith(".betmp", StringComparison.Ordinal);

    /// <summary>Joins the first paths, and says how many more there are.</summary>
    private static string Name(IEnumerable<string> first, int count) =>
        string.Join(", ", first) + (count > MaxNamed ? string.Create(CultureInfo.InvariantCulture, $" and {count - MaxNamed} more") : "");
}
