using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Assets;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Atlases.Internal;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Atlases;

/// <summary>The pages of a cooked atlas (docs/design/rendering2d.md, section 5).</summary>
public sealed class AtlasPageTests
{
    // Stand for a texture's id in the rows: none, and one that is no dependency. Others are the id of the page they number.
    private const int None = -1;
    private const int Unlisted = -2;

    private static readonly (TextureHandle Texture, TextureViewHandle View) _handles = MakeHandles();

    // The pages' ids aren't in order; the dependencies are, and more of them than pages.
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 0)]
    [InlineData(64, 0)]
    [InlineData(64, 100)]
    public void Pages_AreFound(int count, int otherDependencies)
    {
        (string Texture, uint Width, uint Height)[] pages = Pages(count);
        AssetId[] dependencies = Sorted([.. pages.Select(page => page.Texture), .. Enumerable.Range(65, otherDependencies).Select(Id)]);

        AtlasPage[] read = Read(pages, dependencies).Value;

        Assert.Equal(pages.Select(page => new AtlasPage(AssetId.Parse(page.Texture), (int)page.Width, (int)page.Height)), read);
    }

    [Fact]
    public void WorkedExample_HasItsPage()
    {
        (string Texture, uint Width, uint Height)[] pages = [.. new AtlasPayloadBuilder().Pages];

        AtlasPage page = Assert.Single(Read(pages, Sorted([pages[0].Texture])).Value);

        Assert.Equal(("0f8fad5b-d9cb-469f-a165-70867728950e", 16, 16), (page.Texture.ToString(), page.Width, page.Height));
    }

    // One of 64 pages is changed; null keeps a value. The last rows break two checks of it.
    [Theory]
    [InlineData(0, None, null, null, "Texture is none, expected an asset's id")]
    [InlineData(63, None, null, null, "Texture is none, expected an asset's id")]
    [InlineData(0, Unlisted, null, null, "Texture isn't one of the atlas's 64 dependencies")]
    [InlineData(63, Unlisted, null, null, "Texture isn't one of the atlas's 64 dependencies")]
    [InlineData(1, 0, null, null, "Texture is page 0's, expected another one")]
    [InlineData(63, 0, null, null, "Texture is page 0's, expected another one")]
    [InlineData(63, 62, null, null, "Texture is page 62's, expected another one")]
    [InlineData(0, null, 0u, null, "Width 0, expected 1 to 16384")]
    [InlineData(63, null, 0u, null, "Width 0, expected 1 to 16384")]
    [InlineData(0, null, 16_385u, null, "Width 16385, expected 1 to 16384")]
    [InlineData(63, null, 16_385u, null, "Width 16385, expected 1 to 16384")]
    [InlineData(5, null, 0xFFFF_FFFFu, null, "Width 4294967295, expected 1 to 16384")]
    [InlineData(5, null, 0x0001_0001u, null, "Width 65537, expected 1 to 16384")]
    [InlineData(0, null, null, 0u, "Height 0, expected 1 to 16384")]
    [InlineData(63, null, null, 0u, "Height 0, expected 1 to 16384")]
    [InlineData(0, null, null, 16_385u, "Height 16385, expected 1 to 16384")]
    [InlineData(63, null, null, 16_385u, "Height 16385, expected 1 to 16384")]
    [InlineData(5, null, null, 0xFFFF_FFFFu, "Height 4294967295, expected 1 to 16384")]
    [InlineData(5, null, null, 0x0001_0001u, "Height 65537, expected 1 to 16384")]
    [InlineData(5, None, 0u, null, "Texture is none, expected an asset's id")]
    [InlineData(5, Unlisted, 0u, null, "Texture isn't one of the atlas's 64 dependencies")]
    [InlineData(5, 2, 0u, null, "Texture is page 2's, expected another one")]
    [InlineData(5, null, 0u, 0u, "Width 0, expected 1 to 16384")]
    public void BrokenPage_NamesIt(int index, int? texture, uint? width, uint? height, string message)
    {
        (string Texture, uint Width, uint Height)[] pages = Pages(64);
        AssetId[] dependencies = Sorted(pages.Select(page => page.Texture));
        string id = texture switch
        {
            null => pages[index].Texture,
            None => AtlasPayloadBuilder.NoId,
            Unlisted => Id(500),
            { } other => pages[other].Texture,
        };
        pages[index] = (id, width ?? pages[index].Width, height ?? pages[index].Height);

        AssertFails($"page {index} ({id}): {message}", Read(pages, dependencies));
    }

    [Fact]
    public void TwoBrokenPages_NameTheFirst()
    {
        (string Texture, uint Width, uint Height)[] pages = Pages(64);
        AssetId[] dependencies = Sorted(pages.Select(page => page.Texture));
        pages[3].Height = 0;
        pages[4].Texture = AtlasPayloadBuilder.NoId;

        AssertFails($"page 3 ({pages[3].Texture}): Height 0, expected 1 to 16384", Read(pages, dependencies));
    }

    // Each page's id in turn is left out of the dependencies: the lowest, the highest and all between them.
    [Fact]
    public void PageThatIsNoDependency_Fails()
    {
        (string Texture, uint Width, uint Height)[] pages = Pages(64);
        for (int i = 0; i < 64; i++)
        {
            AssetId[] others = Sorted(pages.Select(page => page.Texture).Where((_, page) => page != i));

            AssertFails($"page {i} ({pages[i].Texture}): Texture isn't one of the atlas's 63 dependencies", Read(pages, others));
        }

        AssertFails($"page 0 ({pages[0].Texture}): Texture isn't one of the atlas's 0 dependencies", Read(pages, []));
    }

    [Theory]
    [InlineData(TextureFormat.Rgba8UnormSrgb, 16, 24, null)]
    [InlineData(TextureFormat.R8Unorm, 16, 24, "the texture's format is R8Unorm, expected Rgba8UnormSrgb")]
    [InlineData(TextureFormat.Rgba8Unorm, 16, 24, "the texture's format is Rgba8Unorm, expected Rgba8UnormSrgb")]
    [InlineData(TextureFormat.Bgra8UnormSrgb, 16, 24, "the texture's format is Bgra8UnormSrgb, expected Rgba8UnormSrgb")]
    [InlineData(TextureFormat.Rgba8UnormSrgb, 17, 24, "the texture has 17 x 24 texels, expected 16 x 24")]
    [InlineData(TextureFormat.Rgba8UnormSrgb, 15, 24, "the texture has 15 x 24 texels, expected 16 x 24")]
    [InlineData(TextureFormat.Rgba8UnormSrgb, 16, 25, "the texture has 16 x 25 texels, expected 16 x 24")]
    [InlineData(TextureFormat.Rgba8UnormSrgb, 16, 23, "the texture has 16 x 23 texels, expected 16 x 24")]
    [InlineData(TextureFormat.Rgba8UnormSrgb, 24, 16, "the texture has 24 x 16 texels, expected 16 x 24")]
    [InlineData(TextureFormat.R8Unorm, 17, 24, "the texture's format is R8Unorm, expected Rgba8UnormSrgb")]
    public void Texture_HasToFitItsPage(TextureFormat format, int width, int height, string? message)
    {
        AtlasPage page = new(AssetId.Parse(Id(7)), Width: 16, Height: 24);
        TextureAsset texture = new(_handles.Texture, _handles.View, width, height, format);
        foreach (int index in new[] { 0, 63 })
        {
            Result check = page.CheckTexture(index, texture);

            Assert.Equal(message is null, check.IsSuccess);
            if (message is not null)
            {
                Assert.Equal((ErrorKind.InvalidData, $"atlas payload: page {index} ({Id(7)}): {message}"), (check.Error.Kind, check.Error.Message));
            }
        }
    }

    [Fact]
    public void Reading_AllocatesOnlyTheArray()
    {
        (string Texture, uint Width, uint Height)[] pages = Pages(64);
        byte[] payload = new AtlasPayloadBuilder { Pages = pages }.Build();
        AssetId[] dependencies = Sorted(pages.Select(page => page.Texture));
        AtlasHeader header = AtlasHeader.Read(payload).Value;
        TextureAsset texture = new(_handles.Texture, _handles.View, (int)pages[0].Width, (int)pages[0].Height, TextureFormat.Rgba8UnormSrgb);

        // Warm up, so first-use runtime work stays out of the windows.
        int count = ReadAll(1);
        count += Arrays(1);
        long start = GC.GetAllocatedBytesForCurrentThread();
        count += Arrays(1_000);
        long arrays = GC.GetAllocatedBytesForCurrentThread() - start;

        start = GC.GetAllocatedBytesForCurrentThread();
        count += ReadAll(1_000);
        long reading = GC.GetAllocatedBytesForCurrentThread() - start;

        Assert.Equal(2 * 1_001 * 64, count);
        Assert.Equal(arrays, reading);

        int ReadAll(int times)
        {
            int read = 0;
            for (int i = 0; i < times; i++)
            {
                AtlasPage[] found = AtlasPage.ReadAll(payload, header, dependencies).Value;
                read += found[0].CheckTexture(0, texture).IsSuccess ? found.Length : 0;
            }

            return read;
        }

        static int Arrays(int times)
        {
            int made = 0;
            for (int i = 0; i < times; i++)
            {
                made += new AtlasPage[64].Length;
            }

            return made;
        }
    }

    // Ids 1 to 64 in a mixed order, and every page of another size: the widths grow from 1 to 16,384, the heights shrink
    // from it.
    private static (string Texture, uint Width, uint Height)[] Pages(int count) =>
        [.. Enumerable.Range(0, count).Select(i => (Id((i * 37 % 64) + 1), i == 63 ? 16_384 : (uint)(1 + (260 * i)), (uint)(16_384 - (260 * i))))];

    // Ids that differ in their first bytes, or only in their last one.
    private static string Id(int number) => $"{number / 8:x8}-0000-4000-8000-{number % 8:x12}";

    private static AssetId[] Sorted(IEnumerable<string> ids) => [.. ids.Order(StringComparer.Ordinal).Select(AssetId.Parse)];

    private static Result<AtlasPage[]> Read((string Texture, uint Width, uint Height)[] pages, AssetId[] dependencies)
    {
        byte[] payload = new AtlasPayloadBuilder { Pages = pages }.Build();
        return AtlasPage.ReadAll(payload, AtlasHeader.Read(payload).Value, dependencies);
    }

    private static void AssertFails(string message, Result<AtlasPage[]> read)
    {
        Assert.True(read.IsFailure, read.ToString());
        Assert.Equal((ErrorKind.InvalidData, "atlas payload: " + message), (read.Error.Kind, read.Error.Message));
    }

    // Only a device gives out handles that aren't null, so they come from one over the fake backend. They are stale once it
    // is gone, which is enough here: only the size and the format of the asset are read.
    private static (TextureHandle Texture, TextureViewHandle View) MakeHandles()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        using GraphicsDevice device = GraphicsDevice.Create(
            new FakeGraphicsBackend(new FakeBackendScript()),
            new GraphicsDeviceOptions { Logger = logger, Allocator = new HeapAllocator() }).Value;
        TextureHandle texture = device.CreateTexture(new TextureDescription
        {
            Format = TextureFormat.Rgba8UnormSrgb,
            Width = 1,
            Height = 1,
            Usage = TextureUsage.Sampled,
        }).Value;
        (TextureHandle Texture, TextureViewHandle View) handles = (texture, device.GetDefaultView(texture));
        device.Destroy(texture);
        return handles;
    }
}
