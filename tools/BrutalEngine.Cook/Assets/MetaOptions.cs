using System.Collections.Generic;

namespace BrutalEngine.Cook.Assets;

/// <summary>A parsed <c>meta</c> command line. Paths are as they were given.</summary>
/// <param name="Sources">The source files, in the order given: at least one. One can be there twice.</param>
/// <param name="Importer">The importer's id, or null for the one that claims the file's extension.</param>
/// <param name="Settings">The settings: the text of one JSON object, as it was given; or null for the defaults.</param>
/// <param name="Importers">The assemblies with user importers, in the order given. One can be there twice.</param>
internal sealed record MetaOptions(
    IReadOnlyList<string> Sources,
    string? Importer,
    string? Settings,
    IReadOnlyList<string> Importers);
