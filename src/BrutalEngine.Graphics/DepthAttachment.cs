using System.Globalization;

namespace BrutalEngine.Graphics;

/// <summary>The depth attachment of a render pass: the view it renders depth to and what the pass does with its contents.</summary>
/// <param name="View">A view of a texture with <see cref="TextureUsage.DepthStencilTarget"/> usage, live on the pass's device.</param>
/// <param name="Load">What the pass does with the attachment's contents when it begins.</param>
/// <param name="Store">What the pass does with the attachment's contents when it ends.</param>
/// <param name="Clear">
/// The depth, from 0 to 1, the attachment clears to when <paramref name="Load"/> is <see cref="LoadOp.Clear"/>. The
/// constructor's default is 1, the far plane; <c>default(DepthAttachment)</c> and an object initializer that leaves it out
/// give 0.
/// </param>
/// <remarks>
/// <para>
/// Part of a <see cref="RenderPassDescription"/> (docs/design/graphics.md section 9). The type itself accepts any values;
/// <see cref="CommandList.BeginRenderPass"/> checks them.
/// </para>
/// <para>
/// A plain immutable value: safe to copy and to use from any thread. Equality compares every field (floating-point
/// equality for the clear depth). No member allocates, except <see cref="ToString"/>.
/// </para>
/// </remarks>
public readonly record struct DepthAttachment(TextureViewHandle View, LoadOp Load, StoreOp Store, float Clear = 1)
{
    /// <summary>
    /// Returns every field in the record's usual form, for example
    /// <c>DepthAttachment { View = TextureViewHandle(1:1), Load = Clear, Store = DontCare, Clear = 1 }</c>.
    /// </summary>
    /// <returns>
    /// A diagnostic string whose clear depth is formatted with the invariant culture whatever the current culture is; an
    /// undefined enum value prints its number as <see cref="System.Enum.ToString()"/> does. Allocates.
    /// </returns>
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture, $"DepthAttachment {{ View = {View}, Load = {Load}, Store = {Store}, Clear = {Clear} }}");
}
