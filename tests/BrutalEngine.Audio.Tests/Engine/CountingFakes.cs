using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Tests.Engine;

/// <summary>A backend that counts every call made to it; it has no devices and opens none.</summary>
internal sealed class CountingBackend : IAudioBackend
{
    public int DisposeCount { get; private set; }

    public int OtherCalls { get; private set; }

    public string Name
    {
        get
        {
            OtherCalls++;
            return "counting";
        }
    }

    public AudioCodecs Codecs
    {
        get
        {
            OtherCalls++;
            return AudioCodecs.None;
        }
    }

    public Result<IAudioDevice> OpenDevice(in AudioDeviceRequest request, IAudioRenderer renderer)
    {
        OtherCalls++;
        throw new InvalidOperationException("The engine must not open a device yet.");
    }

    public void GetPlaybackDevices(List<AudioDeviceInfo> destination) => OtherCalls++;

    public Result<IAudioDecoder> CreateDecoder(in AudioDecoderRequest request)
    {
        OtherCalls++;
        throw new InvalidOperationException("The engine must not decode yet.");
    }

    public void Dispose() => DisposeCount++;
}

/// <summary>
/// An allocator that passes calls through to another and is also disposable, counting each call, so a test can tell the
/// engine never disposes an allocator it was given.
/// </summary>
internal sealed unsafe class DisposableAllocator(INativeAllocator inner) : INativeAllocator, IDisposable
{
    public int DisposeCount { get; private set; }

    public int Allocations { get; private set; }

    public int Frees { get; private set; }

    public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
    {
        Allocations++;
        return inner.Allocate(byteCount, alignment, callerFile, callerLine);
    }

    public void Free(void* memory)
    {
        Frees++;
        inner.Free(memory);
    }

    public void Dispose() => DisposeCount++;
}
