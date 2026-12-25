using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>An assets folder in memory at <c>res://</c>, an importer for it, and a log that keeps every line.</summary>
internal sealed class SourceRig : IDisposable
{
    public SourceRig()
    {
        Logger = new(new LoggerOptions { Sinks = [Sink], MinimumLevel = LogLevel.Trace });
        Files.Mount("res", Folder);
    }

    public RecordingSink Sink { get; } = new();

    public Logger Logger { get; }

    public SourceFolder Folder { get; } = new();

    public VirtualFileSystem Files { get; } = new();

    public FakeImporter Importer { get; } = new();

    /// <summary>For a database in development mode without worker threads.</summary>
    public AssetDatabaseOptions Options => new() { Logger = Logger, Files = Files, Importer = Importer, WorkerCount = 0 };

    public static VfsPath Path(string relative) => VfsPath.Parse($"res://{relative}");

    /// <summary>Adds empty files, and the folders on the way.</summary>
    public SourceRig Add(params ReadOnlySpan<string> paths)
    {
        foreach (string path in paths)
        {
            Folder.Memory.WriteAllBytes(path, []).ThrowIfFailed();
        }

        return this;
    }

    /// <summary>Adds a file and its sidecar, which declares these assets.</summary>
    public SourceRig AddSource(string path, params (AssetId Id, string Kind)[] assets)
    {
        Importer.Sidecars[$"{path}.meta"] = () => assets.Select(asset => new AssetSource(asset.Id, AssetKind.FromCode(asset.Kind), Path(path))).ToArray();
        return Add(path, $"{path}.meta");
    }

    /// <summary>Adds a source with one asset, and what its import gives.</summary>
    public SourceRig AddImport(string path, AssetId id, string kind, ReadOnlyMemory<byte> data, params AssetId[] dependencies)
    {
        Importer.Assets[id] = _ => new ImportedAsset { Data = data, Dependencies = dependencies };
        return AddSource(path, (id, kind));
    }

    public void Dispose() => Logger.Dispose();
}

/// <summary>Files in memory whose lists a test can change. The database has no business to do anything but list, and an importer to read.</summary>
internal sealed class SourceFolder : IFileSystem
{
    public InMemoryFileSystem Memory { get; } = new();

    /// <summary>What the list of a folder is, given its path; <see langword="null"/> for the one of <see cref="Memory"/>.</summary>
    public Func<string, Result<IReadOnlyList<VfsEntry>>?> Listing { get; set; } = _ => null;

    public bool IsReadOnly => true;

    public Result<IReadOnlyList<VfsEntry>> List(string relativePath) => Listing(relativePath) ?? Memory.List(relativePath);

    public Result<VfsEntryKind> GetEntryKind(string relativePath) => throw new NotSupportedException();

    public Result<byte[]> ReadAllBytes(string relativePath) => Memory.ReadAllBytes(relativePath);

    public Result<Stream> OpenRead(string relativePath) => throw new NotSupportedException();

    public Result WriteAllBytes(string relativePath, ReadOnlySpan<byte> contents) => throw new NotSupportedException();

    public Result Delete(string relativePath) => throw new NotSupportedException();

    public Result CreateDirectory(string relativePath) => throw new NotSupportedException();
}

/// <summary>An importer that answers from tables and records its calls. Several threads may import at once.</summary>
internal sealed class FakeImporter : IAssetImporter, IDisposable
{
    /// <summary>What <see cref="ReadMeta"/> does for a sidecar, by its path relative to <c>res://</c>.</summary>
    public Dictionary<string, Func<Result<IReadOnlyList<AssetSource>>>> Sidecars { get; } = [];

    /// <summary>The sidecars that were read, in that order.</summary>
    public List<string> Read { get; } = [];

    /// <summary>The files that the last sidecar was to be read from.</summary>
    public VirtualFileSystem? Files { get; private set; }

    public int Disposals { get; private set; }

    /// <summary>What <see cref="Import"/> does for an asset. It throws for one that isn't here.</summary>
    public Dictionary<AssetId, Func<AssetImportRequest, Result<ImportedAsset>>> Assets { get; } = [];

    /// <summary>What was imported, in that order, and on which thread. Read when nothing is being imported.</summary>
    public List<AssetImportRequest> Imports { get; } = [];

    public List<Thread> Threads { get; } = [];

    public Result<IReadOnlyList<AssetSource>> ReadMeta(VirtualFileSystem files, VfsPath metaPath)
    {
        Read.Add(metaPath.RelativePath);
        Files = files;
        return Sidecars[metaPath.RelativePath]();
    }

    public Result<IReadOnlyList<AssetSource>> CreateMeta(VirtualFileSystem files, VfsPath sourcePath) => throw new NotSupportedException();

    public Result<ImportedAsset> Import(AssetImportRequest request, out IReadOnlyList<VfsPath> readPaths)
    {
        lock (Imports)
        {
            Imports.Add(request);
            Threads.Add(Thread.CurrentThread);
        }

        readPaths = [];
        return Assets[request.Source.Id](request);
    }

    public void Dispose() => Disposals++;
}
