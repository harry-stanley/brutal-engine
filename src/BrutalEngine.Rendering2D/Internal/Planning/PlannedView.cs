namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>
/// One view of a <see cref="FramePlan"/>: the view itself, its computed camera, and where its sprites and batches are in
/// the plan's storage.
/// </summary>
/// <remarks>Plain data that only the plan writes. It keeps the view's packet alive until the plan is cleared.</remarks>
internal struct PlannedView
{
    /// <summary>The view as it was given.</summary>
    public RenderView2D View;

    /// <summary>The view's camera, computed for its target's size.</summary>
    public CameraView2D Camera;

    /// <summary>
    /// The packet's <see cref="FramePacket2D.Version"/> when it was planned. With another version now, the plan's indices
    /// name other entries.
    /// </summary>
    public ulong PacketVersion;

    /// <summary>The place of the view's first packet index in the plan's storage.</summary>
    public int FirstInstance;

    /// <summary>The number of sprites the view draws.</summary>
    public int InstanceCount;

    /// <summary>The place of the view's first batch in the plan's storage.</summary>
    public int FirstBatch;

    /// <summary>The number of the view's batches.</summary>
    public int BatchCount;
}
