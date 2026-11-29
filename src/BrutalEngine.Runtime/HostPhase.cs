namespace BrutalEngine.Runtime;

/// <summary>
/// Where a run of the host is in its life, in the order the phases happen (docs/design/runtime.md section 2). Each run
/// goes through them in order, and may end at any of them.
/// </summary>
/// <remarks>Converting a value allocates nothing.</remarks>
public enum HostPhase
{
    /// <summary>The start-up steps are running, up to and including the modules' start.</summary>
    Starting = 0,

    /// <summary>The engine splash is showing; the game hasn't been initialised yet.</summary>
    Splash = 1,

    /// <summary>The game is initialised and the frame loop is running it.</summary>
    Running = 2,

    /// <summary>The frame loop has ended and the host is shutting the game, the modules and the services down.</summary>
    ShuttingDown = 3,
}
