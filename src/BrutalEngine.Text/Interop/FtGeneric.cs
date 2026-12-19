using System.Runtime.InteropServices;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// FreeType's <c>FT_Generic</c> (<c>freetype/fttypes.h:468-473</c>), mirrored whole: client data with a finalizer
/// that FreeType calls when it destroys the owning object.
/// </summary>
/// <remarks>
/// <para>
/// Two pointers, so its layout is the same on linux-x64 and win-x64: 16 bytes (docs/design/text.md section 2,
/// "Per-OS struct layouts: <c>CLong</c>", which tables every offset and size). <see cref="Finalizer"/> is the
/// <c>FT_Generic_Finalizer</c> function pointer (<c>freetype/fttypes.h:436</c>), declared as <see cref="nint"/> because
/// nothing in Text calls it.
/// </para>
/// <para>
/// Embedded in <c>FT_FaceRec</c>, <c>FT_GlyphSlotRec</c> and <c>FT_SizeRec</c>; mirrored so those structs keep
/// FreeType's layout. A plain value: no ownership, and safe on any thread.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FtGeneric
{
    /// <summary><c>data</c>: the client's data.</summary>
    public void* Data;

    /// <summary><c>finalizer</c>: the <c>FT_Generic_Finalizer</c> FreeType calls with the owning object.</summary>
    public nint Finalizer;
}
