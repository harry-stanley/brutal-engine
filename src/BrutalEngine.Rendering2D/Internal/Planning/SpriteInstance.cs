using System.Numerics;
using System.Runtime.InteropServices;

namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>
/// One sprite as the GPU reads it: 48 bytes, the instance table of docs/design/rendering2d.md, section 4. A corner (x, y) of
/// the unit square is drawn at <c>x * Row0 + y * Row1 + Row2</c>, in world units.
/// </summary>
/// <param name="Row0">Offset 0: the quad's width along the transform's x axis, negative when flipped.</param>
/// <param name="Row1">Offset 8: the quad's height along the transform's y axis, negative when flipped.</param>
/// <param name="Row2">Offset 16: where the texture coordinates' first corner is drawn; the row that snaps.</param>
/// <param name="Uv">Offset 24: U0, V0, U1, V1. Flips don't change them.</param>
/// <param name="Color">
/// Offset 40: <c>0xRRGGBBAA</c>. Every target is little-endian, so its bytes are A, B, G, R, as the shader reads them.
/// </param>
/// <param name="MaterialData">Offset 44: the material's word.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct SpriteInstance(Vector2 Row0, Vector2 Row1, Vector2 Row2, Vector4 Uv, uint Color, uint MaterialData)
{
    /// <summary>The bytes of one instance: the stride of the instance buffer.</summary>
    internal const int Size = 48;

    /// <summary>Builds an entry's instance. Pure; allocates nothing.</summary>
    /// <param name="sprite">The entry.</param>
    /// <param name="pixelsPerUnit">
    /// The virtual pixels per world unit <see cref="Row2"/> snaps to, or 0 for no snapping: see <see cref="SpritePlanner.Cull"/>.
    /// </param>
    /// <returns>
    /// The instance. <see cref="Row2"/> is worked out in <see cref="double"/>, snapped by the camera's own rule
    /// (<see cref="CameraMath.SnapToPixel"/>) and rounded to <see cref="float"/> once.
    /// </returns>
    internal static SpriteInstance Create(in Sprite2D sprite, double pixelsPerUnit)
    {
        Rect2D quad = SpritePlanner.FlippedQuad(sprite);
        Matrix3x2 transform = sprite.Transform;
        double x = ((double)quad.X * transform.M11) + ((double)quad.Y * transform.M21) + transform.M31;
        double y = ((double)quad.X * transform.M12) + ((double)quad.Y * transform.M22) + transform.M32;
        if (pixelsPerUnit != 0)
        {
            x = CameraMath.SnapToPixel(x, pixelsPerUnit, out _);
            y = CameraMath.SnapToPixel(y, pixelsPerUnit, out _);
        }

        return new SpriteInstance(
            new Vector2(quad.Width * transform.M11, quad.Width * transform.M12),
            new Vector2(quad.Height * transform.M21, quad.Height * transform.M22),
            new Vector2((float)x, (float)y),
            new Vector4(sprite.Uv.X, sprite.Uv.Y, sprite.Uv.MaxX, sprite.Uv.MaxY),
            sprite.Color,
            sprite.MaterialData);
    }
}
