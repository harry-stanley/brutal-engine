using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Text.Interop;
using BrutalEngine.Text.Tests.Unicode;
using BrutalEngine.Text.Unicode;
using Xunit;

namespace BrutalEngine.Text.Tests;

/// <summary>
/// The text system's life on the real FreeType library: creation, its failures, the owner thread and disposal
/// (docs/design/text.md, sections 1, 2 and 12).
/// </summary>
public sealed partial class TextSystemTests
{
    private const string PinnedVersion = "2.14.3";
    private const string DisposeMember = "TextSystem.Dispose";

    // The first two blocks that Create allocates: the line-break table's and FreeType's memory record.
    private const int TableBlock = 0;
    private const int RecordBlock = 1;
    private const int TableSize = 36_224;

    // Creation calls these itself; ImportBinding binds the rest.
    private static readonly string[] _calledByCreate = ["FT_Add_Default_Modules", "FT_Library_Version", "FT_New_Library"];

    // What each binding call returns on the pinned build, from the design note's probe (section 2, "NativeAOT and
    // trimming"). The void and pointer functions report 0 for the documented effect.
    private static readonly string[] _probedStatuses =
    [
        "FT_Bitmap_Convert 0x06",
        "FT_Bitmap_Done 0x00",
        "FT_Bitmap_Init 0x00",
        "FT_Done_Face 0x23",
        "FT_Get_Char_Index 0x00",
        "FT_Get_Font_Format 0x00",
        "FT_Get_Kerning 0x23",
        "FT_Load_Glyph 0x23",
        "FT_New_Memory_Face 0x06",
        "FT_Property_Set 0x0B",
        "FT_Render_Glyph 0x06",
        "FT_Select_Charmap 0x23",
        "FT_Select_Size 0x23",
        "FT_Set_Pixel_Sizes 0x23",
    ];

    /// <summary>Every member that checks the owner thread and disposal, by the name its exception gives.</summary>
    public static TheoryData<string> Members => ["TextSystem.Options", "TextSystem.FreeTypeVersion", "TextSystem.LoadFont", DisposeMember];

    /// <summary>
    /// Each allocation a successful Create makes, counted from 1, with each exception it fails with: the one
    /// <see cref="INativeAllocator"/> documents, and another. The first two, whose exceptions reach Create itself, also
    /// fail with the two that mean a missing library when FreeType's imports throw them.
    /// </summary>
    public static TheoryData<int, Type> AllocationsOfCreate()
    {
        TrackingAllocator allocator = NewAllocator();
        Create(allocator).Dispose();
        TheoryData<int, Type> rows = [];
        for (int call = 1; call <= allocator.TotalAllocationCount; call++)
        {
            rows.Add(call, typeof(InsufficientMemoryException));
            rows.Add(call, typeof(InvalidOperationException));
        }

        foreach (int call in (int[])[TableBlock + 1, RecordBlock + 1])
        {
            rows.Add(call, typeof(DllNotFoundException));
            rows.Add(call, typeof(EntryPointNotFoundException));
        }

        return rows;
    }

    [Fact]
    public void Create_Succeeds_ReportsVersion()
    {
        TrackingAllocator allocator = NewAllocator();
        TextSystemOptions options = new() { Allocator = allocator };

        using TextSystem system = TextSystem.Create(options).Value;

        Assert.Equal(PinnedVersion, system.FreeTypeVersion);
        Assert.Same(options, system.Options);
    }

    [Fact]
    public void Create_AllFreeTypeMemoryTracked_DisposeFreesAll()
    {
        TrackingAllocator allocator = NewAllocator();

        using TextSystem system = Create(allocator);

        // The line-break table, then what FreeType uses: the memory record, the library, and at least one block for each
        // of its many modules.
        NativeAllocationInfo[] blocks = allocator.GetLiveAllocations();
        Assert.Equal((nuint)TableSize, Assert.Single(blocks, block => block.Alignment != 16).ByteCount);
        Assert.True(blocks.Length - 1 > 10, allocator.CreateLeakReport());
        system.Dispose();
        allocator.ThrowIfLeaks();
    }

