namespace BrutalEngine.Generators.Diagnostics;

/// <summary>
/// The result of checking one <c>[Component]</c> declaration, as values only so the pipeline can compare it between
/// runs.
/// </summary>
/// <param name="Model">
/// What the emitter needs, or <see langword="null"/> when the declaration gets no implementation: a diagnostic applies,
/// or a containing type isn't partial (which reports nothing).
/// </param>
/// <param name="Location">The declaration's identifier.</param>
/// <param name="Diagnostics">Every one of BE2001, BE2002 and BE2003 that applies, in that order.</param>
internal sealed record ComponentCheck(ComponentModel? Model, LocationInfo Location, EquatableArray<DiagnosticInfo> Diagnostics);
