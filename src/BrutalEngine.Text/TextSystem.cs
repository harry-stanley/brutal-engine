using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Text.Interop;
using BrutalEngine.Text.Unicode;

namespace BrutalEngine.Text;

/// <summary>
/// The text subsystem: one FreeType library, the fonts loaded with it, the line-break data and the memory they use
/// (docs/design/text.md, sections 1, 2, 3 and 6).
/// </summary>
/// <remarks>
/// <para>
/// Each text system has a FreeType library of its own, so several can exist at once, on the same thread or on different
/// ones. They share only the allocator and the logger, when they were created with the same ones. Systems on different
/// threads can share an allocator only if it's thread-safe, which its own docs say
/// (<see cref="INativeAllocator"/> doesn't promise it); every <see cref="Logger"/> is.
/// </para>
/// <para>
/// FreeType is set up without reading the environment: the <c>FREETYPE_PROPERTIES</c> variable has no effect.
/// </para>
/// <para>
/// Ownership: whoever calls <see cref="Create"/> disposes the system, and its fonts before it. Every block of unmanaged
/// memory it uses, FreeType's included, comes from <see cref="TextSystemOptions.Allocator"/> and is freed by
/// <see cref="Dispose"/>; the allocator and the logger belong to the caller and must outlive the system. There is no
/// finalizer: a system that is never disposed keeps its memory.
/// </para>
/// <para>
/// Thread-safety: the system belongs to the thread that created it. Every member, <see cref="Dispose"/> included, checks
/// that thread first in every build and throws <see cref="WrongThreadException"/> naming the member; then every member
/// but <see cref="Dispose"/> throws <see cref="ObjectDisposedException"/> once the system is disposed.
/// </para>
/// <para>
/// Allocation: <see cref="Create"/> and <see cref="LoadFont"/> allocate. The other members allocate no managed bytes, except
/// the exception when one throws and what <see cref="Dispose"/> takes to log a failure or a font that is left.
/// </para>
/// </remarks>
public sealed unsafe class TextSystem : IDisposable
{
    // FT_Err_Cannot_Open_Resource, FT_Err_Invalid_Argument (freetype/fterrdef.h) and FT_ENCODING_UNICODE, the tag 'unic'
    // (freetype/freetype.h).
    private const int CannotOpenResource = 0x01;
    private const int InvalidArgument = 0x06;
    private const uint UnicodeEncoding = 0x756E_6963;

    private readonly ThreadAffinity _owner = ThreadAffinity.CurrentThread();
    private readonly TextSystemOptions _options;
    private readonly LogCategory _log;
    private readonly FreeTypeAllocator _allocator;
    private readonly LineBreakTable _lineBreaks;
    private readonly FtMemoryRec* _memory;
    private readonly nint _library;
    private readonly string _freeTypeVersion;

    // The fonts that aren't disposed, in the order they were loaded.
    private readonly List<Font> _fonts = [];
    private uint _lastFontId;
    private bool _disposed;

    private TextSystem(
        TextSystemOptions options, LogCategory log, FreeTypeAllocator allocator, LineBreakTable lineBreaks, FtMemoryRec* memory, nint library,
        string freeTypeVersion)
    {
        _options = options;
        _log = log;
        _allocator = allocator;
        _lineBreaks = lineBreaks;
        _memory = memory;
        _library = library;
        _freeTypeVersion = freeTypeVersion;
    }

    /// <summary>The options the system was created with.</summary>
    /// <value>The record passed to <see cref="Create"/>.</value>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The system is disposed.</exception>
    public TextSystemOptions Options
    {
        get
        {
            ThrowIfUnusable("TextSystem.Options");
            return _options;
        }
    }

    /// <summary>The version of the FreeType library in use, such as <c>2.14.3</c>.</summary>
    /// <value>Major, minor and patch, as the library reported them when the system was created.</value>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The system is disposed.</exception>
    public string FreeTypeVersion
    {
        get
        {
            ThrowIfUnusable("TextSystem.FreeTypeVersion");
            return _freeTypeVersion;
        }
    }

