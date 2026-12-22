namespace BrutalEngine.Input;

/// <summary>The interval an <see cref="InputView"/> covers.</summary>
/// <remarks>
/// Backed by a <see langword="byte"/>. <see cref="Frame"/> is <c>default(InputViewKind)</c>. The values are fixed: new
/// members are only ever added, never renumbered.
/// </remarks>
public enum InputViewKind : byte
{
    /// <summary>One frame, the batch of the last <see cref="InputService.BeginFrame"/> (value 0), the default.</summary>
    Frame = 0,

    /// <summary>
    /// One fixed step (value 1): everything since the step before, up to the last <see cref="InputService.BeginFixedStep"/>.
    /// </summary>
    FixedStep = 1,
}
