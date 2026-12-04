namespace BrutalEngine.Runtime;

/// <summary>Where a module is in its life (docs/design/runtime.md section 3), as <see cref="ModuleStatus.State"/> reports it.</summary>
/// <remarks>Converting a value allocates nothing.</remarks>
public enum ModuleState
{
    /// <summary>The module was added and hasn't started (yet).</summary>
    Registered = 0,

    /// <summary>The module's start succeeded and it hasn't been stopped.</summary>
    Started = 1,

    /// <summary>
    /// The module isn't running and the run continues without it: its <see cref="ModuleFailurePolicy.Degradable"/> start
    /// failed, or a module it depends on, directly or not, is degraded.
    /// </summary>
    Degraded = 2,

    /// <summary>The module started and has since been stopped.</summary>
    Stopped = 3,
}
