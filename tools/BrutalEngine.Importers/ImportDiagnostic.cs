using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers;

/// <summary>
/// One problem an import or a sidecar read reports: its severity, its stable code, a message and where it is
/// (docs/design/asset-pipeline.md, sections 2 and 4).
/// </summary>
/// <remarks>
/// <para>
/// A value: it validates nothing itself. The engine's codes are <c>BEC</c> and four digits (for example <c>BEC1002</c>, a
/// malformed sidecar); they are listed in the note's section 4 and never reused. An importer outside the engine can have
/// codes of its own, as <see cref="ImportContext.Report"/> says.
/// </para>
/// <para>
/// Immutable and safe to use from any thread. Equality and <see cref="object.ToString"/> are compiler-generated; only
/// <see cref="object.ToString"/> allocates.
/// </para>
/// </remarks>
public readonly record struct ImportDiagnostic
{
    /// <summary>Creates a diagnostic with no position: <see cref="Line"/> and <see cref="Column"/> 0, <see cref="Offset"/> -1.</summary>
    /// <remarks>
    /// The defaults are this constructor's (an object initialiser runs it). <c>default(ImportDiagnostic)</c> skips it and
    /// gives <see cref="Offset"/> 0.
    /// </remarks>
    public ImportDiagnostic()
    {
    }

    /// <summary>Gets how serious the problem is.</summary>
    /// <value><see cref="DiagnosticSeverity.Error"/> for a failure.</value>
    public required DiagnosticSeverity Severity { get; init; }

    /// <summary>Gets the problem's stable code.</summary>
    /// <value>1 to 32 ASCII letters and digits; an engine code is <c>BEC</c> and four digits, for example <c>BEC1002</c>. Not checked.</value>
    public required string Code { get; init; }

    /// <summary>Gets the problem in words, without the file or the position.</summary>
    /// <value>For a sidecar, a sentence naming the property, for example <c>importer must be a string, found null</c>.</value>
    public required string Message { get; init; }

    /// <summary>Gets the file the problem is in.</summary>
    /// <value>The file, or <see langword="null"/> (the default) for the source being imported.</value>
    public VfsPath? File { get; init; }

    /// <summary>Gets the line of the problem in a text file.</summary>
    /// <value>1-based; 0 (the default) when it doesn't apply.</value>
    public int Line { get; init; }

    /// <summary>Gets the column of the problem in a text file.</summary>
    /// <value>1-based, counted in UTF-8 bytes from the start of the line; 0 (the default) when it doesn't apply.</value>
    public int Column { get; init; }

    /// <summary>Gets the byte offset of the problem in a binary file.</summary>
    /// <value>0-based; -1 (the constructor's default) when it doesn't apply.</value>
    public long Offset { get; init; } = -1;
}
