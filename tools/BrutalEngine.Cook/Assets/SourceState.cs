namespace BrutalEngine.Cook.Assets;

/// <summary>What a source that a scan found needs before it can be imported.</summary>
internal enum SourceState
{
    /// <summary>Nothing: it has a sidecar that could be read and whose importer is registered.</summary>
    Ready = 0,

    /// <summary>A sidecar: it has none, and its importer can choose the settings by itself.</summary>
    NeedsMeta,
}
