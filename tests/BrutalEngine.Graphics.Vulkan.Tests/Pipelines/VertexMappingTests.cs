using System;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// The vertex mapping's tables against literals from the Vulkan specification (the values BRUTAL's generated enums carry,
/// <c>Brutal.Vulkan/Generated/Enums/VkFormat.gen.cs</c> and <c>VkVertexInputRate.gen.cs</c>) and the byte sizes the
/// render interface documents on each <see cref="VertexFormat"/> member, never computed from the mapping; and the two
/// vertex portability checks (docs/design/graphics-vulkan.md section 3).
/// </summary>
public sealed class VertexMappingTests
{
    // VK_FORMAT_R32_SFLOAT 100, R32G32_SFLOAT 103, R32G32B32_SFLOAT 106, R32G32B32A32_SFLOAT 109, R16G16_SFLOAT 83,
    // R16G16B16A16_SFLOAT 97, R8G8B8A8_UNORM 37, R8G8B8A8_UINT 41, R32_UINT 98, R32G32_UINT 101, R32_SINT 99. The sizes
    // are the ones VertexFormat's members document (4 bytes per 32-bit component, 2 per 16-bit, 1 per 8-bit).
    public static TheoryData<VertexFormat, int, int> Formats => new()
    {
        { VertexFormat.Float32, 100, 4 },
        { VertexFormat.Float32x2, 103, 8 },
        { VertexFormat.Float32x3, 106, 12 },
        { VertexFormat.Float32x4, 109, 16 },
        { VertexFormat.Float16x2, 83, 4 },
        { VertexFormat.Float16x4, 97, 8 },
        { VertexFormat.Unorm8x4, 37, 4 },
        { VertexFormat.Uint8x4, 41, 4 },
        { VertexFormat.Uint32, 98, 4 },
        { VertexFormat.Uint32x2, 101, 8 },
        { VertexFormat.Sint32, 99, 4 },
    };

