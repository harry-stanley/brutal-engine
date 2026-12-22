namespace BrutalEngine.Importers;

/// <summary>An importer in an <see cref="ImporterRegistry"/>, with what it declared when it was added.</summary>
/// <param name="Importer">The importer.</param>
/// <param name="Info">
/// The registry's own copy of the declaration, its extensions included. It follows every rule of
/// <see cref="ImporterInfoRules"/> and never changes. Read this one, not the importer's
/// <see cref="IImporter.Info"/>, which may say something else by now.
/// </param>
/// <remarks>Immutable; the importer itself is thread-safe by its contract.</remarks>
internal sealed record RegisteredImporter(IImporter Importer, ImporterInfo Info);
