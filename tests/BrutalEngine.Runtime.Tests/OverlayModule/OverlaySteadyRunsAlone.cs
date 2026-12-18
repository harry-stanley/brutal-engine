using Xunit;

namespace BrutalEngine.Runtime.Tests.OverlayModule;

/// <summary>
/// Runs the real overlay's steady-state allocation rows (<see cref="OverlaySteadyFrameTests"/>) with no other test in
/// parallel. Every overlay takes the process-wide ImGui lock (<c>ImGuiSerialisation.Lock</c> in BrutalEngine.DebugOverlay)
/// around its ImGui calls, and a contended entry allocates on the waiting thread; windowed host runs on other test threads
/// each install an overlay in development builds, so in parallel they would put those bytes into a measured frame (run in
/// parallel on four loaded CPUs, these rows read 120 to 312 bytes in a few percent of runs). The host's other steady rows
/// turn the overlay off and run in parallel.
/// </summary>
[CollectionDefinition(nameof(OverlaySteadyRunsAlone), DisableParallelization = true)]
public sealed class OverlaySteadyRunsAlone;
