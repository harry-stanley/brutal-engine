using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.TestUtilities;

namespace BrutalEngine.DebugOverlay.Tests.Rendering;

/// <summary>
/// Wraps the fake backend so every device it creates (those <see cref="GraphicsDevice.Recover"/> makes included) records
/// the descriptions it receives, which the fake doesn't keep, across devices in call order, and can fail the Nth call.
/// </summary>
internal sealed class RecordingBackend(FakeGraphicsBackend inner) : IGraphicsBackend
{
    private (FakeBackendOperation Operation, int Remaining, EngineError Error, Exception? Thrown)? _failure;

    /// <summary>The fake device behind the newest device.</summary>
    public FakeBackendDevice LastFake => inner.LastDevice!;

    public string Name => inner.Name;

    /// <summary>A copy of each shader module's code the backend was asked to create, with its debug name.</summary>
    public List<(byte[] Code, ShaderCodeFormat Format, int Entries, string? DebugName)> ShaderModules { get; } = [];

    public List<BindGroupLayoutDescription> BindGroupLayouts { get; } = [];

    public List<PipelineLayoutDescription> PipelineLayouts { get; } = [];

    public List<SamplerDescription> Samplers { get; } = [];

    public List<GraphicsPipelineDescription> GraphicsPipelines { get; } = [];

    /// <summary>Makes the call of <paramref name="operation"/> after the next <paramref name="skip"/> return <paramref name="error"/>, unseen by the fake; once.</summary>
    public void FailAfter(FakeBackendOperation operation, int skip, EngineError error) => _failure = (operation, skip, error, null);

    /// <summary>As <see cref="FailAfter"/>, but the call throws <paramref name="exception"/>.</summary>
    public void ThrowAfter(FakeBackendOperation operation, int skip, Exception exception) => _failure = (operation, skip, default, exception);

    public Result<IReadOnlyList<GraphicsAdapterInfo>> EnumerateAdapters(BackendDeviceRequest request) => inner.EnumerateAdapters(request);

    public Result<IBackendDevice> CreateDevice(BackendDeviceRequest request, int adapterIndex, BackendObjectTable objects)
    {
        Result<IBackendDevice> created = inner.CreateDevice(request, adapterIndex, objects);
        return created.TryGetValue(out IBackendDevice? device) ? new RecordingBackendDevice(device, this) : created;
    }

    /// <summary>Whether this call of <paramref name="operation"/> is the scripted failure; counts the skipped calls down.</summary>
    internal bool TakeFailure(FakeBackendOperation operation, out EngineError error)
    {
        error = default;
        if (_failure is not { } failure || failure.Operation != operation)
        {
            return false;
        }

        if (failure.Remaining > 0)
        {
            _failure = failure with { Remaining = failure.Remaining - 1 };
            return false;
        }

        _failure = null;
        error = failure.Error;
        return failure.Thrown is null ? true : throw failure.Thrown;
    }
}