    /// <summary>Creates a text system, owned by the calling thread.</summary>
    /// <param name="options">The system's settings.</param>
    /// <returns>
    /// The system; or an error, with nothing left allocated:
    /// <see cref="ErrorKind.Unavailable"/> when the FreeType library, one it needs or a function in it is missing (the
    /// message names it); <see cref="ErrorKind.OutOfMemory"/> when the options' allocator fails an allocation, whatever
    /// exception it throws, or the process runs out of managed memory; <see cref="ErrorKind.Native"/> when FreeType
    /// doesn't answer as the version the engine ships does; <see cref="ErrorKind.InvalidData"/> when the line-break data
    /// inside this assembly is missing or damaged, which only a broken build can cause.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="options"/> or its <see cref="TextSystemOptions.Allocator"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Another option is outside its documented range; the message names the option.
    /// </exception>
    /// <exception cref="ObjectDisposedException"><see cref="TextSystemOptions.Logger"/> is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="TextSystemOptions.Logger"/> has no <c>Text</c> category yet and no room for one more.
    /// </exception>
    /// <remarks>
    /// Load-time work: it loads FreeType on first use, reads the line-break data and allocates managed and unmanaged
    /// memory. Exceptions for misuse are thrown before anything is allocated from the allocator. Any thread may call it.
    /// If the allocator refuses a free while a failed creation cleans up, that is logged as an error, and the original
    /// error is still returned.
    /// </remarks>
    public static Result<TextSystem> Create(TextSystemOptions options) =>
        CreateCore(options, ImportBinding.BindDoneLibrary, ImportBinding.BindAll);

    // The tests' seam: the first two delegates stand in for ImportBinding's steps, to fail as a missing or different
    // library would, the last one for LineBreakTable.OpenFile, to hand over a damaged file.
    internal static Result<TextSystem> CreateCore(
        TextSystemOptions options, Func<Result> bindDoneLibrary, Func<nint, Result> bindImports, Func<Stream?>? openLineBreaks = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        LogCategory log = options.Logger?.CreateCategory("Text") ?? default;

        FreeTypeAllocator allocator = new(options.Allocator);
        LineBreakTable? lineBreaks = null;
        FtMemoryRec* memory = null;
        nint library = 0;
        TextSystem? system = null;
        try
        {
            // First, so that whatever fails after FT_New_Library, the library can be closed.
            if (bindDoneLibrary().TryGetError(out EngineError error))
            {
                return error;
            }

            using (Stream? file = (openLineBreaks ?? LineBreakTable.OpenFile)())
            {
                Result<LineBreakTable> loaded = LineBreakTable.Load(allocator, file);
                if (loaded.TryGetError(out error))
                {
                    return error;
                }

                lineBreaks = loaded.Value;
            }

            // Sound: the record stays at its address until Destroy, after the library is gone; FreeType writes the local
            // during the call, and only on success.
            memory = FreeTypeMemory.Create(allocator);
            if (FtCheck.Check(FreeTypeNative.NewLibrary(memory, &library), "FT_New_Library").TryGetError(out error))
            {
                return error;
            }

            // Not FT_Init_FreeType, which reads FREETYPE_PROPERTIES from the environment. This call skips a module it
            // can't allocate and returns nothing, so the allocator is asked instead.
            FreeTypeNative.AddDefaultModules(library);
            if (allocator.RefusedAllocation is not null)
            {
                return new EngineError(
                    ErrorKind.OutOfMemory, "FT_Add_Default_Modules failed: the allocator refused memory for a FreeType module.");
            }

            string version = ReadVersion(library);
            if (bindImports(library).TryGetError(out error))
            {
                return error;
            }

            system = new TextSystem(options, log, allocator, lineBreaks, memory, library, version);
            return system;
        }
        catch (Exception exception) when (exception is OutOfMemoryException || allocator.RefusedAllocation is not null)
        {
            // Before the next catch: whatever the options' allocator throws, it's the memory that is missing.
            return new EngineError(ErrorKind.OutOfMemory, "The text system could not be allocated: " + exception.Message);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return new EngineError(ErrorKind.Unavailable, "FreeType library missing: " + exception.Message);
        }
        finally
        {
            if (system is null)
            {
                lineBreaks?.Dispose();
                int closed = library == 0 ? 0 : FreeTypeNative.DoneLibrary(library);
                if (memory != null)
                {
                    FreeTypeMemory.Destroy(memory);
                }

                LogFailures(closed, allocator, log);
            }
        }
    }

