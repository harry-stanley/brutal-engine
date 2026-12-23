namespace BrutalEngine.Cook.Assets;

/// <summary>The values of <c>--diagnostics</c>: how a cook prints the problems it finds.</summary>
internal enum DiagnosticsFormat
{
    /// <summary><c>text</c>: for people and build logs, on standard error. The default.</summary>
    Text = 0,

    /// <summary><c>json</c>: one object per line, on standard output.</summary>
    Json,
}
