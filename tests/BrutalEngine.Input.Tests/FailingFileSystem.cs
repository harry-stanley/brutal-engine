using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Input.Tests;

/// <summary>Files in memory whose reads and writes fail on request, before anything is read or written.</summary>
internal sealed class FailingFileSystem : IFileSystem
{
    private readonly InMemoryFileSystem _files = new();

    /// <summary>Returned by every read and write when set.</summary>
    public EngineError? Error { get; set; }

    /// <summary>Thrown by every read and write when set.</summary>
    public Exception? Exception { get; set; }

    /// <summary>The number of writes so far, those that failed included.</summary>
    public int Writes { get; private set; }

    public bool IsReadOnly => _files.IsReadOnly;

    public Result<byte[]> ReadAllBytes(string relativePath) =>
        Exception is not null ? throw Exception : Error is { } error ? error : _files.ReadAllBytes(relativePath);

    public Result WriteAllBytes(string relativePath, ReadOnlySpan<byte> contents)
    {
        Writes++;
        return Exception is not null ? throw Exception : Error is { } error ? error : _files.WriteAllBytes(relativePath, contents);
    }

    public Result<VfsEntryKind> GetEntryKind(string relativePath) => _files.GetEntryKind(relativePath);

    public Result<Stream> OpenRead(string relativePath) => _files.OpenRead(relativePath);

    public Result Delete(string relativePath) => _files.Delete(relativePath);

    public Result CreateDirectory(string relativePath) => _files.CreateDirectory(relativePath);

    public Result<IReadOnlyList<VfsEntry>> List(string relativePath) => _files.List(relativePath);
}
