namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>One retained draw of a frame packet (docs/design/rendering2d.md, sections 7 and 8).</summary>
/// <param name="Batch">What it draws. The packet keeps it alive, not from being disposed.</param>
/// <param name="Draw">How it's drawn.</param>
/// <param name="SpritesBefore">
/// The number of sprites the packet held when the draw was added: its place among them in the order everything was added.
/// </param>
internal readonly record struct RetainedEntry(RetainedBatch2D Batch, RetainedDraw2D Draw, int SpritesBefore);
