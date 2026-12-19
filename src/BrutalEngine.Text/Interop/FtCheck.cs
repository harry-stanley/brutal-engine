using System;
using System.Globalization;
using BrutalEngine.Core;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// The one place every FreeType status (<c>FT_Error</c>) goes through: success or an <see cref="EngineError"/> naming
/// the call, FreeType's name for the error and its code (docs/design/text.md section 2, "Status checks:
/// <c>FtCheck</c>").
/// </summary>
/// <remarks>
/// <para>
/// <c>FT_Error_String</c> returns null in the pinned build, so the names come from this type's own table of the 94
/// errors of <c>freetype/fterrdef.h</c> in <c>Ahwoo.Brutal.FreeType</c> 2026.10.2, from <c>Cannot_Open_Resource</c>
/// (0x01) to <c>Corrupted_Font_Glyphs</c> (0xBA).
/// </para>
/// <para>
/// Error kinds: <c>Unknown_File_Format</c> (0x02) is <see cref="ErrorKind.Unsupported"/>; <c>Out_Of_Memory</c> (0x40)
/// is <see cref="ErrorKind.OutOfMemory"/>; the font-data families 0x03-0x04, 0x08-0x0A, 0x10-0x18 (glyphs), 0x51-0x58
/// (streams), 0x80-0x9E (TrueType and SFNT), 0xA0-0xA4 (CFF) and 0xB0-0xBA (BDF) are
/// <see cref="ErrorKind.InvalidData"/>; every other code, unknown codes included, is <see cref="ErrorKind.Native"/>
/// (an engine bug or a broken native build). Every error carries the FreeType code as
/// <see cref="EngineError.NativeCode"/>.
/// </para>
/// <para>Thread safety: every member is pure and safe to call from any thread.</para>
/// </remarks>
internal static class FtCheck
{
    /// <summary>Checks the status a FreeType call returned.</summary>
    /// <param name="error">The <c>FT_Error</c> the call returned; 0 (<c>FT_Err_Ok</c>) is success.</param>
    /// <param name="call">The FreeType function's name, such as <c>FT_New_Memory_Face</c>.</param>
    /// <returns>
    /// <see cref="Result.Success"/> for 0; otherwise a failure holding <see cref="Error(int, string)"/>'s value.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="call"/> is <see langword="null"/>.</exception>
    /// <remarks>Allocates nothing on success; on failure it allocates the error's message.</remarks>
    public static Result Check(int error, string call)
    {
        ArgumentNullException.ThrowIfNull(call);
        return error == 0 ? Result.Success : Result.Failure(Error(error, call));
    }

