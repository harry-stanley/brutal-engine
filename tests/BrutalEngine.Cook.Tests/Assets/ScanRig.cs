using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Cook.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

/// <summary>An assets folder in memory, and a scan of it whose problems are printed.</summary>
internal sealed class ScanRig(bool isJson = false)
{
    private readonly PrinterRig _output = new(isJson);
    private readonly ScanImporter[] _importers = [new("image", true, ".png"), new("atlas", true, ".atlas.json"), new("odd", true, ".betmp"), new("shader", false, ".shd")];

    public ScanFolder Folder { get; } = new();

    public CancellationTokenSource Cancellation { get; } = new();

    /// <summary>What the scan printed.</summary>
    public string[] Lines => _output.Lines;

    /// <summary>
    /// Scans with four importers: for <c>.png</c>, for an extension with two dots, for the extension of temporary files, and
    /// for <c>.shd</c>, which makes no sidecars by itself. Whatever is scanned, none is asked for its declaration again.
    /// </summary>
    public SourceScan Run(bool locked = false, VirtualFileSystem? files = null)
    {
        ImporterRegistry registry = new();
        foreach (ScanImporter importer in _importers)
        {
            registry.Add(importer);
        }

        registry.Freeze();
        if (files is null)
        {
            files = new VirtualFileSystem();
            files.Mount("res", Folder);
        }

        var scan = SourceScan.Run(files, registry, locked, _output.Printer, Cancellation.Token);
        Assert.All(_importers, i => Assert.Equal(1, i.InfoReads));
        return scan;
    }

    /// <summary>A sidecar with an asset per id. The number of an id is its first part.</summary>
    public static string Sidecar(string importer, params int[] ids)
    {
        IEnumerable<string> assets = ids.Select((id, i) => $$"""{"name":"{{(i == 0 ? "" : $"n{i:00}")}}","id":"{{Id(id)}}","kind":"test"}""");
        return $$"""{"version":1,"importer":"{{importer}}","settingsVersion":1,"settings":{},"assets":[{{string.Join(',', assets)}}]}""";
    }

    public static string Id(int number) => $"{number:x8}-0000-4000-8000-000000000000";
}

/// <summary>An importer that only declares something.</summary>
internal sealed class ScanImporter(string id, bool createsMeta, string extension) : IImporter
{
    /// <summary>How often <see cref="Info"/> was read.</summary>
    public int InfoReads { get; private set; }

    public ImporterInfo Info
    {
        get
        {
            InfoReads++;
            return new() { Id = id, Version = 1, SettingsVersion = 1, Extensions = [extension], MainKind = AssetKind.FromCode("test"), CreatesMetaAutomatically = createsMeta };
        }
    }

    public Result<ReadOnlyMemory<byte>> NormalizeSettings(JsonElement settings, int settingsVersion) => throw new NotSupportedException();

    public Result Import(ImportContext context) => throw new NotSupportedException();
}

/// <summary>A folder in memory whose lists and files a test can change. Whatever a scan has no business to do throws.</summary>
internal sealed class ScanFolder : IFileSystem
{
    private readonly InMemoryFileSystem _files = new();

    /// <summary>What the list of a folder is, given its path and its entries in ordinal order.</summary>
    public Func<string, IReadOnlyList<VfsEntry>, Result<IReadOnlyList<VfsEntry>>> Listing { get; set; } = (_, entries) => new(entries);

    /// <summary>Why a file can't be opened, given its path, or null when it can.</summary>
    public Func<string, EngineError?> Opening { get; set; } = _ => null;

    /// <summary>The folders that were listed, in that order.</summary>
    public List<string> Listed { get; } = [];

    /// <summary>The files that were opened, in that order.</summary>
    public List<string> Opened { get; } = [];

    public bool IsReadOnly => true;

    /// <summary>Adds empty files, and the folders on the way.</summary>
    public ScanFolder Add(params ReadOnlySpan<string> paths)
    {
        foreach (string path in paths)
        {
            Assert.True(TryAdd(path), path);
        }

        return this;
    }

    /// <summary>Adds a file, unless a folder has its path or a file has the path of one of its folders.</summary>
    public bool TryAdd(string path, string contents = "") => _files.WriteAllBytes(path, Encoding.UTF8.GetBytes(contents)).IsSuccess;

    /// <summary>Adds a file and its sidecar.</summary>
    public ScanFolder AddWithSidecar(string path, string sidecar)
    {
        Assert.True(TryAdd(path) && TryAdd(path + ".meta", sidecar), path);
        return this;
    }

    public Result<IReadOnlyList<VfsEntry>> List(string relativePath)
    {
        Listed.Add(relativePath);
        Assert.True(Listed.Count <= 1000, "The walk doesn't end.");
        return Listing(relativePath, _files.List(relativePath).Value);
    }

    public Result<Stream> OpenRead(string relativePath)
    {
        Opened.Add(relativePath);
        return Opening(relativePath) is { } error ? error : _files.OpenRead(relativePath);
    }

    public Result<VfsEntryKind> GetEntryKind(string relativePath) => throw new NotSupportedException();

    public Result<byte[]> ReadAllBytes(string relativePath) => throw new NotSupportedException();

    public Result WriteAllBytes(string relativePath, ReadOnlySpan<byte> contents) => throw new NotSupportedException();

    public Result Delete(string relativePath) => throw new NotSupportedException();

    public Result CreateDirectory(string relativePath) => throw new NotSupportedException();
}
