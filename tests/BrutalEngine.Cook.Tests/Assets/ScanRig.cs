using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Cook.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

/// <summary>An assets folder in memory, and a scan of it whose problems are printed as text.</summary>
internal sealed class ScanRig
{
    private readonly PrinterRig _output = new(isJson: false);

    public ScanFolder Folder { get; } = new();

    public CancellationTokenSource Cancellation { get; } = new();

    /// <summary>What the scan printed.</summary>
    public string[] Lines => _output.Lines;

    /// <summary>Three importers: for <c>.png</c>, for an extension with two dots, and for the extension of temporary files.</summary>
    public static ImporterRegistry Registry()
    {
        ImporterRegistry registry = new();
        registry.Add(new ScanImporter("image", ".png"));
        registry.Add(new ScanImporter("atlas", ".atlas.json"));
        registry.Add(new ScanImporter("odd", ".betmp"));
        registry.Freeze();
        return registry;
    }

    public SourceScan Run()
    {
        VirtualFileSystem files = new();
        files.Mount("res", Folder);
        return Run(files);
    }

    public SourceScan Run(VirtualFileSystem files) => SourceScan.Run(files, Registry(), _output.Printer, Cancellation.Token);
}

/// <summary>An importer that only declares something.</summary>
internal sealed class ScanImporter(string id, params string[] extensions) : IImporter
{
    public ImporterInfo Info { get; } = new()
    {
        Id = id,
        Version = 1,
        SettingsVersion = 1,
        Extensions = extensions,
        MainKind = AssetKind.FromCode("test"),
    };

    public Result<ReadOnlyMemory<byte>> NormalizeSettings(JsonElement settings, int settingsVersion) => throw new NotSupportedException();

    public Result Import(ImportContext context) => throw new NotSupportedException();
}

/// <summary>A folder in memory whose lists a test can change. Whatever a scan has no business to do throws.</summary>
internal sealed class ScanFolder : IFileSystem
{
    private readonly InMemoryFileSystem _files = new();

    /// <summary>What the list of a folder is, given its path and its entries in ordinal order.</summary>
    public Func<string, IReadOnlyList<VfsEntry>, Result<IReadOnlyList<VfsEntry>>> Listing { get; set; } = (_, entries) => new(entries);

    /// <summary>The folders that were listed, in that order.</summary>
    public List<string> Listed { get; } = [];

    public bool IsReadOnly => true;

    /// <summary>Adds files, and the folders on the way.</summary>
    public ScanFolder Add(params ReadOnlySpan<string> paths)
    {
        foreach (string path in paths)
        {
            Assert.True(TryAdd(path), path);
        }

        return this;
    }

    /// <summary>Adds a file, unless a folder has its path or a file has the path of one of its folders.</summary>
    public bool TryAdd(string path) => _files.WriteAllBytes(path, []).IsSuccess;

    public Result<IReadOnlyList<VfsEntry>> List(string relativePath)
    {
        Listed.Add(relativePath);
        Assert.True(Listed.Count <= 1000, "The walk doesn't end.");
        return Listing(relativePath, _files.List(relativePath).Value);
    }

    public Result<VfsEntryKind> GetEntryKind(string relativePath) => throw new NotSupportedException();

    public Result<byte[]> ReadAllBytes(string relativePath) => throw new NotSupportedException();

    public Result<Stream> OpenRead(string relativePath) => throw new NotSupportedException();

    public Result WriteAllBytes(string relativePath, ReadOnlySpan<byte> contents) => throw new NotSupportedException();

    public Result Delete(string relativePath) => throw new NotSupportedException();

    public Result CreateDirectory(string relativePath) => throw new NotSupportedException();
}
