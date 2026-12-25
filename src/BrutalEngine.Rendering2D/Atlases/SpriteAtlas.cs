using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Assets;
using BrutalEngine.Assets.Loaders;

namespace BrutalEngine.Rendering2D.Atlases;

/// <summary>
/// Many sprites packed into a few textures, its pages. A game finds a sprite's region by the key of its name or by the
/// asset id of its image, and gets a <see cref="Sprite2D"/> of it that is ready to draw (docs/design/rendering2d.md,
/// section 5, "Atlases and sprite regions").
/// </summary>
/// <remarks>
/// <para>
/// A loader will make atlases from cooked ones. Nothing public makes one yet.
/// </para>
/// <para>
/// An atlas never changes, so any thread may read it, and any number of threads at once. That goes for its pages too: a
/// <see cref="TextureAsset"/> is immutable. The graphics device, though, takes a page's handles, and with them a sprite's
/// <see cref="Sprite2D.Texture"/>, only on its owner thread.
/// </para>
/// <para>
/// The atlas doesn't own the textures of its pages. Once a page's texture is destroyed, which recovering a lost device
/// does as well, the page's handles are stale, and so are those in the sprites made from it.
/// </para>
/// <para>
/// No member allocates, except when it throws.
/// </para>
/// </remarks>
public sealed class SpriteAtlas
{
    private readonly TextureAsset[] _pages;
    private readonly SpriteRegion[] _regions;
    private readonly string[] _regionNames;
    private readonly SpriteTag[] _tags;
    private readonly string[] _tagNames;

    // What the two lookups search: the values, ascending, and at the same place of a second array the region of each.
    private readonly uint[] _keys;
    private readonly int[] _keyRegions;
    private readonly AssetId[] _members;
    private readonly int[] _memberRegions;

    /// <summary>Makes an atlas of checked data.</summary>
    /// <param name="pages">The pages. This and the other arrays belong to the atlas from now on.</param>
    /// <param name="regions">
    /// The regions. Each names one of the pages, and has the key of its name, a finite pivot and the UV that its texels have
    /// in that page. Their keys differ. Those of the kind <see cref="SpriteRegionKind.Member"/> have member ids, which
    /// differ too.
    /// </param>
    /// <param name="regionNames">The name of each region, in the order of the regions.</param>
    /// <param name="tags">The tags. Both regions that a tag names are the atlas's, and the first isn't behind the last.</param>
    /// <param name="tagNames">The name of each tag, in the order of the tags.</param>
    /// <remarks>
    /// Nothing is checked: whoever reads a cooked atlas has done that. Only the numbers of names, and that no key or member
    /// id is there twice, are asserted in a debug build.
    /// </remarks>
    internal SpriteAtlas(TextureAsset[] pages, SpriteRegion[] regions, string[] regionNames, SpriteTag[] tags, string[] tagNames)
    {
        Debug.Assert(regionNames.Length == regions.Length && tagNames.Length == tags.Length, "Every region and every tag has one name.");
        _pages = pages;
        _regions = regions;
        _regionNames = regionNames;
        _tags = tags;
        _tagNames = tagNames;

        _keyRegions = [.. Enumerable.Range(0, regions.Length)];
        _keys = Array.ConvertAll(regions, region => region.Key.Value);
        _memberRegions = Array.FindAll(_keyRegions, i => regions[i].Kind == SpriteRegionKind.Member);
        _members = Array.ConvertAll(_memberRegions, i => regions[i].Member);
        Array.Sort(_keys, _keyRegions);
        Array.Sort(_members, _memberRegions);
        Debug.Assert(AllDiffer(_keys) && AllDiffer(_members), "No key and no member id may be there twice.");
    }

    /// <summary>Gets the number of pages.</summary>
    public int PageCount => _pages.Length;

    /// <summary>Gets the number of regions.</summary>
    public int RegionCount => _regions.Length;

    /// <summary>Gets the number of animation tags.</summary>
    /// <value>0 for an atlas without tags.</value>
    public int TagCount => _tags.Length;

    /// <summary>Gets a page: one of the textures that hold the regions' texels.</summary>
    /// <param name="index">The index, from 0 and below <see cref="PageCount"/>: a region's <see cref="SpriteRegion.Page"/>.</param>
    /// <returns>The page. Any thread may read it, but the graphics device takes its handles only on its owner thread.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not below <see cref="PageCount"/>.</exception>
    public TextureAsset GetPage(int index) => Item(_pages, index, nameof(PageCount));

    /// <summary>Gets a region.</summary>
    /// <param name="index">The index, from 0 and below <see cref="RegionCount"/>.</param>
    /// <returns>The region, where the atlas keeps it, so that reading a part of it doesn't copy the rest.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not below <see cref="RegionCount"/>.</exception>
    public ref readonly SpriteRegion GetRegion(int index) => ref Item(_regions, index, nameof(RegionCount));

    /// <summary>Gets the name of a region.</summary>
    /// <param name="index">The region's index, from 0 and below <see cref="RegionCount"/>.</param>
    /// <returns>The name, the same string on every call.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not below <see cref="RegionCount"/>.</exception>
    public string GetRegionName(int index) => Item(_regionNames, index, nameof(RegionCount));

    /// <summary>Gets an animation tag.</summary>
    /// <param name="index">The index, from 0 and below <see cref="TagCount"/>.</param>
    /// <returns>The tag, where the atlas keeps it.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not below <see cref="TagCount"/>.</exception>
    public ref readonly SpriteTag GetTag(int index) => ref Item(_tags, index, nameof(TagCount));

