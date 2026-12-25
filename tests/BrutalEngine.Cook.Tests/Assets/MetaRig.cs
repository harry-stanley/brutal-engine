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

namespace BrutalEngine.Cook.Tests.Assets;

/// <summary>An assets folder that is scanned, given its sidecars and imported, as the assets verb will do it.</summary>
internal sealed class MetaRig
{
    private readonly PrinterRig _output;
    private readonly VirtualFileSystem _files = new();
    private readonly bool _locked;

    /// <param name="folder">The folder, or null for a new one in memory.</param>
    /// <param name="locked">Whether the scan and the writer are locked.</param>
    /// <param name="isJson">Whether problems are printed as JSON.</param>
    public MetaRig(IFileSystem? folder = null, bool locked = false, bool isJson = false)
    {
        Folder = new MetaFolder(folder ?? new InMemoryFileSystem());
        _files.Mount("res", Folder);
        _locked = locked;
        _output = new PrinterRig(isJson);
        foreach (MetaImporter importer in Importers)
        {
            Registry.Add(importer);
        }

        Registry.Freeze();
        Writer = new MetaWriter(Folder, Registry, locked, _output.Printer);
    }

    public MetaFolder Folder { get; }

    /// <summary>For <c>.png</c> and <c>.shot.png</c>, for <c>.snd</c>, and for <c>.shd</c>, which makes no sidecars by itself.</summary>
    public MetaImporter[] Importers { get; } = [new("image", ".png", ".shot.png"), new("sound", ".snd"), new("shader", ".shd") { CreatesMeta = false }];

    public ImporterRegistry Registry { get; } = new();

    public MetaWriter Writer { get; }

    /// <summary>What the scan and the writer printed.</summary>
    public string[] Lines => _output.Lines;

    /// <summary>Scans the folder. No importer is asked for its declaration again, here or later.</summary>
    public SourceScan Scan() => ScanUntil(CancellationToken.None);

    /// <summary>Scans the folder, until it is cancelled.</summary>
    public SourceScan ScanUntil(CancellationToken cancellation) => SourceScan.Run(_files, Registry, _locked, _output.Printer, cancellation);

    /// <summary>Imports a source.</summary>
    public SourceImportResult Import(SourceEntry source) => SourceImport.Run(new SourceImportRequest
    {
        Files = _files,
        MetaPath = source.MetaPath,
        Registry = Registry,
        AllowNewOutputs = !_locked,
    });

    /// <summary>The text of a new sidecar, with an id for each output: the main one, then the others.</summary>
    public static string Sidecar(string importer, string settings, params (string Name, AssetId Id)[] outputs)
    {
        IEnumerable<string> entries = outputs.Select(o => $"    {{\n      \"name\": \"{o.Name}\",\n      \"id\": \"{o.Id}\",\n      \"kind\": \"test\"\n    }}");
        return $"{{\n  \"version\": 1,\n  \"importer\": \"{importer}\",\n  \"settingsVersion\": 3,\n  \"settings\": {settings},\n  \"assets\": [\n{string.Join(",\n", entries)}\n  ]\n}}\n";
    }
}

/// <summary>
/// An importer whose source is a list of words: <c>=name</c> is an output, <c>@path</c> the id of a neighbour, which becomes
/// a dependency, and <c>fail</c> ends the import.
/// </summary>
internal sealed class MetaImporter(string id, params string[] extensions) : IImporter
{
    private int _infoReads;

    public bool CreatesMeta { get; init; } = true;

    /// <summary>What <see cref="NormalizeSettings"/> gives; by default the settings as they are, without white space.</summary>
    public Func<JsonElement, int, Result<ReadOnlyMemory<byte>>> Normalize { get; set; } = (settings, _) => new(JsonSerializer.SerializeToUtf8Bytes(settings));

    public ImporterInfo Info => _infoReads++ == 0
        ? new() { Id = id, Version = 7, SettingsVersion = 3, Extensions = extensions, MainKind = AssetKind.FromCode("test"), CreatesMetaAutomatically = CreatesMeta }
        : throw new InvalidOperationException("The registry has the declaration.");

    public Result<ReadOnlyMemory<byte>> NormalizeSettings(JsonElement settings, int settingsVersion) => Normalize(settings, settingsVersion);

