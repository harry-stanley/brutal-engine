namespace BrutalEngine.Runtime;

/// <summary>
/// What a failed module start does to the run (docs/design/runtime.md section 3): <see cref="ModuleInfo.OnStartFailure"/>
/// holds a module's policy.
/// </summary>
/// <remarks>Converting a value allocates nothing.</remarks>
public enum ModuleFailurePolicy
{
    /// <summary>
    /// The default: the failure stops start-up. The modules already started are stopped in reverse order, then the core
    /// services, and the run exits with <see cref="HostExitCode.StartupFailed"/>.
    /// </summary>
    Fatal = 0,

    /// <summary>
    /// The failure marks the module <see cref="ModuleState.Degraded"/> and the run continues without it. Every module that
    /// depends on it, directly or not, isn't started either: it is marked <see cref="ModuleState.Degraded"/>, or stops
    /// start-up if it is itself <see cref="Fatal"/>.
    /// </summary>
    Degradable = 1,
}
