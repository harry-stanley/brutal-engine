using System;
using System.Collections.Generic;

namespace BrutalEngine.Graphics.Conformance;

/// <summary>
/// Thrown by <see cref="ConformanceFixture.Run"/> when a test broke one of the suite's rules: a validation message, an
/// error logged, a leaked GPU object or a leaked allocation.
/// </summary>
internal sealed class ConformanceViolationException : Exception
{
    /// <summary>Creates the exception from the violations, one line each.</summary>
    /// <param name="violations">What went wrong, in the order the fixture checked it; at least one.</param>
    public ConformanceViolationException(IReadOnlyList<string> violations)
        : base("The test broke the conformance rules:" + Environment.NewLine + "  " + string.Join(Environment.NewLine + "  ", violations))
    {
        Violations = violations;
    }

    /// <summary>Gets the violations, one line each.</summary>
    public IReadOnlyList<string> Violations { get; }
}
