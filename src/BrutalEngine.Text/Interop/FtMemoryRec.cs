using System.Runtime.InteropServices;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// FreeType's <c>struct FT_MemoryRec_</c> (<c>freetype/ftsystem.h:169-175</c>), mirrored whole: the memory manager
/// handed to <c>FT_New_Library</c>, whose callbacks FreeType calls for every allocation.
/// </summary>
/// <remarks>
/// <para>
/// Four pointers, so its layout is the same on linux-x64 and win-x64: 32 bytes (docs/design/text.md section 2,
/// "Per-OS struct layouts: <c>CLong</c>", which tables every offset and size). The callbacks are
/// <c>FT_Alloc_Func</c>, <c>FT_Free_Func</c> and <c>FT_Realloc_Func</c> (<c>freetype/ftsystem.h:87-88</c>,
/// <c>:108-109</c>, <c>:141-144</c>); their size arguments are C <c>long</c>, hence <see cref="CLong"/>, and FreeType
/// calls them with the C calling convention.
/// </para>
/// <para>
/// FreeType keeps the pointer it is given, so the record lives in native memory, unmoved, until <c>FT_Done_Library</c>
/// has returned (docs/design/text.md section 2, "Memory: FreeType through <c>INativeAllocator</c>"). Used on the
/// thread that owns its library.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FtMemoryRec
{
    /// <summary><c>user</c>: the client's data, passed back to each callback through the record.</summary>
    public nint User;

    /// <summary><c>alloc</c>: allocates <c>size</c> bytes; returns null on failure.</summary>
    public delegate* unmanaged[Cdecl]<FtMemoryRec*, CLong, void*> Alloc;

    /// <summary><c>free</c>: frees a block <see cref="Alloc"/> or <see cref="Realloc"/> returned.</summary>
    public delegate* unmanaged[Cdecl]<FtMemoryRec*, void*, void> Free;

    /// <summary>
    /// <c>realloc</c>: resizes a block from <c>cur_size</c> to <c>new_size</c> bytes; returns null on failure and leaves
    /// the old block valid.
    /// </summary>
    public delegate* unmanaged[Cdecl]<FtMemoryRec*, CLong, CLong, void*, void*> Realloc;
}
