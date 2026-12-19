namespace BrutalEngine.Rendering2D;

/// <summary>How a <see cref="Camera2D"/> maps world units to the pixels of the area its view covers.</summary>
/// <remarks>
/// <para>
/// <see cref="Screen"/> is <c>default(CameraScaling)</c> and the scaling of <see cref="Camera2D.Default"/>. The HD
/// modes are resolution-independent: the camera's <see cref="Camera2D.ReferenceSize"/> divided by its
/// <see cref="Camera2D.Zoom"/> is how much of the world the area shows, and they differ in what happens when the area's
/// aspect ratio differs from the reference size's.
/// </para>
/// <para>The values are fixed: new members are only ever added, never renumbered.</para>
/// </remarks>
public enum CameraScaling
{
    /// <summary>
    /// The default (value 0): one world unit is <see cref="Camera2D.Zoom"/> pixels and the camera's position is the
    /// area's top-left corner. The mode for UI and editor overlays; it doesn't rotate.
    /// </summary>
    Screen = 0,

    /// <summary>
    /// The whole reference size is shown at the largest scale that fits the area, centred, with bars along the sides
    /// the reference size doesn't fill.
    /// </summary>
    HdLetterbox = 1,

    /// <summary>
    /// The area is filled at the smallest scale that covers it, so the reference size overflows the area along one
    /// axis and its edges there are cut off: its width when the reference size is wider in aspect than the area, its
    /// height when it is narrower.
    /// </summary>
    HdCrop = 2,

    /// <summary>
    /// The area is filled at the scale that fits the whole reference size, and more of the world shows along the
    /// other axis: above and below it when the reference size is wider in aspect than the area, beside it when it is
    /// narrower. Nothing is cut and there are no bars.
    /// </summary>
    HdExpand = 3,

    /// <summary>
    /// The scene renders into a virtual target of <see cref="Camera2D.ReferenceSize"/> pixels at
    /// <see cref="Camera2D.PixelsPerUnit"/> times <see cref="Camera2D.Zoom"/> virtual pixels per world unit, which is
    /// then upscaled, by a whole factor whenever the area is at least that large. It doesn't rotate.
    /// </summary>
    PixelPerfect = 4,
}
