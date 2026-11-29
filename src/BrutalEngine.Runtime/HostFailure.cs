using System;
using System.Globalization;
using BrutalEngine.Core;

namespace BrutalEngine.Runtime;

/// <summary>A failure the host recorded: the lifecycle step that failed and the error it reported.</summary>
/// <param name="Step">The step that failed.</param>
/// <param name="Error">The error the step reported.</param>
/// <remarks>
/// <para>
/// <see cref="HostRunResult.Failure"/> holds the fatal failure of a run, and <see cref="HostRunResult.Degradations"/>
/// the degradable failures the run continued after. Equality compares the step and the error (its kind, message and
/// native code, ordinal).
/// </para>
/// <para>
/// Plain immutable data: safe to share between threads. Creating, copying and comparing one allocates nothing;
/// <see cref="ToString"/> allocates.
/// </para>
/// </remarks>
public readonly record struct HostFailure(HostStep Step, EngineError Error)
{
    /// <summary>
    /// Returns the step and the error, for example
    /// <c>HostFailure { Step = GraphicsDevice, Error = Unsupported: No Vulkan 1.3 GPU found }</c>, with
    /// <c> (native code N)</c> after the message when the error has a native code.
    /// </summary>
    /// <returns>
    /// A diagnostic string, formatted with the invariant culture whatever the current culture is: the step and the error
    /// kind by name, or by their invariant number when the value isn't a member of its enum. Allocates.
    /// </returns>
    public override string ToString()
    {
        string step = FormatStep(Step);
        string kind = FormatKind(Error.Kind);
        return Error.NativeCode == 0
            ? string.Create(CultureInfo.InvariantCulture, $"HostFailure {{ Step = {step}, Error = {kind}: {Error.Message} }}")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"HostFailure {{ Step = {step}, Error = {kind}: {Error.Message} (native code {Error.NativeCode}) }}");
    }

    // Enum formatting ignores the format provider: an undefined negative value would print with the current culture's
    // negative sign. So undefined values are printed as their invariant number instead.
    private static string FormatStep(HostStep step) => Enum.IsDefined(step)
        ? step.ToString()
        : ((int)step).ToString(CultureInfo.InvariantCulture);

    private static string FormatKind(ErrorKind kind) => Enum.IsDefined(kind)
        ? kind.ToString()
        : ((int)kind).ToString(CultureInfo.InvariantCulture);
}
