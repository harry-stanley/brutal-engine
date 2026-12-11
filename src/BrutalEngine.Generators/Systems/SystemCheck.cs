using BrutalEngine.Generators.Diagnostics;

namespace BrutalEngine.Generators.Systems;

/// <summary>
/// The result of checking one <c>[EcsSystem]</c> class, as values only so the pipeline can compare it between runs.
/// </summary>
/// <param name="Model">
/// What the emitter needs, or <see langword="null"/> when the class gets no implementation: a diagnostic applies, or a
/// containing type isn't partial (which reports nothing).
/// </param>
/// <param name="Diagnostics">Every BE2006 and BE2007 that applies: the class's first, then each parameter's in order.</param>
internal sealed record SystemCheck(SystemModel? Model, EquatableArray<DiagnosticInfo> Diagnostics);
