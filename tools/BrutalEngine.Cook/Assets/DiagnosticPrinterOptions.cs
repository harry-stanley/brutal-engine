namespace BrutalEngine.Cook.Assets;

/// <summary>How a <see cref="DiagnosticPrinter"/> prints.</summary>
/// <param name="Format">Text on standard error, or JSON on standard output.</param>
/// <param name="Folder">
/// The folder that is <c>res://</c>, as it was given. Text puts it in front of a path; JSON doesn't have it.
/// </param>
/// <param name="WarningsAsErrors">Whether a warning is printed and counted as an error.</param>
/// <param name="Infos">Whether text has infos. JSON always has them.</param>
/// <param name="Details">Whether text has timings and the stacks of exceptions. JSON never has them.</param>
internal readonly record struct DiagnosticPrinterOptions(DiagnosticsFormat Format, string Folder, bool WarningsAsErrors, bool Infos, bool Details);