    [Fact]
    public void Create_Twice_EachSystemHasItsOwnLibraryAndMemory()
    {
        TrackingAllocator first = NewAllocator();
        TrackingAllocator second = NewAllocator();
        using TextSystem disposed = Create(first);
        using TextSystem kept = Create(second);
        long keptBytes = second.LiveBytes;

        disposed.Dispose();

        first.ThrowIfLeaks();
        Assert.Equal(keptBytes, second.LiveBytes);
        Assert.Equal(PinnedVersion, kept.FreeTypeVersion);
        Assert.True(ImportBinding.BindAll(LibraryOf(kept)).IsSuccess);
        kept.Dispose();
        second.ThrowIfLeaks();
    }

    [Fact]
    public void Create_OnSeveralThreadsAtOnce_EachSystemWorks()
    {
        const int ThreadCount = 4;
        var failures = new Exception?[ThreadCount];
        using Barrier start = new(ThreadCount);
        Thread[] threads = [.. Enumerable.Range(0, ThreadCount).Select(i => new Thread(() => failures[i] = Record.Exception(Run)))];

        Array.ForEach(threads, thread => thread.Start());
        Assert.All(threads, thread => Assert.True(thread.Join(TimeSpan.FromSeconds(30))));

        Assert.All(failures, Assert.Null);

        void Run()
        {
            Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(30)));
            for (int i = 0; i < 20; i++)
            {
                TrackingAllocator allocator = NewAllocator();
                using (TextSystem system = Create(allocator))
                {
                    Assert.Equal(PinnedVersion, system.FreeTypeVersion);
                }

                allocator.ThrowIfLeaks();
            }
        }
    }

    // FT_Add_Default_Modules reports nothing when a module can't be allocated, so most of these rows would create a
    // system without some modules if Create relied on FreeType's statuses alone.
    [Theory]
    [MemberData(nameof(AllocationsOfCreate))]
    public void Create_FailsPartWay_LeaksNothing(int failingCall, Type failure)
    {
        TrackingAllocator tracking = NewAllocator();
        ScriptedAllocator allocator = new(tracking) { FailingCall = failingCall, Failure = failure };

        Result<TextSystem> result = TextSystem.Create(new TextSystemOptions { Allocator = allocator });
        result.GetValueOrDefault(null!)?.Dispose();

        Assert.True(allocator.Failed);
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorKind.OutOfMemory, result.Error.Kind);
        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Create_LoadsTheLineBreakTable()
    {
        using TextSystem system = Create(NewAllocator());

        Assert.Equal(LineBreakClass.Id, LineBreaksOf(system).Get(0x4E00).Class);
        Assert.Equal(LineBreakClass.Zwj, LineBreaksOf(system).Get(0x200D).Class);
    }

    // The table is loaded before FreeType is started, so every later step has it to free.
    [Theory]
    [InlineData("the table is refused", ErrorKind.InvalidData)]
    [InlineData("no memory for the table", ErrorKind.OutOfMemory)]
    [InlineData("no memory for the memory record", ErrorKind.OutOfMemory)]
    [InlineData("no memory for the library", ErrorKind.OutOfMemory)]
    [InlineData("no memory for a module", ErrorKind.OutOfMemory)]
    [InlineData("a binding call reports an error", ErrorKind.Native)]
    [InlineData("a binding call throws", ErrorKind.Unavailable)]
    public void FailedStep_FreesTheTable(string step, ErrorKind expected)
    {
        TrackingAllocator tracking = NewAllocator();
        int failingCall = step switch
        {
            "no memory for the table" => 1,
            "no memory for the memory record" => 2,
            "no memory for the library" => 3,
            "no memory for a module" => 4,
            _ => 0,
        };
        ScriptedAllocator allocator = new(tracking) { FailingCall = failingCall };

        Result<TextSystem> result = TextSystem.CreateCore(
            new TextSystemOptions { Allocator = allocator },
            ImportBinding.BindDoneLibrary,
            library => step switch
            {
                "a binding call reports an error" => EngineError.Native(7, "A binding call failed."),
                "a binding call throws" => throw new DllNotFoundException("No 'freetype'."),
                _ => ImportBinding.BindAll(library),
            },
            step == "the table is refused" ? BrokenTable : LineBreakTable.OpenFile);
        result.GetValueOrDefault(null!)?.Dispose();

        Assert.True(result.IsFailure);
        Assert.Equal(expected, result.Error.Kind);
        if (failingCall == 1)
        {
            Assert.Equal((nuint)TableSize, allocator.FailedByteCount);
            Assert.Empty(allocator.Allocated);
            Assert.Empty(allocator.Freed);
        }
        else
        {
            Assert.Equal((nuint)TableSize, allocator.Allocated[TableBlock].ByteCount);
            Assert.Single(allocator.Freed, allocator.Allocated[TableBlock].Address);
        }

        if (expected == ErrorKind.InvalidData)
        {
            // Refused before FreeType gets any memory.
            _ = Assert.Single(allocator.Allocated);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(true, ErrorKind.InvalidData)]
    [InlineData(false, ErrorKind.Native)]
    public void Create_FailsAndTheTableCannotBeFreed_ReturnsItsErrorAndLogsTheFree(bool isRefused, ErrorKind expected)
    {
        TrackingAllocator tracking = NewAllocator();
        ScriptedAllocator allocator = new(tracking) { RefusedBlock = TableBlock };
        RecordingSink sink = new();
        using Logger logger = NewLogger(sink);

        Result<TextSystem> result = TextSystem.CreateCore(
            new TextSystemOptions { Allocator = allocator, Logger = logger },
            ImportBinding.BindDoneLibrary,
            _ => EngineError.Native(7, "A binding call failed."),
            isRefused ? BrokenTable : LineBreakTable.OpenFile);

        Assert.Equal(expected, result.Error.Kind);
        AssertRefusedFreeLogged(sink, "Injected free failure 1.");
        Assert.Equal((nuint)TableSize, allocator.Allocated[TableBlock].ByteCount);
        AssertOnlyOneIsLeft(tracking, allocator, TableBlock);
    }

    [Fact]
    public void Create_NullOptions_Throws()
    {
        ArgumentNullException error = Assert.Throws<ArgumentNullException>(() => TextSystem.Create(null!));
        Assert.Equal("options", error.ParamName);
    }

    [Fact]
    public void Create_Misuse_ThrowsBeforeAllocating()
    {
        TrackingAllocator allocator = NewAllocator();
        TextSystemOptions options = new() { Allocator = allocator };
        Logger disposed = NewLogger(new RecordingSink());
        disposed.Dispose();
        using Logger full = NewLogger(new RecordingSink());
        for (int i = 0; i < 1024; i++)
        {
            _ = full.CreateCategory("Category" + i);
        }

        _ = Assert.Throws<ArgumentOutOfRangeException>(() => TextSystem.Create(options with { MaxFontBytes = 0 }));
        _ = Assert.Throws<ObjectDisposedException>(() => TextSystem.Create(options with { Logger = disposed }));
        _ = Assert.Throws<InvalidOperationException>(() => TextSystem.Create(options with { Logger = full }));

        Assert.Equal(0, allocator.TotalAllocationCount);
    }

    [Fact]
    public void Create_FirstBindingReportsAnError_ReturnsItBeforeAllocating()
    {
        TrackingAllocator allocator = NewAllocator();
        var expected = EngineError.Native(7, "The first binding call failed.");

        Result<TextSystem> result = TextSystem.CreateCore(
            new TextSystemOptions { Allocator = allocator }, () => expected, ImportBinding.BindAll);
        result.GetValueOrDefault(null!)?.Dispose();

        Assert.True(result.IsFailure);
        Assert.Equal(expected, result.Error);
        Assert.Equal(0, allocator.TotalAllocationCount);
    }

    [Fact]
    public void Create_BindingReportsAnError_ReturnsItAndLeaksNothing()
    {
        TrackingAllocator allocator = NewAllocator();
        var expected = EngineError.Native(7, "A binding call failed.");

        Result<TextSystem> result = TextSystem.CreateCore(
            new TextSystemOptions { Allocator = allocator }, ImportBinding.BindDoneLibrary, _ => expected);

        Assert.Equal(expected, result.Error);
        Assert.True(allocator.TotalAllocationCount > 1);
        allocator.ThrowIfLeaks();
    }

    [Fact]
    public void Create_ManagedMemoryRunsOut_OutOfMemoryAndLeaksNothing()
    {
        TrackingAllocator allocator = NewAllocator();

        Result<TextSystem> result = TextSystem.CreateCore(
            new TextSystemOptions { Allocator = allocator },
            ImportBinding.BindDoneLibrary,
            _ => throw new InsufficientMemoryException("Injected managed failure."));

        Assert.Equal(ErrorKind.OutOfMemory, result.Error.Kind);
        Assert.Contains("Injected managed failure.", result.Error.Message, StringComparison.Ordinal);
        allocator.ThrowIfLeaks();
    }

    [Fact]
    public void Create_FailsAndTheRecordCannotBeFreed_ReturnsItsErrorAndLogsTheFree()
    {
        TrackingAllocator tracking = NewAllocator();
        ScriptedAllocator allocator = new(tracking) { RefusedBlock = RecordBlock };
        RecordingSink sink = new();
        using Logger logger = NewLogger(sink);
        var expected = EngineError.Native(7, "A binding call failed.");

        Result<TextSystem> result = TextSystem.CreateCore(
            new TextSystemOptions { Allocator = allocator, Logger = logger }, ImportBinding.BindDoneLibrary, _ => expected);

        Assert.Equal(expected, result.Error);
        AssertRefusedFreeLogged(sink, "Injected free failure 1.");
        AssertOnlyOneIsLeft(tracking, allocator, RecordBlock);
    }

    // A missing library, or a missing FT_Done_Library, must show before there's a library to close.
    [Theory]
    [InlineData(typeof(DllNotFoundException), true)]
    [InlineData(typeof(EntryPointNotFoundException), true)]
    [InlineData(typeof(EntryPointNotFoundException), false)]
    public void Create_LibraryOrExportMissing_UnavailableAndLeaksNothing(Type missing, bool atTheFirstCall)
    {
        TrackingAllocator allocator = NewAllocator();
        var exception = (Exception)Activator.CreateInstance(missing, "No 'FT_Load_Glyph' in 'freetype'.")!;

        Result<TextSystem> result = TextSystem.CreateCore(
            new TextSystemOptions { Allocator = allocator },
            () => atTheFirstCall ? throw exception : Result.Success,
            _ => throw exception);

        Assert.Equal(
            new EngineError(ErrorKind.Unavailable, "FreeType library missing: No 'FT_Load_Glyph' in 'freetype'."), result.Error);
        Assert.Equal(atTheFirstCall, allocator.TotalAllocationCount == 0);
        allocator.ThrowIfLeaks();
    }

    // The statuses were probed on linux-x64 only: this row checks them on every OS that runs it.
    [Fact]
    public void ImportBinding_CallsEveryOtherImport_WithTheProbedStatuses()
    {
        using TextSystem system = Create(NewAllocator());

        ImportBinding.BindingCall[] calls = ImportBinding.CallAll(LibraryOf(system));

        Assert.Equal(_probedStatuses, calls.Select(call => $"{call.Function} 0x{call.Status:X2}").Order(StringComparer.Ordinal));
        Assert.All(calls, call => Assert.Equal(call.Expected, call.Status));
        Assert.True(ImportBinding.BindDoneLibrary().IsSuccess);
        Assert.Equal(
            EntryPoints().Except(_calledByCreate),
            calls.Select(call => call.Function).Append("FT_Done_Library").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ImportBinding_UnexpectedStatus_IsANativeErrorNamingTheCall()
    {
        Result result = ImportBinding.Check(
        [
            new ImportBinding.BindingCall("FT_Load_Glyph", 0x23, 0x23),
            new ImportBinding.BindingCall("FT_Select_Size", 0x06, 0x23),
            new ImportBinding.BindingCall("FT_Done_Face", 0x00, 0x23),
        ]);

        Assert.Equal((ErrorKind.Native, 0x06), (result.Error.Kind, result.Error.NativeCode));
        Assert.Contains("FT_Select_Size returned 0x06", result.Error.Message, StringComparison.Ordinal);
        Assert.Contains("0x23", result.Error.Message, StringComparison.Ordinal);
    }

    // Without a library, FT_Bitmap_Done and the calls after it that take one refuse it before reading anything.
    [Fact]
    public void ImportBinding_BindAll_ReportsAnUnexpectedStatus()
    {
        Result result = ImportBinding.BindAll(0);

        Assert.True(result.IsFailure);
        Assert.Equal((ErrorKind.Native, 0x21), (result.Error.Kind, result.Error.NativeCode));
        Assert.Contains("FT_Bitmap_Done returned 0x21", result.Error.Message, StringComparison.Ordinal);
    }

    // Binding an import allocates managed bytes on the JIT, so binding calls that are the first since the process
    // started allocate more than later ones. Only a cold process shows it: the next row runs this one alone in one.
    [Fact]
    public void ImportCallsAfterCreate_AllocateNoMoreThanLaterOnes()
    {
        using TextSystem system = Create(NewAllocator());
        nint library = LibraryOf(system);

        long first = BytesAllocatedByBindingCalls(library);
        long later = BytesAllocatedByBindingCalls(library);

        Assert.Equal(later, first);
    }

    [Fact]
    public Task Create_InAColdProcess_BindsEveryImport() =>
        RunAloneInAChildProcess(nameof(ImportCallsAfterCreate_AllocateNoMoreThanLaterOnes), freeTypeProperties: null);

    // FT_Init_FreeType calls FT_Set_Default_Properties, which reads FREETYPE_PROPERTIES.
    [Fact]
    public void NoEnvironmentReadingImports()
    {
        string[] entryPoints = EntryPoints();

        Assert.Contains("FT_New_Library", entryPoints);
        Assert.DoesNotContain("FT_Init_FreeType", entryPoints);
        Assert.DoesNotContain("FT_Set_Default_Properties", entryPoints);
    }

    [Fact]
    public Task Create_WithFreetypePropertiesSet_Succeeds() =>
        RunAloneInAChildProcess(nameof(Create_Succeeds_ReportsVersion), "truetype:interpreter-version=x ::= cff");

    // FreeType ignores a malformed value, so only a valid one that isn't the default shows whether it was read.
    [Fact]
    public Task Create_WithInterpreterVersionInTheEnvironment_KeepsTheDefault() =>
        RunAloneInAChildProcess(nameof(Create_InterpreterVersionIsTheDefault), "truetype:interpreter-version=35");

    [Fact]
    public unsafe void Create_InterpreterVersionIsTheDefault()
    {
        using TextSystem system = Create(NewAllocator());
        uint version = 0;

        // Sound: the library is live, the UTF-8 literals are zero-terminated, and FreeType writes one FT_UInt.
        fixed (byte* module = "truetype"u8, property = "interpreter-version"u8)
        {
            Assert.Equal(0, PropertyGet(LibraryOf(system), module, property, &version));
        }

        Assert.Equal(40u, version);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Members_OtherThread_Throw(string member)
    {
        TrackingAllocator allocator = NewAllocator();
        using TextSystem system = Create(allocator);

        AssertWrongThread(system, member);
        Assert.Equal(PinnedVersion, system.FreeTypeVersion);

        // The thread check comes before the disposed check.
        system.Dispose();
        AssertWrongThread(system, member);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Members_AfterDispose_ThrowExceptDispose(string member)
    {
        TextSystem system = Create(NewAllocator());
        system.Dispose();

        Exception? error = Record.Exception(() => Call(system, member));

        if (member == DisposeMember)
        {
            Assert.Null(error);
        }
        else
        {
            Assert.Equal(typeof(TextSystem).FullName, Assert.IsType<ObjectDisposedException>(error).ObjectName);
        }
    }

    [Fact]
    public void Dispose_Twice_NoOp()
    {
        TrackingAllocator allocator = NewAllocator();
        RecordingSink sink = new();
        using Logger logger = NewLogger(sink);
        TextSystem system = TextSystem.Create(new TextSystemOptions { Allocator = allocator, Logger = logger }).Value;

        system.Dispose();
        system.Dispose();

        allocator.ThrowIfLeaks();
        Assert.Empty(sink.Entries);
    }

    // FreeType frees its blocks through the record, so the record must outlive the library. The freed blocks are kept
    // until Dispose returns, so a record freed too early fails this row instead of being read after it was freed.
    [Fact]
    public void Dispose_FreesTheMemoryRecordLast()
    {
        TrackingAllocator tracking = NewAllocator();
        ScriptedAllocator allocator = new(tracking) { KeepFreed = true };
        TextSystem system = Create(allocator);

        system.Dispose();
        allocator.ReleaseFreed();

        Assert.Equal(tracking.TotalAllocationCount, allocator.Freed.Count);
        Assert.Equal(allocator.Allocated[RecordBlock].Address, allocator.Freed[^1]);
        tracking.ThrowIfLeaks();
    }

    // Before the library is closed, the order of the design note.
    [Fact]
    public void Dispose_FreesTheTable()
    {
        TrackingAllocator tracking = NewAllocator();
        ScriptedAllocator allocator = new(tracking);
        TextSystem system = Create(allocator);
        (nint table, nuint byteCount) = allocator.Allocated[TableBlock];
        int freedByCreate = allocator.Freed.Count;
        Assert.Equal((nuint)TableSize, byteCount);
        Assert.DoesNotContain(table, allocator.Freed);

        system.Dispose();
        system.Dispose();

        Assert.Equal(table, allocator.Freed[freedByCreate]);
        Assert.Single(allocator.Freed, table);
        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(0, TableBlock)]
    [InlineData(0, RecordBlock)]
    public void DisposeOrFailedCreate_LetsTheAllocatorGo(int failingCall, int refusedBlock = -1)
    {
        WeakReference allocator = CreateAndDispose(failingCall, refusedBlock);

        for (int i = 0; i < 10 && allocator.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(allocator.IsAlive);
    }

    [Fact]
    public void Dispose_FreeTypeFailsToClose_LogsItAndFreesTheRest()
    {
        TrackingAllocator allocator = NewAllocator();
        RecordingSink sink = new();
        using Logger logger = NewLogger(sink);
        TextSystem system = TextSystem.Create(new TextSystemOptions { Allocator = allocator, Logger = logger }).Value;

        // FT_Done_Library fails only for a null library: close the real one here and leave the system with null.
        Assert.Equal(0, FreeTypeNative.DoneLibrary(LibraryOf(system)));
        LibraryOf(system) = 0;
        system.Dispose();

        (LogLevel level, string category, string message) = Assert.Single(sink.Entries);
        Assert.Equal((LogLevel.Error, "Text"), (level, category));
        Assert.Contains("FT_Done_Library failed: Invalid_Library_Handle (0x21)", message, StringComparison.Ordinal);
        allocator.ThrowIfLeaks();
    }

    // The first block that Dispose frees is the line-break table, the second one of FreeType's. INativeAllocator names no
    // exception for a refused free, so the table's is refused with two.
    [Theory]
    [InlineData(0, true, typeof(InvalidOperationException))]
    [InlineData(0, true, typeof(NotSupportedException))]
    [InlineData(1, false, typeof(InvalidOperationException))]
    public void Dispose_AllocatorRefusesAFree_LogsItAndFreesTheRest(int freesBefore, bool isTheTable, Type refusal)
    {
        TrackingAllocator tracking = NewAllocator();
        ScriptedAllocator allocator = new(tracking) { Refusal = refusal };
        RecordingSink sink = new();
        using Logger logger = NewLogger(sink);
        TextSystem system = TextSystem.Create(new TextSystemOptions { Allocator = allocator, Logger = logger }).Value;

        allocator.FreesToAllow = freesBefore;
        allocator.FreesToRefuse = 1;
        system.Dispose();

        AssertRefusedFreeLogged(sink, "Injected free failure 1.");
        NativeAllocationInfo left = Assert.Single(tracking.GetLiveAllocations());
        Assert.Equal(isTheTable, left.Address == allocator.Allocated[TableBlock].Address);
        Assert.Equal(allocator.Allocated[RecordBlock].Address, allocator.Freed[^1]);
    }

    [Fact]
    public void Dispose_AllocatorRefusesTwoFrees_LogsTheFirstOnce()
    {
        TrackingAllocator tracking = NewAllocator();
        ScriptedAllocator allocator = new(tracking);
        RecordingSink sink = new();
        using Logger logger = NewLogger(sink);
        TextSystem system = TextSystem.Create(new TextSystemOptions { Allocator = allocator, Logger = logger }).Value;

        allocator.FreesToRefuse = 2;
        system.Dispose();

        AssertRefusedFreeLogged(sink, "Injected free failure 1.");
        Assert.Equal(2, tracking.LiveAllocationCount);
    }

    // The record is the last block freed, after FreeType has closed.
    [Fact]
    public void Dispose_AllocatorRefusesToFreeTheRecord_LogsItAndFreesTheRest()
    {
        TrackingAllocator tracking = NewAllocator();
        ScriptedAllocator allocator = new(tracking) { RefusedBlock = RecordBlock };
        RecordingSink sink = new();
        using Logger logger = NewLogger(sink);
        TextSystem system = TextSystem.Create(new TextSystemOptions { Allocator = allocator, Logger = logger }).Value;

        system.Dispose();

        AssertRefusedFreeLogged(sink, "Injected free failure 1.");
        AssertOnlyOneIsLeft(tracking, allocator, RecordBlock);
    }

    [Fact]
    public void Members_AllocateNoManagedMemory()
    {
        HeapAllocator allocator = new();
        _ = BytesAllocatedByMembers(allocator);

        Assert.Equal(0, BytesAllocatedByMembers(allocator));
    }

    // Sound: a ref to a private field of a live object; the field is the library handle TextSystem keeps.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_library")]
    private static extern ref nint LibraryOf(TextSystem system);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_lineBreaks")]
    private static extern ref LineBreakTable LineBreaksOf(TextSystem system);

    // FT_Error FT_Property_Get(FT_Library, const FT_String*, const FT_String*, void*): freetype/ftmodapi.h:476-479.
    [LibraryImport("freetype", EntryPoint = "FT_Property_Get")]
    private static unsafe partial int PropertyGet(nint library, byte* module, byte* property, void* value);

    private static TrackingAllocator NewAllocator() => new(new HeapAllocator(), nameof(TextSystemTests));

    private static Logger NewLogger(ILogSink sink) => new(new LoggerOptions { Sinks = [sink] });

    private static TextSystem Create(INativeAllocator allocator) =>
        TextSystem.Create(new TextSystemOptions { Allocator = allocator }).Value;

    private static void Call(TextSystem system, string member)
    {
        switch (member)
        {
            case "TextSystem.Options":
                _ = system.Options;
                break;
            case "TextSystem.FreeTypeVersion":
                _ = system.FreeTypeVersion;
                break;
            case "TextSystem.LoadFont":
                // Its other arguments are wrong as well: the thread and the disposal come before them.
                _ = system.LoadFont([], new FontOptions { FaceIndex = -1 });
                break;
            case DisposeMember:
                system.Dispose();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "Not a member of TextSystem.");
        }
    }

    private static void AssertWrongThread(TextSystem system, string member)
    {
        Exception? error = null;
        Thread thread = new(() => error = Record.Exception(() => Call(system, member)));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.Equal(member, Assert.IsType<WrongThreadException>(error).ApiName);
    }

    private static void AssertRefusedFreeLogged(RecordingSink sink, string failure)
    {
        (LogLevel level, string category, string message) = Assert.Single(sink.Entries);
        Assert.Equal((LogLevel.Error, "Text"), (level, category));
        Assert.Contains(failure, message, StringComparison.Ordinal);
    }

    private static void AssertOnlyOneIsLeft(TrackingAllocator tracking, ScriptedAllocator allocator, int block) =>
        Assert.Equal(allocator.Allocated[block].Address, Assert.Single(tracking.GetLiveAllocations()).Address);

    // Its last byte is changed, so the CRC, which is checked in the native memory, is wrong.
    private static MemoryStream BrokenTable()
    {
        byte[] file = LineBreakTableTests.FileBytes();
        file[^1] ^= 1;
        return new MemoryStream(file);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateAndDispose(int failingCall, int refusedBlock)
    {
        ScriptedAllocator allocator = new(new HeapAllocator()) { FailingCall = failingCall, RefusedBlock = refusedBlock };
        Result<TextSystem> result = TextSystem.Create(new TextSystemOptions { Allocator = allocator });
        Assert.Equal(failingCall == 0, result.IsSuccess);
        result.GetValueOrDefault(null!)?.Dispose();
        return new WeakReference(allocator);
    }

    private static long BytesAllocatedByBindingCalls(nint library)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        _ = ImportBinding.CallAll(library);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static long BytesAllocatedByMembers(HeapAllocator allocator)
    {
        TextSystem system = Create(allocator);
        long before = GC.GetAllocatedBytesForCurrentThread();
        _ = system.Options;
        _ = system.FreeTypeVersion;
        system.Dispose();
        system.Dispose();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static string[] EntryPoints() =>
    [
        .. typeof(FreeTypeNative)
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Select(method => method.GetCustomAttribute<LibraryImportAttribute>()?.EntryPoint)
            .OfType<string>()
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>
    /// Runs one test of this class in a new process of this test program, and fails unless that one test ran and passed.
    /// </summary>
    private static async Task RunAloneInAChildProcess(string test, string? freeTypeProperties)
    {
        string host = Environment.ProcessPath!;
        ProcessStartInfo start = new(host) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(typeof(TextSystemTests).Assembly.Location);
        }

        start.ArgumentList.Add("-method");
        start.ArgumentList.Add(typeof(TextSystemTests).FullName + "." + test);
        start.Environment["FREETYPE_PROPERTIES"] = freeTypeProperties;

        using Process process = Process.Start(start)!;
        CancellationToken token = TestContext.Current.CancellationToken;
        Task<string> output = process.StandardOutput.ReadToEndAsync(token);
        Task<string> errors = process.StandardError.ReadToEndAsync(token);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            token.ThrowIfCancellationRequested();
            Assert.Fail($"{test} didn't finish in its child process within 60 s.");
        }

        string report = await output + await errors;
        Assert.True(process.ExitCode == 0, $"Exit code {process.ExitCode}: {report}");
        Assert.Contains("Total: 1, Errors: 0, Failed: 0, Skipped: 0", report, StringComparison.Ordinal);
    }

    /// <summary>Passes calls through, notes every block and every free, and fails the calls it's told to.</summary>
    internal sealed unsafe class ScriptedAllocator(INativeAllocator inner) : INativeAllocator
    {
        private int _refusedFrees;

        /// <summary>The allocations asked for so far.</summary>
        public int Calls { get; private set; }

        /// <summary>The allocation that throws, counted from 1; 0 fails none.</summary>
        public int FailingCall { get; set; }

        /// <summary>The exception it throws.</summary>
        public Type Failure { get; set; } = typeof(InsufficientMemoryException);

        /// <summary>The size that <see cref="FailingCall"/> asked for; 0 until it did.</summary>
        public nuint FailedByteCount { get; private set; }

        public bool Failed => FailedByteCount != 0;

        /// <summary>How many of the next frees pass before <see cref="FreesToRefuse"/> counts.</summary>
        public int FreesToAllow { get; set; }

        /// <summary>How many of the next frees throw. Each message has its number, counted from 1.</summary>
        public int FreesToRefuse { get; set; }

        /// <summary>The block whose free throws, by its place in <see cref="Allocated"/>; -1 is none.</summary>
        public int RefusedBlock { get; set; } = -1;

        /// <summary>The exception a refused free throws.</summary>
        public Type Refusal { get; init; } = typeof(InvalidOperationException);

        /// <summary>The blocks allocated so far, in order.</summary>
        public List<(nint Address, nuint ByteCount)> Allocated { get; } = [];

        /// <summary>The blocks freed so far, in order.</summary>
        public List<nint> Freed { get; } = [];

        /// <summary>Whether freed blocks stay allocated until <see cref="ReleaseFreed"/>.</summary>
        public bool KeepFreed { get; init; }

        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
        {
            if (++Calls == FailingCall)
            {
                FailedByteCount = byteCount;
                throw (Exception)Activator.CreateInstance(Failure, "Injected allocation failure.")!;
            }

            void* memory = inner.Allocate(byteCount, alignment, callerFile, callerLine);
            Allocated.Add(((nint)memory, byteCount));
            return memory;
        }

        public void Free(void* memory)
        {
            bool isRefusedBlock = RefusedBlock >= 0 && (nint)memory == Allocated[RefusedBlock].Address;
            if (isRefusedBlock || (FreesToRefuse > 0 && --FreesToAllow < 0))
            {
                FreesToRefuse--;
                throw (Exception)Activator.CreateInstance(Refusal, $"Injected free failure {++_refusedFrees}.")!;
            }

            Freed.Add((nint)memory);
            if (!KeepFreed)
            {
                inner.Free(memory);
            }
        }

        public void ReleaseFreed()
        {
            foreach (nint memory in Freed)
            {
                inner.Free((void*)memory);
            }
        }
    }

    internal sealed class RecordingSink : ILogSink
    {
        public List<(LogLevel Level, string Category, string Message)> Entries { get; } = [];

        /// <summary>Runs after each entry is noted, with their number so far; what it throws leaves the sink.</summary>
        public Action<int>? OnWrite { get; init; }

        public void Write(scoped in LogEntry entry)
        {
            Entries.Add((entry.Level, entry.Category, System.Text.Encoding.UTF8.GetString(entry.Message)));
            OnWrite?.Invoke(Entries.Count);
        }

        public void Flush()
        {
        }
    }
}
