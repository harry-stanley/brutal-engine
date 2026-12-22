using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Text.Interop;
using Xunit;

namespace BrutalEngine.Text.Tests.Fonts;

/// <summary>
/// One font file opened with FreeType in a library of its own, for the tests that prove <see cref="TestFontBuilder"/>'s
/// fonts. It calls the imports directly, so those tests need nothing of Text but <see cref="FreeTypeNative"/>.
/// </summary>
/// <remarks>Used by one test on one thread, as FreeType requires of a library and its faces.</remarks>
internal sealed unsafe class FreeTypeTestFace : IDisposable
{
    private FtMemoryRec* _memory;
    private nint _library;
    private byte* _file;
    private FtFaceRec* _face;

    /// <summary>Opens face <paramref name="faceIndex"/> of <paramref name="file"/> with <c>FT_New_Memory_Face</c>.</summary>
    /// <remarks>A font FreeType refuses doesn't throw: see <see cref="Status"/>.</remarks>
    public FreeTypeTestFace(byte[] file, int faceIndex = 0)
    {
        try
        {
            // Sound: FreeType keeps the record's address and calls its callbacks until FT_Done_Library returned; the
            // record is native memory that Dispose frees after that, and static [UnmanagedCallersOnly] methods have
            // fixed entry points.
            _memory = (FtMemoryRec*)NativeMemory.AllocZeroed((nuint)sizeof(FtMemoryRec));
            _memory->Alloc = &Allocate;
            _memory->Free = &Free;
            _memory->Realloc = &Reallocate;
            nint library;
            Assert.Equal(0, FreeTypeNative.NewLibrary(_memory, &library));
            _library = library;
            FreeTypeNative.AddDefaultModules(library);

            // Sound: FT_New_Memory_Face reads the buffer until FT_Done_Face instead of copying it, so the bytes live in
            // native memory that Dispose frees after that call.
            _file = (byte*)NativeMemory.Alloc((nuint)file.Length);
            file.CopyTo(new Span<byte>(_file, file.Length));
            FtFaceRec* face = null;
            Status = FreeTypeNative.NewMemoryFace(library, _file, new CLong(file.Length), new CLong(faceIndex), &face);
            _face = Status == 0 ? face : null;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Gets the status <c>FT_New_Memory_Face</c> returned; 0 is success.</summary>
    public int Status { get; }

    /// <summary>Gets the face, valid until <see cref="Dispose"/>.</summary>
    /// <remarks>The test fails here when FreeType refused the font, so no caller reads through a null face.</remarks>
    public FtFaceRec* Face
    {
        get
        {
            Assert.Equal(0, Status);
            return _face;
        }
    }

    /// <summary>Returns the glyph the active character map gives <paramref name="character"/>; 0 for none.</summary>
    public int GetCharIndex(char character) => (int)FreeTypeNative.GetCharIndex(Face, new CULong(character));

    public void Dispose()
    {
        int faceStatus = _face is null ? 0 : FreeTypeNative.DoneFace(_face);
        int libraryStatus = _library == 0 ? 0 : FreeTypeNative.DoneLibrary(_library);
        NativeMemory.Free(_file);
        NativeMemory.Free(_memory);
        _face = null;
        _library = 0;
        _file = null;
        _memory = null;
        Assert.Equal(0, faceStatus);
        Assert.Equal(0, libraryStatus);
    }

    // The callbacks never let an exception reach FreeType, which would end the process: a failed allocation is null.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void* Allocate(FtMemoryRec* memory, CLong size) => Resize(null, size);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Free(FtMemoryRec* memory, void* block) => NativeMemory.Free(block);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void* Reallocate(FtMemoryRec* memory, CLong currentSize, CLong newSize, void* block) => Resize(block, newSize);

    // C's realloc is FreeType's contract: it copies the smaller of the two sizes, allocates for a null block, and leaves
    // the old block valid when it fails.
    private static void* Resize(void* block, CLong size)
    {
        try
        {
            return size.Value <= 0 ? null : NativeMemory.Realloc(block, (nuint)size.Value);
        }
        catch (OutOfMemoryException)
        {
            return null;
        }
    }
}