    public Result Import(ImportContext context)
    {
        List<AssetId> dependencies = [];
        List<string> names = [""];
        foreach (string word in Encoding.UTF8.GetString(context.ReadSource().Value.Span).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (word == "fail")
            {
                return new EngineError(ErrorKind.InvalidData, "it says so");
            }

            if (word[0] == '=')
            {
                names.Add(word[1..]);
            }
            else if (!context.ResolveAsset(VfsPath.Parse($"res://{word[1..]}")).TryGetValue(out AssetId neighbour))
            {
                return new EngineError(ErrorKind.NotFound, $"{word[1..]} has no id");
            }
            else
            {
                dependencies.Add(neighbour);
            }
        }

        foreach (string name in names)
        {
            if (context.GetOutputId(name).TryGetError(out EngineError error))
            {
                return error;
            }

            context.AddOutput(new ImportOutput(name, AssetKind.FromCode("test"), new byte[] { 1 }, name.Length == 0 ? dependencies : []));
        }

        return Result.Success;
    }
}

/// <summary>A folder that notes what is written, and in which a test can change something, or fail, at a call.</summary>
internal sealed class MetaFolder(IFileSystem files) : IFileSystem
{
    /// <summary>The folder itself, for a test's own files.</summary>
    public IFileSystem Files => files;

    /// <summary>What a call does first, given its name and its path: change the folder, or fail with an error.</summary>
    public Func<string, string, EngineError?> Before { get; set; } = (_, _) => null;

    /// <summary>What a folder's list has besides its entries, given its path.</summary>
    public Func<string, VfsEntry[]> Extra { get; set; } = _ => [];

    /// <summary>The paths that were written, in that order, failures included.</summary>
    public List<string> Written { get; } = [];

    public bool IsReadOnly => files.IsReadOnly;

    /// <summary>Adds files: a path, or a path, <c>:</c> and its text.</summary>
    public MetaFolder Add(params ReadOnlySpan<string> entries)
    {
        foreach (string entry in entries)
        {
            string[] parts = entry.Split(':', 2);
            Put(parts[0], parts.Length > 1 ? parts[1] : "");
        }

        return this;
    }

    public void Put(string path, string text)
    {
        if (files.WriteAllBytes(path, Encoding.UTF8.GetBytes(text)).TryGetError(out EngineError error))
        {
            throw new IOException(error.Message);
        }
    }

    public string Text(string path) => Encoding.UTF8.GetString(files.ReadAllBytes(path).Value);

    /// <summary>Every file below a folder with its text, in ordinal order.</summary>
    public (string Path, string Text)[] Snapshot(string folder = "") =>
    [
        .. files.List(folder).Value
            .Select(e => (Path: folder.Length == 0 ? e.Name : $"{folder}/{e.Name}", e.Kind))
            .SelectMany(e => e.Kind == VfsEntryKind.Directory ? [(e.Path + "/", ""), .. Snapshot(e.Path)] : new[] { (e.Path, Text(e.Path)) })
            .OrderBy(e => e.Item1, StringComparer.Ordinal),
    ];

    public Result<VfsEntryKind> GetEntryKind(string relativePath) => Before("look", relativePath) is { } error ? error : files.GetEntryKind(relativePath);

    /// <summary>An error at <c>open</c> is the call's; one at <c>read</c> is that of the stream it gives.</summary>
    public Result<Stream> OpenRead(string relativePath) =>
        Before("open", relativePath) is { } error ? error
        : Before("read", relativePath) is { } broken ? new BrokenStream(broken.Message)
        : files.OpenRead(relativePath);

    public Result WriteAllBytes(string relativePath, ReadOnlySpan<byte> contents)
    {
        Written.Add(relativePath);
        return Before("write", relativePath) is { } error ? error : files.WriteAllBytes(relativePath, contents);
    }

    public Result<IReadOnlyList<VfsEntry>> List(string relativePath) => Before("list", relativePath) is { } error ? error : new Result<IReadOnlyList<VfsEntry>>([.. files.List(relativePath).Value, .. Extra(relativePath)]);

    public Result<byte[]> ReadAllBytes(string relativePath) => throw new NotSupportedException();

    public Result Delete(string relativePath) => throw new NotSupportedException();

    public Result CreateDirectory(string relativePath) => throw new NotSupportedException();

    private sealed class BrokenStream(string message) : MemoryStream
    {
        public override int Read(Span<byte> buffer) => throw new IOException(message);
    }
}
