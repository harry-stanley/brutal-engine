using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Text.Tests.Fonts;
using Xunit;

namespace BrutalEngine.Text.Tests;

/// <summary>A font's options: each documented range, checked by a load before it allocates (docs/design/text.md, section 1).</summary>
public sealed class FontOptionsTests
{
    [Theory]
    [InlineData(0, -1, true)]
    [InlineData(65_535, -1, true)]
    [InlineData(-1, -1, false)]
    [InlineData(int.MinValue, -1, false)]
    [InlineData(65_536, -1, false)]
    [InlineData(-1, 0, false)] // the face index is named first
    [InlineData(0, 0, false)]
    [InlineData(0, 1, true)]
    [InlineData(0, 256, true)]
    [InlineData(0, 257, false)]
    public void Ranges(int faceIndex, int nameLength, bool valid)
    {
        TrackingAllocator allocator = FontLoadTests.NewAllocator();
        using TextSystem system = FontLoadTests.Create(allocator);
        FontOptions options = new() { FaceIndex = faceIndex, Name = nameLength < 0 ? null : new string('n', nameLength) };
        long allocations = allocator.TotalAllocationCount;

        // The options come before the bytes: there are none here.
        Exception? error = Record.Exception(() => Assert.Equal(ErrorKind.InvalidData, system.LoadFont([], options).Error.Kind));

        Assert.Equal(allocations, allocator.TotalAllocationCount);
        if (valid)
        {
            Assert.Null(error);
        }
        else if (faceIndex != 0)
        {
            ArgumentOutOfRangeException outside = Assert.IsType<ArgumentOutOfRangeException>(error);
            Assert.Equal(("options", (object)faceIndex), (outside.ParamName, outside.ActualValue));
            Assert.Contains("FontOptions.FaceIndex must be from 0 to 65,535", outside.Message, StringComparison.Ordinal);
        }
        else
        {
            ArgumentException wrong = Assert.IsType<ArgumentException>(error);
            Assert.Equal("options", wrong.ParamName);
            Assert.Contains("FontOptions.Name must be null or 1 to 256 characters long", wrong.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void LongestName_IsKeptWhole()
    {
        using TextSystem system = FontLoadTests.Create(FontLoadTests.NewAllocator());
        string name = new string('n', 255) + "\n";

        Assert.Equal(name, system.LoadFont(new TestFontBuilder().Build(), new FontOptions { Name = name }).Value.Name);
    }
}
