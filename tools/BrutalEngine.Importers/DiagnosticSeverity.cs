namespace BrutalEngine.Importers;

/// <summary>How serious an <see cref="ImportDiagnostic"/> is (docs/design/asset-pipeline.md, section 2).</summary>
public enum DiagnosticSeverity
{
    /// <summary>The import failed: its source's assets aren't cooked, and the cook fails.</summary>
    Error = 0,

    /// <summary>Something the source should fix; the import still succeeds.</summary>
    Warning = 1,

    /// <summary>Information only, such as a created sidecar or the cook's summary.</summary>
    Info = 2,
}
