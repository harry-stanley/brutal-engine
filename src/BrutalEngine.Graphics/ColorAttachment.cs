namespace BrutalEngine.Graphics;

/// <summary>One color attachment of a render pass: the view it renders to and what the pass does with its contents.</summary>
/// <param name="View">A view of a texture with <see cref="TextureUsage.ColorTarget"/> usage, live on the pass's device.</param>
/// <param name="Load">What the pass does with the attachment's contents when it begins.</param>
/// <param name="Store">What the pass does with the attachment's contents when it ends.</param>
/// <param name="Clear">
/// The color, in linear space, the attachment clears to when <paramref name="Load"/> is <see cref="LoadOp.Clear"/>. The
/// constructor's default is transparent black, as is <c>default(ColorAttachment)</c>'s.
/// </param>
/// <remarks>
/// <para>
/// Part of a <see cref="RenderPassDescription"/> (docs/design/graphics.md section 9). The type itself accepts any values;
/// <see cref="CommandList.BeginRenderPass"/> checks them.
/// </para>
/// <para>
/// A plain immutable value: safe to copy and to use from any thread. Equality compares every field (floating-point
/// equality for the clear color). No member allocates, except <see cref="object.ToString"/>, whose clear color is
/// formatted with the invariant culture.
/// </para>
/// </remarks>
public readonly record struct ColorAttachment(TextureViewHandle View, LoadOp Load, StoreOp Store, ColorValue Clear = default);