    /// <summary>Loads a TrueType or OpenType font from the bytes of its file.</summary>
    /// <param name="data">The whole file. It is copied: the caller can change or free it after the call.</param>
    /// <param name="options">Which face to load, and the font's name.</param>
    /// <returns>
    /// The font; or an error that names the font, by <see cref="FontOptions.Name"/> or the face's index, with nothing left
    /// allocated:
    /// <list type="bullet">
    /// <item>
    /// <see cref="ErrorKind.InvalidData"/> when there are no bytes or more than
    /// <see cref="TextSystemOptions.MaxFontBytes"/>, the file is damaged, it has no face of that index, or the face has no
    /// glyphs or nothing to draw them from;
    /// </item>
    /// <item>
    /// <see cref="ErrorKind.Unsupported"/> when the file doesn't start as a TrueType font, an OpenType CFF font or a
    /// collection (WOFF, WOFF2, bare CFF and Mac resource files don't) or, as many damaged ones, has no format that FreeType
    /// knows, the face has no Unicode character map, or its glyphs are colour bitmaps only;
    /// </item>
    /// <item>
    /// <see cref="ErrorKind.OutOfMemory"/> when there isn't enough memory, or FreeType asks for a block of more than 16 MiB
    /// plus 16 times the file, as a file made for that can cause;
    /// </item>
    /// <item><see cref="ErrorKind.Native"/> when FreeType fails in a way that no font should cause.</item>
    /// </list>
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The system is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="FontOptions.FaceIndex"/> is outside its range.</exception>
    /// <exception cref="ArgumentException"><see cref="FontOptions.Name"/> is empty or too long.</exception>
    /// <exception cref="InvalidOperationException">The system has already loaded 4,294,967,295 fonts.</exception>
    /// <remarks>
    /// <para>
    /// Load-time work: it allocates managed and unmanaged memory, more than a copy of the file. What the allocator throws,
    /// other than an <see cref="OutOfMemoryException"/>, is thrown again once everything is released.
    /// </para>
    /// <para>
    /// A damaged font can load: FreeType opens one that lacks only tables it can do without, such as the names. Damage in a
    /// single glyph isn't looked for.
    /// </para>
    /// </remarks>
    public Result<Font> LoadFont(ReadOnlySpan<byte> data, in FontOptions options)
    {
        ThrowIfUnusable("TextSystem.LoadFont");
        options.Validate();
        if (_lastFontId == uint.MaxValue)
        {
            throw new InvalidOperationException("The text system has already loaded 4,294,967,295 fonts, so there is no id left for another.");
        }

        if (data.IsEmpty || data.Length > _options.MaxFontBytes)
        {
            return Refused(options, new EngineError(ErrorKind.InvalidData, string.Create(
                CultureInfo.InvariantCulture,
                $"it has {data.Length} bytes, expected 1 to {_options.MaxFontBytes} (TextSystemOptions.MaxFontBytes)")));
        }

        // FreeType reads more formats, and fonts inside other files: it would unpack a WOFF file to any size and call it
        // TrueType, and its code for BDF crashes when an allocation is refused. So it gets no such file.
        if (!IsFontFile(data))
        {
            return Refused(options, new EngineError(ErrorKind.Unsupported, data.StartsWith("wOFF"u8) || data.StartsWith("wOF2"u8)
                ? "it is a WOFF file, expected TrueType or OpenType CFF"
                : "it doesn't start as a TrueType font, an OpenType CFF font or a collection does"));
        }

        byte* file = null;
        FtFaceRec* face = null;
        bool isLoaded = false;
        _allocator.ForgetRefusedAllocation();
        _allocator.LargestBlock = (16 * 1024 * 1024) + (16 * (nuint)data.Length);
        try
        {
            // Sound: the block is new and holds data.Length bytes, and FreeType reads no more than that. It reads them until
            // the face is closed, and Close frees them after that.
            file = (byte*)_allocator.Allocate((nuint)data.Length, FreeTypeMemory.Alignment);
            data.CopyTo(new Span<byte>(file, data.Length));
            if (OpenFace(file, data.Length, options, out face).TryGetError(out EngineError error) || CheckFace(face).TryGetError(out error))
            {
                return Refused(options, error);
            }

            Font font = new(this, new FontId(_lastFontId + 1), face, file, options);
            _fonts.Add(font);
            _lastFontId++;
            isLoaded = true;
            return font;
        }
        catch (OutOfMemoryException exception)
        {
            return Refused(options, new EngineError(ErrorKind.OutOfMemory, "there isn't enough memory: " + exception.Message));
        }
        finally
        {
            if (!isLoaded && face != null)
            {
                Close(face, file, Called(options));
            }
            else if (!isLoaded && file != null)
            {
                _allocator.TryFree(file);
            }

            _allocator.LargestBlock = nuint.MaxValue;
        }
    }

    private static bool IsFontFile(ReadOnlySpan<byte> data) =>
        data.StartsWith((ReadOnlySpan<byte>)[0, 1, 0, 0]) || data.StartsWith("true"u8) || data.StartsWith("OTTO"u8) || data.StartsWith("ttcf"u8);

