using System;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Text.Interop;
using BrutalEngine.Text.Unicode;

namespace BrutalEngine.Text;

/// <summary>
/// The text subsystem: one FreeType library, the line-break data and the memory they use (docs/design/text.md, sections 1,
/// 2 and 6).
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
/// Ownership: whoever calls <see cref="Create"/> disposes the system. Every block of unmanaged memory it uses, FreeType's
/// included, comes from <see cref="TextSystemOptions.Allocator"/> and is freed by <see cref="Dispose"/>; the allocator
/// and the logger belong to the caller and must outlive the system. There is no finalizer: a system that is never
/// disposed keeps its memory.
/// </para>
/// <para>
/// Thread-safety: the system belongs to the thread that created it. Every member, <see cref="Dispose"/> included, checks
/// that thread first in every build and throws <see cref="WrongThreadException"/> naming the member; then every member
/// but <see cref="Dispose"/> throws <see cref="ObjectDisposedException"/> once the system is disposed.
/// </para>
/// <para>
/// Allocation: <see cref="Create"/> allocates. The other members allocate no managed bytes, except the exception when one
/// throws and what logging a failed <see cref="Dispose"/> takes.
/// </para>
/// </remarks>
public sealed unsafe class TextSystem : IDisposable
{
    private readonly ThreadAffinity _owner = ThreadAffinity.CurrentThread();
    private readonly TextSystemOptions _options;
    private readonly LogCategory _log;
    private readonly FreeTypeAllocator _allocator;
    private readonly LineBreakTable _lineBreaks;
    private readonly FtMemoryRec* _memory;
    private readonly nint _library;
    private readonly string _freeTypeVersion;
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
            if (allocator.AllocationFailed)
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
        catch (Exception exception) when (exception is OutOfMemoryException || allocator.AllocationFailed)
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
                if (library != 0)
                {
                    CloseLibrary(library, log);
                }

                if (memory != null)
                {
                    FreeTypeMemory.Destroy(memory);
                }

                LogRefusedFree(allocator, log);
            }
        }
    }

    /// <summary>
    /// Closes the FreeType library and frees the system's memory. Later calls do nothing; every other member then throws.
    /// </summary>
    /// <remarks>
    /// Logs an error, and still releases the rest, if FreeType fails to close or if the allocator refuses a free; of
    /// several refused frees, it logs the first. Doesn't throw for either, and doesn't dispose the options' allocator or
    /// logger.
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
        _lineBreaks.Dispose();
        CloseLibrary(_library, _log);
        FreeTypeMemory.Destroy(_memory);
        LogRefusedFree(_allocator, _log);
    }

    private static string ReadVersion(nint library)
    {
        // Sound: the library is live, and FreeType writes the three locals during the call.
        int major, minor, patch;
        FreeTypeNative.LibraryVersion(library, &major, &minor, &patch);
        return string.Create(CultureInfo.InvariantCulture, $"{major}.{minor}.{patch}");
    }

    private static void CloseLibrary(nint library, LogCategory log)
    {
        if (FtCheck.Check(FreeTypeNative.DoneLibrary(library), "FT_Done_Library").TryGetError(out EngineError error))
        {
            log.Error($"The FreeType library was not closed: {error.Message}");
        }
    }

    // Called last, once the memory record is freed too: that free can be the one that was refused.
    private static void LogRefusedFree(FreeTypeAllocator allocator, LogCategory log)
    {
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
    /// The options' allocator as the line-break table, the memory record and FreeType's callbacks reach it: passes every
    /// call on, and remembers the failures that <see cref="LineBreakTable"/>, <see cref="FreeTypeMemory"/> and FreeType
    /// don't report.
    /// </summary>
    private sealed class FreeTypeAllocator(INativeAllocator inner) : INativeAllocator
    {
        /// <summary>Whether an allocation ever failed.</summary>
        public bool AllocationFailed { get; private set; }

        /// <summary>What the first refused free threw; null when none was refused.</summary>
        public Exception? FreeFailure { get; private set; }

        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
        {
            try
            {
                return inner.Allocate(byteCount, alignment, callerFile, callerLine);
            }
            catch
            {
                AllocationFailed = true;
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
    }
}
