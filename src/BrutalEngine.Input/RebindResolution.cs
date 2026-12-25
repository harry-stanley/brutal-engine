namespace BrutalEngine.Input;

/// <summary>
/// What <see cref="RebindOperation.Apply"/> does with the conflicts: the other slots of the context that have the new control
/// already.
/// </summary>
/// <remarks>
/// Backed by a <see langword="byte"/>. <see cref="KeepConflicts"/> is <c>default(RebindResolution)</c>. The values are fixed:
/// new members are only ever added, never renumbered.
/// </remarks>
public enum RebindResolution : byte
{
    /// <summary>They keep the control (value 0), the default: one press can then trigger several actions.</summary>
    KeepConflicts = 0,

    /// <summary>They are left without a control (value 1).</summary>
    UnbindConflicts = 1,

    /// <summary>
    /// The first one gets the control that the slot has had, and the others are left without one (value 2). The first is too when
    /// the slot had none, or one that the first can't take by the rules of <see cref="InputService.SetBinding"/>. When the slot
    /// had the new control already, the first keeps it.
    /// </summary>
    Swap = 2,
}