    private static string Called(in FontOptions options) => options.Name ?? FontNames.Default(string.Empty, string.Empty, options.FaceIndex);

    private static EngineError Refused(in FontOptions options, in EngineError error) =>
        new(error.Kind, $"The font {FontNames.Quote(Called(options))} was not loaded: {error.Message}", error.NativeCode);

    // A face it sets is the caller's to close, also after a failure or an exception.
    private Result OpenFace(byte* file, int length, in FontOptions options, out FtFaceRec* face)
    {
        int status = NewFace(file, length, options.FaceIndex, out face);
        if (status == InvalidArgument && options.FaceIndex > 0)
        {
            // FreeType's answer to an index past the end. The first face says how many there are, unless it can't be opened
            // either: then it's the file that is wrong, not the index.
            int firstStatus = NewFace(file, length, 0, out face);
            status = firstStatus == 0 ? status : firstStatus;
            if (firstStatus == 0 && options.FaceIndex >= face->NumFaces.Value)
            {
                return new EngineError(ErrorKind.InvalidData, string.Create(
                    CultureInfo.InvariantCulture,
                    $"there is no face {options.FaceIndex}, the file's number of faces is {face->NumFaces.Value}"));
            }
        }

        // The arguments are right, so these two are about the file too: FreeType gives them for a damaged CFF table and for a
        // damaged file that it takes for a Mac resource file.
        Result opened = FtCheck.Check(status, "FT_New_Memory_Face");
        return status is InvalidArgument or CannotOpenResource
            ? new EngineError(ErrorKind.InvalidData, opened.Error.Message, status)
            : opened;
    }

    private int NewFace(byte* file, int length, int index, out FtFaceRec* face)
    {
        // Sound: the file has length bytes and outlives the face (Close), and FreeType writes the local during the call.
        FtFaceRec* opened = null;
        int status = FreeTypeNative.NewMemoryFace(_library, file, new CLong(length), new CLong(index), &opened);
        face = status == 0 ? opened : null;
        _allocator.ThrowIfAllocationRefused();
        return status;
    }

    private Result CheckFace(FtFaceRec* face)
    {
        // Sound: the face is live, and FreeType's name for the format is a zero-terminated constant, or null, which gives an
        // empty span.
        Result unicodeMap = FtCheck.Check(FreeTypeNative.SelectCharmap(face, UnicodeEncoding), "FT_Select_Charmap");
        _allocator.ThrowIfAllocationRefused();
        ReadOnlySpan<byte> format = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(FreeTypeNative.GetFontFormat(face));
        return FaceCheck.Check(format, face->FaceFlags.Value, unicodeMap, face->NumGlyphs.Value);
    }

    /// <summary>
    /// Disposes the fonts that are left, closes the FreeType library and frees the system's memory. Later calls do nothing;
    /// every other member then throws.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The fonts go first, the one loaded last before the others, with a warning in the log for each: whoever loaded a font
    /// disposes it.
    /// </para>
    /// <para>
    /// Logs an error, and still releases the rest, if FreeType fails to close or if the allocator refuses a free; of
    /// several refused frees, it logs the first. Doesn't throw for either, and doesn't dispose the options' allocator or
    /// logger. A logger lets a sink's <see cref="OutOfMemoryException"/> through: the first one is thrown again once
    /// everything is released.
    /// </para>
    /// </remarks>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the creating thread, even when the system is already disposed.
    /// </exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("TextSystem.Dispose");
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ExceptionDispatchInfo? thrown = null;
        while (_fonts.Count > 0)
        {
            // Off the list first: a log sink could dispose another of the fonts.
            Font font = _fonts[^1];
            string name = font.Name;
            uint id = font.Id.Value;
            _fonts.RemoveAt(_fonts.Count - 1);
            try
            {
                font.Release();
                _log.Warning($"The font {FontNames.Quote(name)} (id {id}) was still loaded when its text system was disposed. Dispose it first.");
            }
            catch (Exception exception)
            {
                thrown ??= ExceptionDispatchInfo.Capture(exception);
            }
        }

        _lineBreaks.Dispose();
        int closed = FreeTypeNative.DoneLibrary(_library);
        FreeTypeMemory.Destroy(_memory);
        try
        {
            LogFailures(closed, _allocator, _log);
        }
        catch (Exception exception)
        {
            thrown ??= ExceptionDispatchInfo.Capture(exception);
        }

