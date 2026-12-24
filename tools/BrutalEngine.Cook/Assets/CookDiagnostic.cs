using System;
using BrutalEngine.Assets;
using BrutalEngine.Importers;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Cook.Assets;

/// <summary>A problem to print, and what the cook knows about it beyond the diagnostic itself.</summary>
/// <param name="Diagnostic">The problem. Nothing in it is checked, and its message can be anything.</param>
/// <param name="Source">The source that was cooked, for a diagnostic that names no file of its own; or null.</param>
/// <param name="Asset">The asset it is about, or <c>default</c> when that isn't known. Only JSON has it.</param>
/// <param name="Exception">What an importer threw, as <see cref="SourceImportResult.Exception"/> has it; or null.</param>
internal readonly record struct CookDiagnostic(ImportDiagnostic Diagnostic, VfsPath? Source, AssetId Asset, Exception? Exception);