    // VK_VERTEX_INPUT_RATE_VERTEX 0, INSTANCE 1.
    public static TheoryData<VertexStepMode, int> StepModes => new()
    {
        { VertexStepMode.Vertex, 0 },
        { VertexStepMode.Instance, 1 },
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public void Map_EveryFormat(VertexFormat format, int expectedFormat, int expectedSize)
    {
        Assert.Equal(expectedFormat, (int)VertexMapping.ToFormat(format));
        Assert.Equal(expectedSize, VertexMapping.SizeOf(format));
    }

    // The table above lists every member once, so every defined value is accepted.
    [Fact]
    public void Map_EveryFormat_CoversEveryMember()
    {
        VertexFormat[] covered = [.. Formats.Select(row => row.Data.Item1)];

        Assert.Equal(Enum.GetValues<VertexFormat>(), covered);
    }

    [Theory]
    [MemberData(nameof(StepModes))]
    public void ToInputRate_EveryStepMode(VertexStepMode mode, int expected)
    {
        Assert.Equal(expected, (int)VertexMapping.ToInputRate(mode));
    }

    [Fact]
    public void ToInputRate_EveryStepMode_CoversEveryMember()
    {
        VertexStepMode[] covered = [.. StepModes.Select(row => row.Data.Item1)];

        Assert.Equal(Enum.GetValues<VertexStepMode>(), covered);
    }

    // One buffer with one attribute, under restrictions that forbid only access past the stride. An attribute that ends
    // exactly at the stride is inside it; the int.MaxValue row overflows an int sum of offset and size.
    [Theory]
    [InlineData(16, 12, VertexFormat.Float32, false)]
    [InlineData(16, 13, VertexFormat.Float32, true)]
    [InlineData(16, 0, VertexFormat.Float32x4, false)]
    [InlineData(16, 4, VertexFormat.Float32x4, true)]
    [InlineData(8, 0, VertexFormat.Float32x2, false)]
    [InlineData(8, 4, VertexFormat.Float32x2, true)]
    [InlineData(8, 4, VertexFormat.Float16x2, false)]
    [InlineData(12, 0, VertexFormat.Float32x3, false)]
    [InlineData(12, 1, VertexFormat.Float32x3, true)]
    [InlineData(0, 0, VertexFormat.Float32, true)]
    [InlineData(int.MaxValue, int.MaxValue - 1, VertexFormat.Float32, true)]
    [InlineData(int.MaxValue, int.MaxValue - 4, VertexFormat.Float32, false)]
    public void Portability_AttributePastStride_IsUnsupported(int stride, int offset, VertexFormat format, bool unsupported)
    {
        VertexBufferLayout[] buffers = [Layout(stride, new VertexAttribute(0, format, offset))];

        Result restricted = VertexMapping.CheckPortability(buffers, PastStrideRestricted);
        Result none = VertexMapping.CheckPortability(buffers, PortabilityRestrictions.None);

        AssertResult(restricted, unsupported ? VertexMapping.AttributePastStrideRestricted : null);
        AssertResult(none, null);
    }

    // Under the past-stride restriction every format is read and accepted: each fits a 16-byte stride at offset 0.
    [Theory]
    [MemberData(nameof(Formats))]
    public void Portability_EveryFormat_IsAccepted(VertexFormat format, int expectedFormat, int expectedSize)
    {
        _ = expectedFormat;
        VertexBufferLayout[] buffers = [Layout(16, new VertexAttribute(0, format, 16 - expectedSize))];

        AssertResult(VertexMapping.CheckPortability(buffers, PastStrideRestricted), null);
    }

    // Each attribute is checked against its own buffer's stride: the second buffer's attribute fits the first buffer's
    // stride but not its own, and the reverse fits only its own; the offender is the second attribute of a buffer.
    [Theory]
    [InlineData(64, 8, 4, true)]
    [InlineData(8, 64, 16, false)]
    [InlineData(64, 8, 0, false)]
    public void Portability_AttributePastStride_UsesItsOwnBuffer(int firstStride, int secondStride, int secondOffset, bool unsupported)
    {
        VertexBufferLayout[] buffers =
        [
            Layout(firstStride, new VertexAttribute(0, VertexFormat.Float32x2, 0)),
            Layout(secondStride, new VertexAttribute(1, VertexFormat.Float32, 0), new VertexAttribute(2, VertexFormat.Float32x2, secondOffset)),
        ];

        AssertResult(VertexMapping.CheckPortability(buffers, PastStrideRestricted), unsupported ? VertexMapping.AttributePastStrideRestricted : null);
    }

    // A stride must be a multiple of the alignment; an alignment that isn't positive (default restrictions) restricts
    // every stride, and an alignment of 1 (no portability subset) none. Attributes stay inside their strides here.
    [Theory]
    [InlineData(4, 0, false)]
    [InlineData(4, 4, false)]
    [InlineData(4, 8, false)]
    [InlineData(4, 2, true)]
    [InlineData(4, 5, true)]
    [InlineData(4, 6, true)]
    [InlineData(4, 7, true)]
    [InlineData(16, 48, false)]
    [InlineData(16, 20, true)]
    [InlineData(16, 8, true)]
    [InlineData(1, 7, false)]
    [InlineData(1, 0, false)]
    [InlineData(0, 4, true)]
    [InlineData(0, 0, true)]
    [InlineData(-4, 8, true)]
    public void StrideAlignment_IsUnsupported(int alignment, int stride, bool unsupported)
    {
        VertexBufferLayout[] buffers = [Layout(stride)];
        PortabilityRestrictions restrictions = PortabilityRestrictions.None with { MinVertexInputBindingStrideAlignment = alignment };

        Result result = VertexMapping.CheckPortability(buffers, restrictions);

        AssertResult(result, unsupported ? VertexMapping.StrideAlignmentRestricted : null);
    }

    // No portability subset (None) accepts any stride, and only the second buffer breaks the alignment.
    [Fact]
    public void StrideAlignment_NoneAcceptsAnyStride_SecondBufferChecked()
    {
        VertexBufferLayout[] buffers = [Layout(16), Layout(7)];
        PortabilityRestrictions restrictions = PortabilityRestrictions.None with { MinVertexInputBindingStrideAlignment = 4 };

        AssertResult(VertexMapping.CheckPortability(buffers, PortabilityRestrictions.None), null);
        AssertResult(VertexMapping.CheckPortability(buffers, restrictions), VertexMapping.StrideAlignmentRestricted);
    }

    // The first broken rule wins, buffer by buffer, the stride before the attributes.
    [Theory]
    [InlineData(16, 13, 6, 0, "attribute")]
    [InlineData(6, 0, 16, 13, "stride")]
    [InlineData(6, 13, 16, 0, "stride")]
    public void Portability_FirstBrokenRule_IsReported(int firstStride, int firstOffset, int secondStride, int secondOffset, string expected)
    {
        VertexBufferLayout[] buffers =
        [
            Layout(firstStride, new VertexAttribute(0, VertexFormat.Float32, firstOffset)),
            Layout(secondStride, new VertexAttribute(1, VertexFormat.Float32, secondOffset)),
        ];
        PortabilityRestrictions restrictions = PastStrideRestricted with { MinVertexInputBindingStrideAlignment = 4 };

        string message = expected == "stride" ? VertexMapping.StrideAlignmentRestricted : VertexMapping.AttributePastStrideRestricted;
        AssertResult(VertexMapping.CheckPortability(buffers, restrictions), message);
    }

    [Fact]
    public void Portability_NoBuffers_Succeeds()
    {
        PortabilityRestrictions restrictions = PastStrideRestricted with { MinVertexInputBindingStrideAlignment = 0 };

        AssertResult(VertexMapping.CheckPortability([], restrictions), null);
    }

    // Every member and every result of the portability check, warmed up once, then measured: the class documents that
    // nothing allocates unless it throws.
    [Fact]
    public void Map_EveryValueAndCheck_AllocatesNothing()
    {
        VertexFormat[] formats = Enum.GetValues<VertexFormat>();
        VertexStepMode[] modes = Enum.GetValues<VertexStepMode>();
        VertexBufferLayout[] inside = [Layout(16, new VertexAttribute(0, VertexFormat.Float32x4, 0)), Layout(8, new VertexAttribute(1, VertexFormat.Unorm8x4, 4))];
        VertexBufferLayout[] past = [Layout(16, new VertexAttribute(0, VertexFormat.Float32x4, 4))];
        VertexBufferLayout[] unaligned = [Layout(6)];
        PortabilityRestrictions restrictions = PastStrideRestricted with { MinVertexInputBindingStrideAlignment = 4 };
        long checksum = Run(formats, modes, inside, past, unaligned, restrictions);

        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Run(formats, modes, inside, past, unaligned, restrictions);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);

        // Twice: the Vulkan formats (974) and sizes (76), the input rates (1), and two of the four checks succeeding.
        Assert.Equal(2 * (974 + 76 + 1 + 2), checksum);
    }

