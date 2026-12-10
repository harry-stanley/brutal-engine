using System.Runtime.CompilerServices;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.DebugOverlay.Tests.Clipboard;

/// <summary>Passes every call to another allocator: an object only its user refers to, for lifetime rows.</summary>
internal sealed unsafe class ForwardingAllocator(INativeAllocator inner) : INativeAllocator
{
    public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0) =>
        inner.Allocate(byteCount, alignment, callerFile, callerLine);

    public void Free(void* memory) => inner.Free(memory);
}
