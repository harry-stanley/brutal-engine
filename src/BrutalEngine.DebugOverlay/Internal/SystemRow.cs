namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>One row of a schedule's system table (<see cref="TimingPanelModel.System"/>).</summary>
/// <param name="Name">The system's name.</param>
/// <param name="Milliseconds">Its elapsed time in its last run.</param>
internal readonly record struct SystemRow(string Name, double Milliseconds);
