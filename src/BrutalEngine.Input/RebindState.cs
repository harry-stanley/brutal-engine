namespace BrutalEngine.Input;

/// <summary>How far a <see cref="RebindOperation"/> is.</summary>
/// <remarks>
/// Backed by a <see langword="byte"/>. <see cref="Listening"/> is <c>default(RebindState)</c>. The values are fixed: new
/// members are only ever added, never renumbered.
/// </remarks>
public enum RebindState : byte
{
    /// <summary>It waits for the player to press something (value 0), the default: how every operation starts.</summary>
    Listening = 0,

    /// <summary>
    /// The player pressed something that fits the slot, and <see cref="RebindOperation.Control"/> has it (value 1). The
    /// operation has changed no binding yet.
    /// </summary>
    Completed = 1,

    /// <summary>It is over without a control (value 2). It stays so.</summary>
    Cancelled = 2,
}