        thrown?.Throw();
    }

    /// <summary>Checks the thread for a font, which belongs to the system's.</summary>
    internal void ThrowIfWrongThread(string apiName) => _owner.ThrowIfNotCurrentThread(apiName);

    /// <summary>Takes a font that is being disposed off the list of those that are left.</summary>
    internal void Forget(Font font)
    {
        // Not List.Remove, whose comparer allocates at its first use. A font that isn't disposed is on the list.
        int index = _fonts.Count - 1;
        while (!ReferenceEquals(_fonts[index], font))
        {
            index--;
        }

        _fonts.RemoveAt(index);
    }

    /// <summary>Closes a face, frees the file it reads from, and only then logs, so no sink can keep the memory.</summary>
    /// <param name="face">The face; nothing uses it any more.</param>
    /// <param name="file">The copy of its file.</param>
    /// <param name="name">The font's name, for the log.</param>
    internal void Close(FtFaceRec* face, byte* file, string name)
    {
        // Sound: FreeType reads the file until FT_Done_Face has returned, so the free comes after it.
        int closed = FreeTypeNative.DoneFace(face);
        _allocator.TryFree(file);
        if (FtCheck.Check(closed, "FT_Done_Face").TryGetError(out EngineError error))
        {
            _log.Error($"The font {FontNames.Quote(name)} was not closed: {error.Message}");
        }
    }

    private static string ReadVersion(nint library)
    {
        // Sound: the library is live, and FreeType writes the three locals during the call.
        int major, minor, patch;
        FreeTypeNative.LibraryVersion(library, &major, &minor, &patch);
        return string.Create(CultureInfo.InvariantCulture, $"{major}.{minor}.{patch}");
    }

    // Called last, once the memory record is freed too: that free can be the one that was refused, and what a log sink
    // throws then keeps nothing.
    private static void LogFailures(int closed, FreeTypeAllocator allocator, LogCategory log)
    {
        if (FtCheck.Check(closed, "FT_Done_Library").TryGetError(out EngineError error))
        {
            log.Error($"The FreeType library was not closed: {error.Message}");
        }

        if (allocator.FreeFailure is { } failure)
        {
            log.Error($"The text system's allocator refused to free memory: {failure.Message}");
        }
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    /// <summary>
    /// The options' allocator as the line-break table, the fonts' files, the memory record and FreeType's callbacks reach
    /// it: passes every call on, unless it is for too large a block, and remembers the failures that
    /// <see cref="LineBreakTable"/>, <see cref="FreeTypeMemory"/> and FreeType don't report.
    /// </summary>
    private sealed class FreeTypeAllocator(INativeAllocator inner) : INativeAllocator
    {
        /// <summary>
        /// What the first refused allocation threw since the creation or <see cref="ForgetRefusedAllocation"/>; null when none
        /// was refused.
        /// </summary>
        public Exception? RefusedAllocation { get; private set; }

        /// <summary>
        /// The size of the largest block that isn't refused. It is limited while a font is loaded, far above what its tables
        /// need, because a file can hold a packed font, which FreeType would unpack to any size.
        /// </summary>
        public nuint LargestBlock { get; set; } = nuint.MaxValue;

        /// <summary>What the first refused free threw; null when none was refused.</summary>
        public Exception? FreeFailure { get; private set; }

        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
        {
            try
            {
                if (byteCount > LargestBlock)
                {
                    throw new InsufficientMemoryException(string.Create(
                        CultureInfo.InvariantCulture,
                        $"FreeType asked for {byteCount} bytes at once, and gets at most {LargestBlock} for this file."));
                }

                return inner.Allocate(byteCount, alignment, callerFile, callerLine);
            }
            catch (Exception exception)
            {
                RefusedAllocation ??= exception;
                throw;
            }
        }

        public void Free(void* memory)
        {
            try
            {
                inner.Free(memory);
            }
            catch (Exception exception)
            {
                FreeFailure ??= exception;
                throw;
            }
        }

        /// <summary>Frees a block; a refusal is only remembered.</summary>
        public void TryFree(void* memory)
        {
            try
            {
                Free(memory);
            }
            catch (Exception)
            {
                // Free remembered it.
            }
        }

        public void ForgetRefusedAllocation() => RefusedAllocation = null;

        /// <summary>
        /// Throws what a refused allocation threw. FreeType's callbacks can't, and FreeType doesn't always report one: it
        /// opens a face without its names, for example.
        /// </summary>
        public void ThrowIfAllocationRefused()
        {
            if (RefusedAllocation is { } exception)
            {
                ExceptionDispatchInfo.Throw(exception);
            }
        }
    }
}
