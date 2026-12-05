using System;

namespace BrutalEngine.Graphics;

/// <summary>Describes a render pass: its attachments and its label (docs/design/graphics.md section 9).</summary>
/// <remarks>
/// <para>
/// Passes map to dynamic rendering: there are no render pass or framebuffer objects, so a pass is described each frame
/// by the attachments it renders to. <see cref="CommandList.BeginRenderPass"/> checks the description and copies what it
/// needs; it keeps no reference to it.
/// </para>
/// <para>
/// A <see langword="ref"/> struct, because <see cref="ColorAttachments"/> is a span (a stack array or a slice of a
/// reused one), so describing a pass allocates nothing. Immutable. No member allocates.
/// </para>
/// </remarks>
public readonly ref struct RenderPassDescription
{
    /// <summary>
    /// The color attachments, in the order the pipeline's color targets list their formats: at most the device's
    /// <see cref="GraphicsLimits.MaxColorTargets"/>. May be empty for a depth-only pass.
    /// </summary>
    public required ReadOnlySpan<ColorAttachment> ColorAttachments { get; init; }

    /// <summary>The depth attachment; <see langword="null"/> (the default) for a pass without one.</summary>
    public DepthAttachment? Depth { get; init; }

    /// <summary>
    /// The pass's label, which names its debug group and its timestamps (section 11); <c>default</c> (the default) for an
    /// unlabelled pass, which gets neither.
    /// </summary>
    public DebugLabel Label { get; init; }
}
