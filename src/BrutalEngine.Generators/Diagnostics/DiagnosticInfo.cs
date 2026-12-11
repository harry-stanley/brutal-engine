using System.Linq;
using Microsoft.CodeAnalysis;

namespace BrutalEngine.Generators.Diagnostics;

/// <summary>
/// A diagnostic to report, as values only, so the pipeline can compare it between runs; it becomes a
/// <see cref="Diagnostic"/> only when it is reported.
/// </summary>
/// <param name="Descriptor">One of the <see cref="ComponentDiagnostics"/> or <see cref="SystemDiagnostics"/> descriptors.</param>
/// <param name="Location">Where the diagnostic points.</param>
/// <param name="Arguments">The message format's arguments, in order.</param>
internal sealed record DiagnosticInfo(DiagnosticDescriptor Descriptor, LocationInfo Location, EquatableArray<string> Arguments)
{
    /// <summary>A diagnostic with <paramref name="arguments"/> as its message arguments.</summary>
    public static DiagnosticInfo Create(DiagnosticDescriptor descriptor, LocationInfo location, params string[] arguments) =>
        new(descriptor, location, new EquatableArray<string>([.. arguments]));

    /// <summary>The diagnostic as Roslyn reports it.</summary>
    public Diagnostic ToDiagnostic() =>
        Diagnostic.Create(Descriptor, Location.ToLocation(), Arguments.Cast<object>().ToArray());
}
