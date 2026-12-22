namespace BrutalEngine.Rendering2D.Atlases;

/// <summary>
/// An Aseprite animation tag: a run of an atlas's regions that plays as one animation (docs/design/rendering2d.md,
/// section 5, "Atlases and sprite regions").
/// </summary>
/// <param name="FromRegion">The index of the tag's first region in its atlas.</param>
/// <param name="ToRegion">The index of the tag's last region in its atlas, which is part of the tag.</param>
/// <param name="Direction">The order in which the regions play.</param>
/// <param name="Repeat">How many times the animation plays; 0 repeats it for ever.</param>
/// <remarks>
/// <para>
/// This type checks nothing and stores every value as given: checking a tag is left to the atlas reader, the code that
/// fills it from a file. <c>default(SpriteTag)</c> is region 0 alone, playing forward for ever.
/// </para>
/// <para>
/// An immutable value: every member is safe to call from any thread. Equality compares every member. No member
/// allocates except the compiler-generated <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct SpriteTag(int FromRegion, int ToRegion, SpriteTagDirection Direction, int Repeat);
