using Xunit;

namespace BrutalEngine.Runtime.Tests.OverlayModule;

/// <summary>
/// Runs the real overlay's steady-state allocation rows with no other test in parallel. Every overlay takes the
/// process-wide ImGui lock (<c>ImGuiSerialisation.Lock</c> in BrutalEngine.DebugOverlay) around its ImGui calls, and a
/// contended entry allocates on the waiting thread; windowed host runs on other test threads each install an overlay in
/// development builds, so in parallel they would put those bytes into a measured frame.
/// </summary>
[CollectionDefinition(nameof(OverlaySteadyRunsAlone), DisableParallelization = true)]
public sealed class OverlaySteadyRunsAlone;
