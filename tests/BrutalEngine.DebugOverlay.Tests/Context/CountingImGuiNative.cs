using System;
using System.Collections.Generic;
using BrutalEngine.DebugOverlay.Internal;

namespace BrutalEngine.DebugOverlay.Tests.Context;

/// <summary>
/// The loader seam for tests: forwards every call to the real <see cref="ImGuiNative"/>, counts the calls, records the
/// contexts created and destroyed, and injects the failures a broken native library would cause.
/// </summary>
/// <remarks>Not thread-safe: one per overlay, used on that overlay's thread (always under the ImGui lock).</remarks>
internal sealed class CountingImGuiNative : IImGuiNative
{
    private readonly ImGuiNative _real = new();

    /// <summary>Thrown by the next <see cref="GetCurrentContext"/> instead of calling ImGui, then cleared.</summary>
    public Exception? FailGetCurrentContext { get; set; }

    /// <summary>
    /// Thrown by the next <see cref="SetCurrentContext"/> whose argument is a context this seam created, instead of
    /// calling ImGui, then cleared: a failure after the overlay's context exists.
    /// </summary>
    public Exception? FailSetOwnContext { get; set; }

    /// <summary>When false, <see cref="CheckVersionAndDataLayout"/> returns false without calling ImGui.</summary>
    public bool LayoutMatches { get; set; } = true;

    /// <summary>Every native call made through this seam, in order, by member name.</summary>
    public List<string> Calls { get; } = [];

    public List<nint> Created { get; } = [];

    public List<nint> Destroyed { get; } = [];

    public nint GetCurrentContext()
    {
        Calls.Add(nameof(GetCurrentContext));
        Throw(FailGetCurrentContext, () => FailGetCurrentContext = null);
        return _real.GetCurrentContext();
    }

    public void SetCurrentContext(nint context)
    {
        Calls.Add(nameof(SetCurrentContext));
        if (Created.Contains(context))
        {
            Throw(FailSetOwnContext, () => FailSetOwnContext = null);
        }

        _real.SetCurrentContext(context);
    }

    public bool CheckVersionAndDataLayout()
    {
        Calls.Add(nameof(CheckVersionAndDataLayout));
        return LayoutMatches && _real.CheckVersionAndDataLayout();
    }

    public nint CreateContext()
    {
        Calls.Add(nameof(CreateContext));
        nint context = _real.CreateContext();
        Created.Add(context);
        return context;
    }

    public void DestroyContext(nint context)
    {
        Calls.Add(nameof(DestroyContext));
        Destroyed.Add(context);
        _real.DestroyContext(context);
    }

    private static void Throw(Exception? failure, Action clear)
    {
        if (failure is not null)
        {
            clear();
            throw failure;
        }
    }
}