    /// <summary>Gets the name of an animation tag.</summary>
    /// <param name="index">The tag's index, from 0 and below <see cref="TagCount"/>.</param>
    /// <returns>The name, the same string on every call.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not below <see cref="TagCount"/>.</exception>
    public string GetTagName(int index) => Item(_tagNames, index, nameof(TagCount));

    /// <summary>Finds a region by the key of its name.</summary>
    /// <param name="key">The key: <see cref="SpriteRegionKey.FromName"/> of the name.</param>
    /// <param name="index">Receives the region's index, or -1 when no region has the key.</param>
    /// <returns><see langword="true"/> when a region has the key.</returns>
    /// <remarks>
    /// A binary search. The keys of an atlas all differ, but a name that isn't in it can have the key of another region:
    /// <see cref="GetRegionName"/> tells.
    /// </remarks>
    public bool TryFindRegion(SpriteRegionKey key, out int index) => TryFind(_keys, _keyRegions, key.Value, out index);

    /// <summary>Finds the region that was made from an image, by the image's own asset id.</summary>
    /// <param name="member">The id, a region's <see cref="SpriteRegion.Member"/>.</param>
    /// <param name="index">Receives the region's index, or -1 when no region was made from the image.</param>
    /// <returns>
    /// <see langword="true"/> when a region of the kind <see cref="SpriteRegionKind.Member"/> has the id. Always
    /// <see langword="false"/> for the none id (<see cref="AssetId.IsNone"/>), because frames and slices have no id.
    /// </returns>
    /// <remarks>A binary search.</remarks>
    public bool TryFindMember(AssetId member, out int index)
    {
        index = -1;
        return !member.IsNone && TryFind(_members, _memberRegions, member, out index);
    }

    /// <summary>Makes a sprite of a region: the region's texels, placed by its pivot.</summary>
    /// <param name="region">The region's index, from 0 and below <see cref="RegionCount"/>.</param>
    /// <param name="pixelsPerUnit">How many texels are one world unit long; finite and above 0.</param>
    /// <param name="transform">The sprite's transform, which puts the pivot into the world. It is copied as it is.</param>
    /// <returns>
    /// <para>
    /// A sprite with the view of the region's page as its <see cref="Sprite2D.Texture"/>, the region's
    /// <see cref="SpriteRegion.Uv"/>, a white <see cref="Sprite2D.Color"/> and the given transform. What isn't named here
    /// has its default.
    /// </para>
    /// <para>
    /// Its <see cref="Sprite2D.Quad"/> starts at (<c>OffsetX - Pivot.X</c>, <c>OffsetY - Pivot.Y</c>) and has the size of
    /// the region's <see cref="SpriteRegion.Texels"/>, all divided by <paramref name="pixelsPerUnit"/>. So the texels that
    /// trimming has left are drawn where they are in the untrimmed image. Each of the four numbers is worked out as a
    /// <see cref="double"/> and then rounded to a <see cref="float"/>, once.
    /// </para>
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="region"/> is negative or not below <see cref="RegionCount"/>, which is checked first, or
    /// <paramref name="pixelsPerUnit"/> is 0, negative, infinite or NaN.
    /// </exception>
    /// <remarks>
    /// <para>
    /// The quad of an empty region has no size, so it draws nothing.
    /// </para>
    /// <para>
    /// With a <paramref name="pixelsPerUnit"/> so small that the quad reaches past the largest <see cref="float"/>, the
    /// numbers past it are infinite, and the renderer leaves the sprite out. None is NaN as long as the region's pivot is
    /// finite, which isn't checked here.
    /// </para>
    /// </remarks>
    public Sprite2D CreateSprite(int region, float pixelsPerUnit, in Matrix3x2 transform)
    {
        ref readonly SpriteRegion source = ref Item(_regions, region, nameof(RegionCount));
        if (!float.IsFinite(pixelsPerUnit) || pixelsPerUnit <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(pixelsPerUnit), pixelsPerUnit, "The pixels per unit must be finite and above 0.");
        }

        double scale = pixelsPerUnit;
        return new Sprite2D
        {
            Transform = transform,
            Texture = _pages[source.Page].View,
            Uv = source.Uv,
            Quad = new Rect2D(
                (float)((source.OffsetX - (double)source.Pivot.X) / scale),
                (float)((source.OffsetY - (double)source.Pivot.Y) / scale),
                (float)(source.Texels.Width / scale),
                (float)(source.Texels.Height / scale)),
            Color = 0xFFFFFFFF,
        };
    }

    /// <summary>Whether no value of an ascending list is there twice.</summary>
    internal static bool AllDiffer<T>(ReadOnlySpan<T> ascending)
        where T : IEquatable<T>
    {
        for (int i = 1; i < ascending.Length; i++)
        {
            if (ascending[i].Equals(ascending[i - 1]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Finds a value in an ascending list, and gives what a second list has at the same place, or -1.</summary>
    internal static bool TryFind<T>(T[] ascending, int[] regions, T value, out int index)
        where T : IComparable<T>
    {
        // Array.BinarySearch would allocate a helper object at the first search of a process for each type.
        int place = MemoryExtensions.BinarySearch<T, T>(ascending, value);
        index = place < 0 ? -1 : regions[place];
        return place >= 0;
    }

    // An entry of a table. The exception for an index outside it names the caller's parameter and the table's count.
    private static ref readonly T Item<T>(
        T[] table, int index, string count, [CallerArgumentExpression(nameof(index))] string? parameter = null)
    {
        if ((uint)index >= (uint)table.Length)
        {
            throw new ArgumentOutOfRangeException(
                parameter,
                index,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The index is {index}, but must be at least 0 and below {count}, which is {table.Length}."));
        }

        return ref table[index];
    }
}
