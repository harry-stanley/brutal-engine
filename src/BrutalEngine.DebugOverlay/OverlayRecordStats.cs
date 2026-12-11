namespace BrutalEngine.DebugOverlay;

/// <summary>What one <see cref="Overlay.Record"/> did (docs/design/debug-overlay.md section 4, "Draw data", step 4).</summary>
/// <param name="DrawCalls">The indexed draws recorded: one per ImGui draw command whose clip rectangle isn't empty on the target.</param>
/// <param name="Vertices">The vertices copied into transient memory: the draw data's <c>TotalVtxCount</c>.</param>
/// <param name="Indices">The 16-bit indices copied into transient memory: the draw data's <c>TotalIdxCount</c>.</param>
/// <param name="TexturesCreated">The textures created at ImGui's request (<c>WantCreate</c>).</param>
/// <param name="TexturesUpdated">The textures written again at ImGui's request (<c>WantUpdates</c>).</param>
/// <param name="TexturesDestroyed">The textures destroyed at ImGui's request (<c>WantDestroy</c>).</param>
/// <param name="PipelinesCreated">The pipelines created: 1 the first time a target format is drawn to, 0 otherwise.</param>
/// <remarks>
/// <c>default</c> is what a call that recorded nothing returns: hidden, minimised, or without a laid-out frame. A plain
/// value: immutable and safe to use from any thread. No member allocates, except the generated <c>ToString</c>.
/// </remarks>
public readonly record struct OverlayRecordStats(
    int DrawCalls, int Vertices, int Indices, int TexturesCreated, int TexturesUpdated, int TexturesDestroyed, int PipelinesCreated)
{
    /// <summary>
    /// Gets whether the call created a texture or a pipeline: load-time work the host may want to tell apart from a normal
    /// frame (docs/design/debug-overlay.md section 6).
    /// </summary>
    /// <value><see langword="true"/> exactly when <see cref="TexturesCreated"/> or <see cref="PipelinesCreated"/> is above 0.</value>
    public bool CreatedResources => TexturesCreated + PipelinesCreated > 0;
}
