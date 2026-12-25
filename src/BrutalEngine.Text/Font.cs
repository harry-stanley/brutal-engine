using System;
using BrutalEngine.Core;
using BrutalEngine.Text.Interop;

namespace BrutalEngine.Text;

/// <summary>
/// One face of a TrueType or OpenType font, loaded by <see cref="TextSystem.LoadFont"/> (docs/design/text.md, sections 1
/// and 3).
/// </summary>
/// <remarks>
/// <para>
/// Ownership: whoever loaded the font disposes it, before its text system. The system disposes the fonts that are left
/// when it's disposed itself, with a warning for each. A font keeps its own copy of the file in memory from
/// <see cref="TextSystemOptions.Allocator"/>. There is no finalizer: a font keeps its memory until it or its system is
/// disposed.
/// </para>
/// <para>
/// Thread-safety: the font belongs to its system's thread. Every member checks that thread first and throws
/// <see cref="WrongThreadException"/> naming the member. Once the font or its system is disposed, every member but
/// <see cref="IsDisposed"/> and <see cref="Dispose"/> throws <see cref="ObjectDisposedException"/>.
/// </para>
/// <para>Allocation: no member allocates, except the exception when one throws and what logging takes.</para>
/// </remarks>
public sealed unsafe class Font : IDisposable
{
    private readonly TextSystem _system;
    private readonly FontId _id;
    private readonly string _familyName;
    private readonly string _styleName;
    private readonly string _name;
    private readonly long _flags;
    private readonly int _unitsPerEm;
    private readonly int _glyphCount;
    private FtFaceRec* _face;
    private byte* _file;
    private bool _disposed;

    /// <summary>Takes over a face and the file it reads from, both live, and copies the face's values.</summary>
    /// <remarks>Allocates the names. If that fails, the face and the file are still the caller's.</remarks>
    internal Font(TextSystem system, FontId id, FtFaceRec* face, byte* file, in FontOptions options)
    {
        // Sound: the caller's face is live, so its fields and names are, and everything read here is copied.
        _system = system;
        _id = id;
        _familyName = FontNames.Read(face->FamilyName);
        _styleName = FontNames.Read(face->StyleName);
        _name = options.Name ?? FontNames.Default(_familyName, _styleName, options.FaceIndex);
        _flags = face->FaceFlags.Value;
        _unitsPerEm = (_flags & FaceCheck.Scalable) != 0 ? face->UnitsPerEm : 0;
        _glyphCount = (int)face->NumGlyphs.Value;
        _face = face;
        _file = file;
    }

    /// <summary>The font's id in its system.</summary>
    /// <value>Counts from 1; no other font of the system ever has the same one.</value>
    /// <exception cref="WrongThreadException">Called from a thread other than the system's.</exception>
    /// <exception cref="ObjectDisposedException">The font or its system is disposed.</exception>
    public FontId Id => Usable("Font.Id")._id;

    /// <summary>The family name in the file, such as <c>Noto Sans</c>.</summary>
    /// <value>
    /// At most 256 characters, and empty when the file has none. FreeType gives <c>?</c> for most of what isn't printable
    /// ASCII, but control characters can be left in it.
    /// </value>
    /// <exception cref="WrongThreadException">Called from a thread other than the system's.</exception>
    /// <exception cref="ObjectDisposedException">The font or its system is disposed.</exception>
    public string FamilyName => Usable("Font.FamilyName")._familyName;

    /// <summary>The style name in the file, such as <c>Bold Italic</c>.</summary>
    /// <value>As <see cref="FamilyName"/>.</value>
    /// <exception cref="WrongThreadException">Called from a thread other than the system's.</exception>
    /// <exception cref="ObjectDisposedException">The font or its system is disposed.</exception>
    public string StyleName => Usable("Font.StyleName")._styleName;

    /// <summary>What the font is called in messages and in the log, where it's shown escaped and cut.</summary>
    /// <value>
    /// <see cref="FontOptions.Name"/>; without one, <see cref="FamilyName"/> and <see cref="StyleName"/> with a space
    /// between them, or the one that isn't empty; without either, <c>face</c> and the face's index, such as <c>face 0</c>.
    /// </value>
    /// <exception cref="WrongThreadException">Called from a thread other than the system's.</exception>
    /// <exception cref="ObjectDisposedException">The font or its system is disposed.</exception>
    public string Name => Usable("Font.Name")._name;

    /// <summary>Whether the font has outlines, which can be drawn at any size.</summary>
    /// <value><see langword="false"/> for a font of bitmaps only, which has a few fixed sizes.</value>
    /// <exception cref="WrongThreadException">Called from a thread other than the system's.</exception>
    /// <exception cref="ObjectDisposedException">The font or its system is disposed.</exception>
    public bool IsScalable => (Usable("Font.IsScalable")._flags & FaceCheck.Scalable) != 0;

    /// <summary>Whether the font has kerning that FreeType reads: pairs of glyphs that stand closer or farther apart.</summary>
    /// <value><see langword="false"/> also for a font that has its kerning in a table FreeType doesn't read.</value>
    /// <exception cref="WrongThreadException">Called from a thread other than the system's.</exception>
    /// <exception cref="ObjectDisposedException">The font or its system is disposed.</exception>
    public bool HasKerning => (Usable("Font.HasKerning")._flags & FaceCheck.Kerning) != 0;

    /// <summary>The size of the square that the font's outlines are designed on, in font units.</summary>
    /// <value>Often 1,000 or 2,048; 0 for a font of bitmaps only.</value>
    /// <exception cref="WrongThreadException">Called from a thread other than the system's.</exception>
    /// <exception cref="ObjectDisposedException">The font or its system is disposed.</exception>
    public int UnitsPerEm => Usable("Font.UnitsPerEm")._unitsPerEm;

    /// <summary>The number of glyphs in the face, the one for missing characters included.</summary>
    /// <value>From 1 to 65,536.</value>
    /// <exception cref="WrongThreadException">Called from a thread other than the system's.</exception>
    /// <exception cref="ObjectDisposedException">The font or its system is disposed.</exception>
    public int GlyphCount => Usable("Font.GlyphCount")._glyphCount;

    /// <summary>Whether the font was disposed, by <see cref="Dispose"/> or with its system.</summary>
    /// <value><see langword="true"/> from then on.</value>
    /// <exception cref="WrongThreadException">Called from a thread other than the system's.</exception>
    public bool IsDisposed
    {
        get
        {
            _system.ThrowIfWrongThread("Font.IsDisposed");
            return _disposed;
        }
    }

    /// <summary>Closes the font and frees its memory. Later calls do nothing, also after the system's end.</summary>
    /// <remarks>
    /// If FreeType fails to close the font, that is logged as an error once the copy of the file is freed. If the allocator
    /// refuses to free the copy, the system logs that at its own end, with the other refused frees.
    /// </remarks>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the system's, even when the font is already disposed.
    /// </exception>
    public void Dispose()
    {
        _system.ThrowIfWrongThread("Font.Dispose");
        if (!_disposed)
        {
            _system.Forget(this);
            Release();
        }
    }

    /// <summary>Closes the face, then frees the file. The system calls it once, when no list holds the font any more.</summary>
    internal void Release()
    {
        _disposed = true;
        FtFaceRec* face = _face;
        byte* file = _file;
        _face = null;
        _file = null;
        _system.Close(face, file, _name);
    }

    private Font Usable(string member)
    {
        _system.ThrowIfWrongThread(member);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return this;
    }
}
