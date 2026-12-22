using System;
using System.Globalization;
using BrutalEngine.Core;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// Binds, when a text system is created, every FreeType import Text calls later, by calling each once in a form that
/// does nothing (docs/design/text.md section 2, "NativeAOT and trimming").
/// </summary>
/// <remarks>
/// <para>
/// The JIT and NativeAOT both bind an import on its first call, and on the JIT that binding allocates managed memory.
/// Binding here keeps that out of every later call, and turns a missing export into a failed creation instead of an
/// exception in the middle of a frame.
/// </para>
/// <para>
/// Each call passes a null library, face, slot, buffer or source, or an unknown module, which FreeType 2.14.3 rejects
/// before reading or writing anything; <c>FT_Bitmap_Init</c> and <c>FT_Bitmap_Done</c> get an empty local bitmap. The
/// status each returns is known, so a different one means the loaded library isn't the pinned build.
/// </para>
/// <para>
/// <c>FT_New_Library</c>, <c>FT_Add_Default_Modules</c> and <c>FT_Library_Version</c> aren't here: creation calls them
/// itself. Stateless; called on the thread that owns the library.
/// </para>
/// </remarks>
internal static unsafe class ImportBinding
{
    // freetype/fterrdef.h in Ahwoo.Brutal.FreeType 2026.10.2; FtCheck.Name has their names.
    private const int InvalidArgument = 0x06;
    private const int MissingModule = 0x0B;
    private const int InvalidLibraryHandle = 0x21;
    private const int InvalidFaceHandle = 0x23;

    /// <summary>Binds <c>FT_Done_Library</c>, with a null library.</summary>
    /// <returns><see cref="Check"/>'s result for the call.</returns>
    /// <exception cref="DllNotFoundException">The FreeType library, or one it needs, can't be loaded.</exception>
    /// <exception cref="EntryPointNotFoundException">The library doesn't export the function.</exception>
    /// <remarks>
    /// On its own because it comes before <c>FT_New_Library</c>: once a library exists, releasing it can't fail to bind.
    /// </remarks>
    internal static Result BindDoneLibrary() =>
        Check([new BindingCall("FT_Done_Library", FreeTypeNative.DoneLibrary(0), InvalidLibraryHandle)]);

    /// <summary>Binds every other import creation doesn't call itself: <see cref="CallAll"/>, checked.</summary>
    /// <param name="library">A live library.</param>
    /// <returns><see cref="Check"/>'s result for the calls.</returns>
    /// <exception cref="EntryPointNotFoundException">The library doesn't export one of the functions.</exception>
    internal static Result BindAll(nint library) => Check(CallAll(library));

    /// <summary>Makes each binding call once.</summary>
    /// <param name="library">A live library, which none of the calls changes.</param>
    /// <returns>Each call with the status it returned and the one FreeType 2.14.3 returns. A new array.</returns>
    /// <exception cref="EntryPointNotFoundException">The library doesn't export one of the functions.</exception>
    internal static BindingCall[] CallAll(nint library)
    {
        // Sound: every face, slot, buffer and source is null, which each function rejects before reading it (the note's
        // probe); the out-pointers are locals that outlive the calls; the UTF-8 literals are zero-terminated and live in
        // the assembly's data. The bitmap's buffer is null before and after FT_Bitmap_Init, so FT_Bitmap_Done frees
        // nothing.
        FtFaceRec* face = null;
        FtBitmap bitmap = new() { Rows = 1 };
        FreeTypeNative.BitmapInit(&bitmap);
        int value = 0;
        fixed (byte* unknown = "none"u8)
        {
            return
            [
                new("FT_Bitmap_Init", (int)bitmap.Rows, 0),
                new("FT_Bitmap_Done", FreeTypeNative.BitmapDone(library, &bitmap), 0),
                new("FT_Bitmap_Convert", FreeTypeNative.BitmapConvert(library, null, null, 1), InvalidArgument),
                new("FT_Property_Set", FreeTypeNative.PropertySet(library, unknown, unknown, &value), MissingModule),
                new("FT_New_Memory_Face", FreeTypeNative.NewMemoryFace(library, null, default, default, &face), InvalidArgument),
                new("FT_Done_Face", FreeTypeNative.DoneFace(null), InvalidFaceHandle),
                new("FT_Get_Font_Format", FreeTypeNative.GetFontFormat(null) == null ? 0 : 1, 0),
                new("FT_Select_Charmap", FreeTypeNative.SelectCharmap(null, 0), InvalidFaceHandle),
                new("FT_Set_Pixel_Sizes", FreeTypeNative.SetPixelSizes(null, 0, 0), InvalidFaceHandle),
                new("FT_Select_Size", FreeTypeNative.SelectSize(null, 0), InvalidFaceHandle),
                new("FT_Get_Char_Index", (int)FreeTypeNative.GetCharIndex(null, default), 0),
                new("FT_Load_Glyph", FreeTypeNative.LoadGlyph(null, 0, 0), InvalidFaceHandle),
                new("FT_Render_Glyph", FreeTypeNative.RenderGlyph(null, 0), InvalidArgument),
                new("FT_Get_Kerning", FreeTypeNative.GetKerning(null, 0, 0, 0, null), InvalidFaceHandle),
            ];
        }
    }

    /// <summary>Checks the statuses of binding calls.</summary>
    /// <param name="calls">The calls made.</param>
    /// <returns>
    /// Success, or an <see cref="ErrorKind.Native"/> error naming the first call whose status isn't the expected one,
    /// with both statuses; its native code is the status returned.
    /// </returns>
    /// <remarks>Allocates only the failure's message.</remarks>
    internal static Result Check(ReadOnlySpan<BindingCall> calls)
    {
        foreach (BindingCall call in calls)
        {
            if (call.Status != call.Expected)
            {
                return EngineError.Native(call.Status, string.Create(
                    CultureInfo.InvariantCulture,
                    $"{call.Function} returned 0x{call.Status:X2} for a call that does nothing, not 0x{call.Expected:X2}: the FreeType library isn't the one the engine ships."));
            }
        }

        return Result.Success;
    }

    /// <summary>One binding call: the function, the status it returned and the status it should return.</summary>
    /// <param name="Function">The FreeType function's name.</param>
    /// <param name="Status">
    /// What it returned; for the functions that return no status, a value that is 0 when they did what's expected.
    /// </param>
    /// <param name="Expected">What FreeType 2.14.3 returns.</param>
    internal readonly record struct BindingCall(string Function, int Status, int Expected);
}