    internal static VertexBufferLayout Layout(int stride, params VertexAttribute[] attributes) => new(stride, VertexStepMode.Vertex, attributes);

    private static PortabilityRestrictions PastStrideRestricted => PortabilityRestrictions.None with { VertexAttributeAccessBeyondStride = false };

    private static long Run(VertexFormat[] formats, VertexStepMode[] modes, VertexBufferLayout[] inside, VertexBufferLayout[] past, VertexBufferLayout[] unaligned, PortabilityRestrictions restrictions)
    {
        long checksum = 0;
        for (int i = 0; i < formats.Length; i++)
        {
            checksum += (int)VertexMapping.ToFormat(formats[i]) + VertexMapping.SizeOf(formats[i]);
        }

        for (int i = 0; i < modes.Length; i++)
        {
            checksum += (int)VertexMapping.ToInputRate(modes[i]);
        }

        checksum += Succeeded(VertexMapping.CheckPortability(inside, restrictions));
        checksum += Succeeded(VertexMapping.CheckPortability(past, restrictions));
        checksum += Succeeded(VertexMapping.CheckPortability(unaligned, restrictions));
        checksum += Succeeded(VertexMapping.CheckPortability(inside, PortabilityRestrictions.None));
        return checksum;
    }

    private static int Succeeded(Result result) => result.IsSuccess ? 1 : 0;

    private static void AssertResult(Result result, string? unsupportedMessage)
    {
        if (unsupportedMessage is null)
        {
            Assert.True(result.IsSuccess, result.IsSuccess ? string.Empty : result.Error.ToString());
            return;
        }

        Assert.True(result.TryGetError(out EngineError error));
        Assert.Equal(ErrorKind.Unsupported, error.Kind);
        Assert.Equal(unsupportedMessage, error.Message);
        Assert.Equal(0, error.NativeCode);
    }
}
