namespace BrutalEngine.Graphics.Conformance.Misuse;

/// <summary>
/// Every misuse exception docs/design/graphics.md documents, in its numbered sections and in its unnumbered section "The
/// backend interface", cited by section and quoted phrase, each with the one conformance row that asserts its type and
/// the part of its message that tells it apart: a row of another category where one already does, else a
/// <see cref="MisuseTests"/> row. <see cref="MisuseChecklistTests"/> checks that every
/// entry names a test (and theory row) that exists, and that every <see cref="MisuseTests"/> row is cited.
/// </summary>
/// <remarks>
/// A sentence that lists several exceptions (or several cases of one, such as three invalid options) has one entry per
/// case. A row of a table (the copy rules) is one entry, with one violation of it: the front end's checks are the same
/// on every backend, and Graphics.Tests covers each rule's cases. The Test is <c>Class.Method</c>; the Row, when the test
/// is a theory, is its first argument.
/// </remarks>
internal static class MisuseChecklist
{
    private const string Documented = "MisuseTests.Documented_Throws";
    private const string Window = "MisuseTests.Window_Throws";
    private const string Lost = "MisuseTests.Lost_Throws";
    private const string Validation = "ResourceTests.Validation_Throws";
    private const string BackendInterface = "The backend interface";

    /// <summary>Gets the entries, in the note's order.</summary>
    public static Entry[] Entries { get; } =
    [
        // Section 1, object model, handles, ownership and destruction.
        new("1", "A stale handle throws `StaleHandleException`", "HandleTests.StaleNullForeign_PerKind", null),
        new("1", "`default` throws `ArgumentException`", "HandleTests.StaleNullForeign_PerKind", null),
        new("1", "binding it throws `StaleHandleException` naming the dead resource", "HandleTests.DependentViewsAndBindGroups", null),
        new("1", "Every member except `Dispose`, `Adapter` and `Capabilities` throws `ObjectDisposedException` afterwards", Documented, "device used after Dispose"),

        // Section 2, device creation, adapters and capabilities.
        new("2", "Invalid options (`FramesInFlight` outside 1..3", Documented, "options FramesInFlight 4"),
        new("2", "a null logger", Documented, "options null logger"),
        new("2", "required and optional features overlapping) throw `ArgumentException`", Documented, "options features overlap"),
        new("2", "Using a feature that isn't in `Capabilities.Features` throws `InvalidOperationException`", "ResourceTests.Validation_AnisotropyAboveTheLimit_Throws", null),

        // Section 3, swapchains.
        new("3", "a disposed window still surfaces as `ObjectDisposedException`", Window, "swapchain for a disposed window"),
        new("3", "`CreateSwapchain` for a window that already has a live swapchain throws `InvalidOperationException`", Window, "swapchain for a window that has one"),
        new("3", "if they wait for a frame that hasn't been submitted", Window, "swapchain waiting for an unsubmitted frame"),
        new("3", "Options outside their enums throw `ArgumentOutOfRangeException`", Window, "swapchain options outside their enums"),
        new("3", "`Destroy` of either", Window, "Destroy of a swapchain image's texture"),
        new("3", "`Destroy` of either", Window, "Destroy of a swapchain image's view"),
        new("3", "`CreateTextureView` of the texture throw `InvalidOperationException`", Window, "view of a swapchain image's texture"),
        new("3", "a second acquire in the same frame throws `InvalidOperationException`", Window, "second acquire in a frame"),

        // Section 4, frame lifecycle.
        new("4", "`BeginFrame` with a frame already open", Documented, "BeginFrame with a frame open"),
        new("4", "`SubmitFrame` with a stale or foreign `CommandList`", Documented, "SubmitFrame with a stale command list"),
        new("4", "`SubmitFrame` with a stale or foreign `CommandList`", Documented, "SubmitFrame with a foreign command list"),
        new("4", "A `CommandList` copy used after its frame was submitted throws `InvalidOperationException`", Documented, "command list used after its frame"),

        // Section 5, resource descriptions.
        new("5", "`Destroy(TextureViewHandle)` on it throws `InvalidOperationException`", Documented, "Destroy of a default view"),
        new("5", "`GetDefaultView` and `CreateTextureView` on it throw `InvalidOperationException`", "ResourceTests.CopyOnlyTexture_HasNoViews", null),
        new("5", "Structurally invalid description: zero size or usage", Validation, "buffer size 0"),
        new("5", "Structurally invalid description: zero size or usage", Validation, "buffer usage none"),
        new("5", "mip count above `floor(log2(max(w,h)))+1`", Validation, "texture mips past the chain"),
        new("5", "a view outside its texture", Validation, "view base mip past the texture"),
        new("5", "`Readback` with a non-copy usage", "ResourceTests.Buffers_EveryUsageAndMemory", "Readback"),
        new("5", "a non-positive `MaxAnisotropy`", Validation, "sampler anisotropy 0"),
        new("5", "A limit exceeded (`Width > MaxTextureDimension2D`)", Validation, "texture width past the limit"),
        new("5", "a feature not enabled (`MaxAnisotropy > 1` without `SamplerAnisotropy`)", "ResourceTests.Validation_AnisotropyAboveTheLimit_Throws", null),

        // Section 6, uploads, transient data and readback.
        new("6", "Using one after its frame was submitted is a stale handle", Documented, "alias used after its frame"),
        new("6", "`Destroy` of an alias throws `ArgumentException`", Documented, "Destroy of an alias"),
        new("6", "null: `ArgumentException`", Documented, "copy with a null handle"),
        new("6", "not live: `StaleHandleException`", Documented, "copy with a stale handle"),
        new("6", "A non-`Readback` buffer throws `ArgumentException`", Documented, "TryReadBuffer of a non-Readback buffer"),
        new("6", "an empty read", Documented, "TryReadBuffer empty"),
        new("6", "one outside the buffer `ArgumentOutOfRangeException`", Documented, "TryReadBuffer outside the buffer"),
        new("6", "The source has `CopySource` usage and the destination `CopyDestination`", Documented, "copy rule: usage"),
        new("6", "Buffer ranges lie inside the buffer", Documented, "copy rule: buffer range"),
        new("6", "`MipLevel < MipLevels`, `ArrayLayer < ArrayLayers`", Documented, "copy rule: texture location"),
        new("6", "`Aspect` is `Color` for color formats", Documented, "copy rule: aspect"),
        new("6", "for buffer-texture copies it is a multiple of 256", Documented, "copy rule: row pitch"),
        new("6", "`data` holds `BytesPerRow * (Height - 1) + Width * texelSize` bytes", Documented, "copy rule: WriteTexture data"),
        new("6", "Same format, sample count 1", Documented, "copy rule: texture copy format"),

        // Section 7, shaders and pipelines.
        new("7", "length a multiple of 4", Documented, "SPIR-V length"),
        new("7", "the magic number `0x07230203`) and throws `ArgumentException`", Documented, "SPIR-V magic"),
        new("7", "A pass whose attachments don't match the bound pipeline's formats throws `InvalidOperationException` at `SetPipeline`", Documented, "pipeline formats differ from the attachments"),

        // Section 8, bind groups.
        new("8", "Creating one outside an open frame throws `InvalidOperationException`", "BindGroupTests.Frame_ValidOnlyInItsFrame", null),
        new("8", "using one in a later frame throws `StaleHandleException`", "BindGroupTests.Frame_ValidOnlyInItsFrame", null),
        new("8", "every binding filled exactly once", Documented, "bind group binding missing"),
        new("8", "every binding filled exactly once", Documented, "bind group binding filled twice"),
        new("8", "with a resource of the declared type", Documented, "bind group entry of the wrong type"),
        new("8", "and the needed usage", Documented, "bind group buffer without the needed usage"),
        new("8", "uniform offsets aligned to `MinUniformBufferOffsetAlignment`", "BindGroupTests.OffsetAlignment_IsHonouredAndChecked", null),
        new("8", "Layouts reject duplicate binding numbers", Documented, "layout with a duplicate binding"),
        new("8", "and `Count < 1`", Documented, "layout entry count 0"),

        // Section 9, command lists and passes: the encoding rules.
        new("9", "one pass open at a time", Documented, "pass begun with a pass open"),
        new("9", "`End` before the next pass, a copy or `SubmitFrame`", Documented, "copy with a pass open"),
        new("9", "`End` before the next pass, a copy or `SubmitFrame`", Documented, "SubmitFrame with a pass open"),
        new("9", "draws need a pipeline", Documented, "draw without a pipeline"),
        new("9", "every bind group its layout declares", Documented, "draw without a declared bind group"),
        new("9", "the vertex buffers it declares", Documented, "draw without a declared vertex buffer"),
        new("9", "bind groups must match the pipeline layout's group at that index", "BindGroupTests.LayoutMismatch_IsRefused", null),
        new("9", "push constants must lie inside the layout's range", Documented, "push constants past the range"),
        new("9", "a texture can't be both an attachment and sampled in the same pass", Documented, "attachment sampled in its pass"),
        new("9", "debug groups must balance within a pass", Documented, "debug group open at a pass's End"),
        new("9", "and within the frame", Documented, "debug group open at SubmitFrame"),
        new("9", "`SetBindGroup` before any `SetPipeline` in the pass throws", Documented, "SetBindGroup before SetPipeline"),
        new("9", "`DrawIndexed` also needs an index buffer", Documented, "DrawIndexed without an index buffer"),
        new("9", "The rule is checked at `SetPipeline`", Documented, "pipeline formats differ from the attachments"),

        // Debug groups need a label: the front end refuses default(DebugLabel) as argument misuse (ArgumentException naming
        // the label parameter), as the next bullet says of null handles, rather than as an encoding rule.
        new("9", "Debug groups need a label", Documented, "debug group without a label"),
        new("9", "can't be closed inside one", Documented, "frame debug group closed in a pass"),

        // Section 9: the checks that aren't encoding rules.
        new("9", "null handles", Documented, "null pipeline"),
        new("9", "a buffer without `Vertex` or `Index` usage", Documented, "vertex buffer without Vertex usage"),
        new("9", "a buffer without `Vertex` or `Index` usage", Documented, "index buffer without Index usage"),
        new("9", "attachment textures without `ColorTarget` or `DepthStencilTarget` usage", Documented, "attachment without ColorTarget usage"),
        new("9", "attachments with different sample counts", Documented, "attachments with different sample counts"),
        new("9", "a negative bind group index", Documented, "negative bind group index"),
        new("9", "vertex slot", Documented, "negative vertex slot"),
        new("9", "vertex buffer offset", Documented, "negative vertex buffer offset"),
        new("9", "or push-constant offset", Documented, "negative push-constant offset"),
        new("9", "undefined `LoadOp`, `StoreOp` and `IndexFormat` values", Documented, "undefined LoadOp"),
        new("9", "undefined `LoadOp`, `StoreOp` and `IndexFormat` values", Documented, "undefined StoreOp"),
        new("9", "undefined `LoadOp`, `StoreOp` and `IndexFormat` values", Documented, "undefined IndexFormat"),
        new("9", "a depth clear outside 0 to 1", Documented, "depth clear outside 0 to 1"),
        new("9", "more color attachments than `MaxColorTargets`", Documented, "more color attachments than MaxColorTargets"),
        new("9", "or none at all", Documented, "no color attachment"),

        // Section 10, the minimal frame graph.
        new("10", "is refused at `SubmitFrame` with `InvalidOperationException`", Documented, "two states of one subresource at SubmitFrame"),
        new("10", "a copy-only description throws `ArgumentException`", Documented, "copy-only transient texture"),
        new("10", "a `Load` throws `InvalidOperationException`", Documented, "transient texture loaded"),

        // Section 11, timestamp queries (labels).
        new("11", "`CreateDebugLabel` rejects an empty name with `ArgumentException`", Documented, "empty debug label"),
        new("11", "as it does `null` with `ArgumentNullException`", Documented, "null debug label"),

        // Section 12, device lost.
        new("12", "`GetFormatSupport` throws `InvalidOperationException`", Lost, "GetFormatSupport after a failed re-creation"),
        new("12", "the device isn't lost", Documented, "Recover on a device that isn't lost"),
        new("12", "a frame is open", Lost, "Recover with a frame open"),
        new("12", "an owner calls `Recover` or `Dispose` from its callback", Lost, "Recover from an owner's OnDeviceLost"),
        new("12", "an owner calls `Recover` or `Dispose` from its callback", Lost, "Dispose from an owner's OnDeviceRecreated"),
        new("12", "`null` throws `ArgumentNullException`", Documented, "RegisterOwner with null"),

        // Section 13, errors and diagnostics.
        new("13", "which throws `GpuResourceLeakException` listing them", Documented, "ThrowIfLeaks with a live object"),

        // Section 14, threading and allocation.
        new("14", "throws `WrongThreadException` with the API name", Documented, "call from another thread"),

        // The backend interface (unnumbered).
        new(BackendInterface, "throws if T isn't Kind's payload type", Documented, "Payload of the wrong type"),
        new(BackendInterface, "on a device created without `Validation`", Documented, "InjectValidationError without Validation"),
        new(BackendInterface, "(or a lost one) it throws `InvalidOperationException`", Lost, "InjectValidationError on a lost device"),
        new(BackendInterface, "the backend's own member does the same", Documented, "backend InjectValidationError without validation"),
    ];

    /// <summary>One documented exception and the row that asserts it.</summary>
    /// <param name="Section">The graphics note's section number, or the exact heading of an unnumbered section.</param>
    /// <param name="Quote">The phrase of that section that documents the exception, quoted exactly.</param>
    /// <param name="Test">The asserting test, as <c>Class.Method</c>.</param>
    /// <param name="Row">The theory row (its first argument), or <see langword="null"/> for a fact or a whole theory.</param>
    internal sealed record Entry(string Section, string Quote, string Test, string? Row);
}
