using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Internal.Rendering;

/// <summary>
/// The batches of one renderer that aren't disposed, in the order they were created, and the one device-loss owner of all of
/// them (docs/design/rendering2d.md, sections 8 and 10).
/// </summary>
/// <param name="device">The device their buffers are made on. Not owned.</param>
/// <param name="allocator">Source of their memory on the CPU. Not owned; must outlive them.</param>
/// <remarks>
/// A recovery looks up each owner in a list, so an owner for every batch would cost the square of a large map's chunks. A
/// batch leaves the list by itself when it's disposed, without a search. On the device's owner thread only, which the
/// callers check.
/// </remarks>
internal sealed class RetainedBatchList(GraphicsDevice device, INativeAllocator allocator) : IGpuResourceOwner, IDisposable
{
    private readonly LinkedList<RetainedBatch2D> _batches = new();

    // Made with the first batch, so always behind the renderer's other objects.
    private GpuOwnerRegistration? _registration;

    /// <summary>The number of batches.</summary>
    public int Count => _batches.Count;

    /// <summary>Whether a batch is one of these.</summary>
    /// <param name="batch">The batch. A disposed one, and one that no renderer made, is in no list.</param>
    /// <returns><see langword="true"/> if it is in this list.</returns>
    public bool Contains(RetainedBatch2D batch) => batch.Node.List == _batches;

    /// <summary>Creates an empty batch with its memory and its buffer.</summary>
    /// <param name="options">The batch's settings, checked by the caller.</param>
    /// <returns>The batch, owned by the caller; or the device's error for the buffer, unchanged.</returns>
    /// <remarks>
    /// The memory comes first: after a failure of the buffer it only has to be freed, which can't fail, while destroying a
    /// buffer can. An error and an exception leave nothing behind.
    /// </remarks>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the memory, or the device's tables couldn't grow.</exception>
    public Result<RetainedBatch2D> Create(RetainedBatch2DOptions options)
    {
        _registration ??= device.RegisterOwner(this);
        RetainedBatch2D batch = new(options, allocator);
        bool hasBuffer = false;
        try
        {
            Result made = batch.CreateBuffer(device);
            if (made.TryGetError(out EngineError error))
            {
                return error;
            }

            hasBuffer = true;
        }
        finally
        {
            if (!hasBuffer)
            {
                batch.Dispose();
            }
        }

        _batches.AddLast(batch.Node);
        return batch;
    }

    /// <summary>Unregisters the list and disposes every batch in it.</summary>
    /// <remarks>When disposing one throws, the others are disposed all the same; then the first exception comes out.</remarks>
    public void Dispose()
    {
        _registration?.Dispose();
        ExceptionDispatchInfo? first = null;
        while (_batches.First is { } node)
        {
            _batches.RemoveFirst();
            try
            {
                node.Value.Dispose();
            }
            catch (Exception exception)
            {
                first ??= ExceptionDispatchInfo.Capture(exception);
            }
        }

        first?.Throw();
    }

    /// <inheritdoc/>
    /// <remarks>Forgets every buffer without a call to the device, whose recovery discards them.</remarks>
    public void OnDeviceLost(GraphicsDevice device)
    {
        foreach (RetainedBatch2D batch in _batches)
        {
            batch.ForgetBuffer();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Makes a buffer for every batch that has none, in the order the batches were created, up to the first failure. The next
    /// <see cref="Renderer2D.Record"/> that draws a batch uploads all of it.
    /// </remarks>
    public Result OnDeviceRecreated(GraphicsDevice device)
    {
        foreach (RetainedBatch2D batch in _batches)
        {
            // Another owner may have made a batch in this recovery already.
            if (!batch.Buffer.IsNull)
            {
                continue;
            }

            // After a failure the loop ends: a DeviceLost handler may have disposed batches.
            Result made = batch.CreateBuffer(device);
            if (made.IsFailure)
            {
                return made;
            }
        }

        return Result.Success;
    }
}
