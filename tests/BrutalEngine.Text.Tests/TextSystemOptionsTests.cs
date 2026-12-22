using System;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Text.Tests;

/// <summary>The text system's options: their defaults and each documented range (docs/design/text.md, section 1).</summary>
public sealed class TextSystemOptionsTests
{
    private const int MiB = 1024 * 1024;

    [Theory]
    [InlineData(nameof(TextSystemOptions.AtlasPageSize), 255, false)]
    [InlineData(nameof(TextSystemOptions.AtlasPageSize), 256, true)]
    [InlineData(nameof(TextSystemOptions.AtlasPageSize), 3000, false)]
    [InlineData(nameof(TextSystemOptions.AtlasPageSize), 4096, true)]
    [InlineData(nameof(TextSystemOptions.AtlasPageSize), 8192, false)]
    [InlineData(nameof(TextSystemOptions.AtlasPageSize), 128, false)]
    [InlineData(nameof(TextSystemOptions.AtlasPageSize), int.MinValue, false)]
    [InlineData(nameof(TextSystemOptions.MaxDynamicPages), 0, false)]
    [InlineData(nameof(TextSystemOptions.MaxDynamicPages), 1, true)]
    [InlineData(nameof(TextSystemOptions.MaxDynamicPages), 64, true)]
    [InlineData(nameof(TextSystemOptions.MaxDynamicPages), 65, false)]
    [InlineData(nameof(TextSystemOptions.MaxDynamicPages), -1, false)]
    [InlineData(nameof(TextSystemOptions.MaxCachedGlyphs), 255, false)]
    [InlineData(nameof(TextSystemOptions.MaxCachedGlyphs), 256, true)]
    [InlineData(nameof(TextSystemOptions.MaxCachedGlyphs), 1_048_576, true)]
    [InlineData(nameof(TextSystemOptions.MaxCachedGlyphs), 1_048_577, false)]
    [InlineData(nameof(TextSystemOptions.MaxCachedGlyphs), -1, false)]
    [InlineData(nameof(TextSystemOptions.MaxFontBytes), 0L, false)]
    [InlineData(nameof(TextSystemOptions.MaxFontBytes), 1L, true)]
    [InlineData(nameof(TextSystemOptions.MaxFontBytes), 256L * MiB, true)]
    [InlineData(nameof(TextSystemOptions.MaxFontBytes), (256L * MiB) + 1, false)]
    [InlineData(nameof(TextSystemOptions.MaxFontBytes), -1L, false)]
    public void Ranges(string option, object value, bool valid)
    {
        TextSystemOptions options = With(option, value);

        if (valid)
        {
            options.Validate();
            return;
        }

        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
        Assert.Equal("options", error.ParamName);
        Assert.Equal(value, error.ActualValue);
        Assert.Contains("TextSystemOptions." + option + " must be", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Nulls_Throw()
    {
        TextSystemOptions options = new() { Allocator = null! };

        ArgumentNullException error = Assert.Throws<ArgumentNullException>(options.Validate);
        Assert.Equal("options", error.ParamName);
        Assert.Contains("TextSystemOptions.Allocator", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_SeveralBroken_NamesTheFirst()
    {
        TextSystemOptions options = new()
        {
            Allocator = null!,
            AtlasPageSize = 0,
            MaxDynamicPages = 0,
            MaxCachedGlyphs = 0,
            MaxFontBytes = 0,
        };

        _ = Assert.Throws<ArgumentNullException>(options.Validate);
        options = options with { Allocator = new HeapAllocator() };
        AssertNames(options, nameof(options.AtlasPageSize));
        options = options with { AtlasPageSize = 1024 };
        AssertNames(options, nameof(options.MaxDynamicPages));
        options = options with { MaxDynamicPages = 4 };
        AssertNames(options, nameof(options.MaxCachedGlyphs));
        options = options with { MaxCachedGlyphs = 256 };
        AssertNames(options, nameof(options.MaxFontBytes));
    }

    [Fact]
    public void Defaults_AreTheDocumentedOnesAndValid()
    {
        TextSystemOptions options = new() { Allocator = new HeapAllocator() };

        Assert.Null(options.Logger);
        Assert.Equal(1024, options.AtlasPageSize);
        Assert.Equal(4, options.MaxDynamicPages);
        Assert.Equal(16_384, options.MaxCachedGlyphs);
        Assert.Equal(67_108_864L, options.MaxFontBytes);
        options.Validate();
    }

    private static TextSystemOptions With(string option, object value)
    {
        TextSystemOptions options = new() { Allocator = new HeapAllocator() };
        return option switch
        {
            nameof(TextSystemOptions.AtlasPageSize) => options with { AtlasPageSize = (int)value },
            nameof(TextSystemOptions.MaxDynamicPages) => options with { MaxDynamicPages = (int)value },
            nameof(TextSystemOptions.MaxCachedGlyphs) => options with { MaxCachedGlyphs = (int)value },
            nameof(TextSystemOptions.MaxFontBytes) => options with { MaxFontBytes = (long)value },
            _ => throw new ArgumentOutOfRangeException(nameof(option), option, "Not a ranged option."),
        };
    }

    private static void AssertNames(TextSystemOptions options, string option)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
        Assert.Contains("TextSystemOptions." + option + " ", error.Message, StringComparison.Ordinal);
    }
}