    /// <summary>Creates the error for a FreeType call that failed.</summary>
    /// <param name="error">The non-zero <c>FT_Error</c> the call returned.</param>
    /// <param name="call">The FreeType function's name, such as <c>FT_New_Memory_Face</c>.</param>
    /// <returns>
    /// An error of the code's kind (see the remarks on <see cref="FtCheck"/>), with <paramref name="error"/> as its
    /// native code and the message <c>"&lt;call&gt; failed: &lt;name&gt; (0x&lt;code&gt;)"</c>, the code in at least
    /// two upper-case hex digits: <c>"FT_New_Memory_Face failed: Unknown_File_Format (0x02)"</c>.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="call"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="error"/> is 0, which is success.</exception>
    /// <remarks>Allocates the message.</remarks>
    public static EngineError Error(int error, string call)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentOutOfRangeException.ThrowIfZero(error);
        string message = string.Create(CultureInfo.InvariantCulture, $"{call} failed: {Name(error)} (0x{error:X2})");
        return error switch
        {
            0x02 => new EngineError(ErrorKind.Unsupported, message, error),
            0x40 => new EngineError(ErrorKind.OutOfMemory, message, error),
            _ when IsFontData(error) => new EngineError(ErrorKind.InvalidData, message, error),
            _ => EngineError.Native(error, message),
        };
    }

    /// <summary>Returns FreeType's name for an error code.</summary>
    /// <param name="error">An <c>FT_Error</c>.</param>
    /// <returns>
    /// The <c>freetype/fterrdef.h</c> name without its <c>FT_Err_</c> prefix, such as <c>Unknown_File_Format</c>; for
    /// a code the header doesn't define (0 included), <c>0x</c> and the code in at least two upper-case hex digits.
    /// </returns>
    /// <remarks>Allocates nothing for a defined code; allocates the hex text for any other.</remarks>
    public static string Name(int error) => error switch
    {
        0x01 => "Cannot_Open_Resource",
        0x02 => "Unknown_File_Format",
        0x03 => "Invalid_File_Format",
        0x04 => "Invalid_Version",
        0x05 => "Lower_Module_Version",
        0x06 => "Invalid_Argument",
        0x07 => "Unimplemented_Feature",
        0x08 => "Invalid_Table",
        0x09 => "Invalid_Offset",
        0x0A => "Array_Too_Large",
        0x0B => "Missing_Module",
        0x0C => "Missing_Property",
        0x10 => "Invalid_Glyph_Index",
        0x11 => "Invalid_Character_Code",
        0x12 => "Invalid_Glyph_Format",
        0x13 => "Cannot_Render_Glyph",
        0x14 => "Invalid_Outline",
        0x15 => "Invalid_Composite",
        0x16 => "Too_Many_Hints",
        0x17 => "Invalid_Pixel_Size",
        0x18 => "Invalid_SVG_Document",
        0x20 => "Invalid_Handle",
        0x21 => "Invalid_Library_Handle",
        0x22 => "Invalid_Driver_Handle",
        0x23 => "Invalid_Face_Handle",
        0x24 => "Invalid_Size_Handle",
        0x25 => "Invalid_Slot_Handle",
        0x26 => "Invalid_CharMap_Handle",
        0x27 => "Invalid_Cache_Handle",
        0x28 => "Invalid_Stream_Handle",
        0x30 => "Too_Many_Drivers",
        0x31 => "Too_Many_Extensions",
        0x40 => "Out_Of_Memory",
        0x41 => "Unlisted_Object",
        0x51 => "Cannot_Open_Stream",
        0x52 => "Invalid_Stream_Seek",
        0x53 => "Invalid_Stream_Skip",
        0x54 => "Invalid_Stream_Read",
        0x55 => "Invalid_Stream_Operation",
        0x56 => "Invalid_Frame_Operation",
        0x57 => "Nested_Frame_Access",
        0x58 => "Invalid_Frame_Read",
        0x60 => "Raster_Uninitialized",
        0x61 => "Raster_Corrupted",
        0x62 => "Raster_Overflow",
        0x63 => "Raster_Negative_Height",
        0x70 => "Too_Many_Caches",
        0x80 => "Invalid_Opcode",
        0x81 => "Too_Few_Arguments",
        0x82 => "Stack_Overflow",
        0x83 => "Code_Overflow",
        0x84 => "Bad_Argument",
        0x85 => "Divide_By_Zero",
        0x86 => "Invalid_Reference",
        0x87 => "Debug_OpCode",
        0x88 => "ENDF_In_Exec_Stream",
        0x89 => "Nested_DEFS",
        0x8A => "Invalid_CodeRange",
        0x8B => "Execution_Too_Long",
        0x8C => "Too_Many_Function_Defs",
        0x8D => "Too_Many_Instruction_Defs",
        0x8E => "Table_Missing",
        0x8F => "Horiz_Header_Missing",
        0x90 => "Locations_Missing",
        0x91 => "Name_Table_Missing",
        0x92 => "CMap_Table_Missing",
        0x93 => "Hmtx_Table_Missing",
        0x94 => "Post_Table_Missing",
        0x95 => "Invalid_Horiz_Metrics",
        0x96 => "Invalid_CharMap_Format",
        0x97 => "Invalid_PPem",
        0x98 => "Invalid_Vert_Metrics",
        0x99 => "Could_Not_Find_Context",
        0x9A => "Invalid_Post_Table_Format",
        0x9B => "Invalid_Post_Table",
        0x9C => "DEF_In_Glyf_Bytecode",
        0x9D => "Missing_Bitmap",
        0x9E => "Missing_SVG_Hooks",
        0xA0 => "Syntax_Error",
        0xA1 => "Stack_Underflow",
        0xA2 => "Ignore",
        0xA3 => "No_Unicode_Glyph_Name",
        0xA4 => "Glyph_Too_Big",
        0xB0 => "Missing_Startfont_Field",
        0xB1 => "Missing_Font_Field",
        0xB2 => "Missing_Size_Field",
        0xB3 => "Missing_Fontboundingbox_Field",
        0xB4 => "Missing_Chars_Field",
        0xB5 => "Missing_Startchar_Field",
        0xB6 => "Missing_Encoding_Field",
        0xB7 => "Missing_Bbx_Field",
        0xB8 => "Bbx_Too_Big",
        0xB9 => "Corrupted_Font_Header",
        0xBA => "Corrupted_Font_Glyphs",
        _ => string.Create(CultureInfo.InvariantCulture, $"0x{error:X2}"),
    };

    // The font-data families of the remarks: the file, glyph, stream, TrueType and SFNT, CFF and BDF errors.
    private static bool IsFontData(int error) =>
        error is (>= 0x03 and <= 0x04) or (>= 0x08 and <= 0x0A) or (>= 0x10 and <= 0x18) or (>= 0x51 and <= 0x58)
            or (>= 0x80 and <= 0x9E) or (>= 0xA0 and <= 0xA4) or (>= 0xB0 and <= 0xBA);
}
