using System;
using System.Globalization;
using System.Runtime.InteropServices;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Recording;

namespace BrutalEngine.Graphics.Internal;

/// <summary>
/// Turns a frame slot's upload copies and recorded commands into the plan the backend executes, with the barriers the
/// frame's resource uses need (docs/design/graphics.md sections 6 and 10).
/// </summary>
/// <remarks>
/// <para>
/// <b>The plan.</b> First the upload copies, in call order, behind one <see cref="CommandKind.Barrier"/> record for all
/// of them; a copy that writes what an earlier upload copy wrote gets its own copy-destination transition first. Then the
/// recorded commands in declaration order (no reordering or culling): each render or compute pass, and each record
/// outside a pass, behind a barrier record with the transitions its uses need (<see cref="UsageDerivation"/>,
/// <see cref="ResourceStateTracker"/>); a compute pass is one sync scope. Then a
/// <see cref="CommandKind.ClearSwapchainImage"/> for each acquired image the caller marks, between
/// <see cref="ResourceState.ColorTarget"/> transitions, and last one barrier taking every acquired image to
/// <see cref="ResourceState.Present"/>. Acquired images start the frame <see cref="ResourceState.Undefined"/>. A unit
/// whose uses need no transition gets no barrier record.
/// </para>
/// <para>
/// <b>Failures.</b> A pass or copy that needs one texture subresource in two states throws
/// <see cref="InvalidOperationException"/> naming the texture and the pass, and so does a render pass attachment that
/// loads (<see cref="LoadOp.Load"/>) a subresource of a transient render target that nothing earlier in the frame used
/// (<see cref="ResourceStateTracker.TryFindUnusedTransient"/>), whose content is undefined; a failed growth of the plan's block throws
/// <see cref="OutOfMemoryException"/>. Either way nothing is committed: the tracked states, the pending removals and the
/// frame's registrations stay as they were.
/// </para>
/// <para>
/// <b>Lifetimes.</b> <see cref="Forget"/> drops a destroyed object's entry at once, or after the next plan when the open
/// frame or the next frame's pending copies may still use it; <see cref="EndFrame"/>, once per submitted frame, applies
/// those, releases the frame groups and drops the state of buffers that weren't registered (staging blocks, transient
/// allocations). <see cref="Clear"/> empties everything for a recovery.
/// </para>
/// <para>
/// <b>Memory.</b> The plan is written into the planner's block, from the allocator given to the constructor; it grows
/// only when a plan doesn't fit and is freed by <see cref="Dispose"/>. The plan is valid until the next
/// <see cref="Plan"/>. Not thread-safe: the device's owner thread only. Planning allocates no managed memory once the
/// planner's tables and lists have grown to the largest frame, except the exceptions.
/// </para>
/// </remarks>
/// <param name="allocator">Source of the planner's block. Not owned; must outlive the planner.</param>
internal sealed unsafe class FramePlanner(INativeAllocator allocator) : IDisposable
{
    private readonly UseList _uses = new();
    private Pending[] _pending = new Pending[8];
    private int _pendingCount;
    private byte* _block;
    private int _capacity;
    private int _length;

    /// <summary>The views and bind groups the device registered, and the derivation of uses.</summary>
    internal UsageDerivation Uses { get; } = new();

    /// <summary>The tracked states of the device's buffers and textures.</summary>
    internal ResourceStateTracker States { get; } = new();

    /// <summary>Plans one frame.</summary>
    /// <param name="frameSlot">The frame's slot.</param>
    /// <param name="frameNumber">The frame's number: the frames submitted before it.</param>
    /// <param name="uploads">The slot's upload copies.</param>
    /// <param name="commands">The slot's recorded command stream.</param>
    /// <param name="acquired">The frame's acquired images, in acquire order, each with whether to clear it.</param>
    /// <returns>The plan, with no acquired list; valid until the next call.</returns>
    /// <exception cref="InvalidOperationException">
    /// A pass or copy needs one texture subresource in two states; a render pass loads a transient render target's
    /// subresource at its first use in the frame; the plan would exceed a command stream's maximum size;
    /// or the streams name an object that isn't registered (a front-end bug). Nothing is committed.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The planner's block couldn't grow. Nothing is committed.</exception>
    internal FramePlan Plan(int frameSlot, long frameNumber, CommandWriter uploads, CommandWriter commands, ReadOnlySpan<AcquiredTexture> acquired)
    {
        _length = 0;
        States.BeginFrame();
        foreach (AcquiredTexture image in acquired)
        {
            States.Discard(image.Texture);
        }

        PlanUploads(uploads.Written);
        ReadOnlySpan<byte> stream = commands.Written;
        int pass = -1;
        for (int offset = 0; offset < stream.Length;)
        {
            CommandKind kind = MemoryMarshal.Read<CommandRecordHeader>(stream[offset..]).Kind;
            pass += kind is CommandKind.BeginRenderPass or CommandKind.BeginComputePass ? 1 : 0;
            States.BeginPass();
            _uses.Clear();
            int end = Uses.ForPass(stream, offset, _uses);
            if (kind == CommandKind.BeginRenderPass)
            {
                ThrowIfLoadsUndefined(stream[offset..], pass);
            }

            NeedAll(kind is CommandKind.BeginRenderPass or CommandKind.BeginComputePass ? pass : -1, kind);
            WriteBarrier(States.EndPass());
            Write(stream[offset..end]);
            offset = end;
        }

        for (int i = 0; i < acquired.Length; i++)
        {
            if (acquired[i].Clear)
            {
                States.BeginPass();
                NeedOne(ResourceUse.Texture(acquired[i].Texture, ResourceState.ColorTarget, SubresourceRange.Single(0, 0)));
                WriteBarrier(States.EndPass());
                WriteClear(i);
            }
        }

        if (!acquired.IsEmpty)
        {
            States.BeginPass();
            foreach (AcquiredTexture image in acquired)
            {
                NeedOne(ResourceUse.Texture(image.Texture, ResourceState.Present, SubresourceRange.Single(0, 0)));
            }

            WriteBarrier(States.EndPass());
        }

        States.Commit();

        // Sound: the block holds _capacity >= _length bytes, all written by this plan.
        return new FramePlan(frameSlot, frameNumber, _length == 0 ? [] : new ReadOnlySpan<byte>(_block, _length), []);
    }

    /// <summary>Drops a destroyed buffer's, texture's, view's or persistent bind group's entry; other kinds have none.</summary>
    /// <param name="kind">The object's kind.</param>
    /// <param name="id">Its backend id.</param>
    /// <param name="afterNextPlan">
    /// Whether a stream not yet planned may still use it (a frame is open, or the next frame has pending copies): then the
    /// entry is dropped by the <see cref="EndFrame"/> after the next plan.
    /// </param>
    /// <remarks>
    /// Allocates only when the list of deferred removals grows past the most a frame has had.
    /// </remarks>
    internal void Forget(BackendObjectKind kind, ulong id, bool afterNextPlan)
    {
        if (kind is not (BackendObjectKind.Buffer or BackendObjectKind.Texture or BackendObjectKind.TextureView or BackendObjectKind.BindGroup))
        {
            return;
        }

        if (!afterNextPlan)
        {
            Drop(kind, id);
            return;
        }

        if (_pendingCount == _pending.Length)
        {
            Array.Resize(ref _pending, _pending.Length * 2);
        }

        _pending[_pendingCount++] = new Pending(kind, id);
    }

    /// <summary>
    /// Ends a submitted frame, planned or not (a lost device): drops the entries <see cref="Forget"/> deferred, the frame
    /// groups and the state of unregistered buffers.
    /// </summary>
    internal void EndFrame()
    {
        for (int i = 0; i < _pendingCount; i++)
        {
            Drop(_pending[i].Kind, _pending[i].Id);
        }

        _pendingCount = 0;
        Uses.Groups.ReleaseFrame();
        States.EndFrame();
    }

    /// <summary>Drops every entry and tracked state, for a device recovery; the block stays.</summary>
    internal void Clear()
    {
        Uses.Clear();
        States.Clear();
        _pendingCount = 0;
    }

    /// <summary>Frees the planner's block. Later calls do nothing.</summary>
    public void Dispose()
    {
        if (_block != null)
        {
            allocator.Free(_block);
            _block = null;
            (_capacity, _length) = (0, 0);
        }
    }

    private void Drop(BackendObjectKind kind, ulong id)
    {
        switch (kind)
        {
            case BackendObjectKind.Buffer or BackendObjectKind.Texture:
                States.Remove(kind == BackendObjectKind.Texture, id);
                break;
            case BackendObjectKind.TextureView:
                Uses.RemoveView(id);
                break;
            case BackendObjectKind.BindGroup:
                Uses.Groups.Remove(id);
                break;
        }
    }

    // One barrier for every upload copy's uses, then the copies, each behind its rewrite transitions.
    private void PlanUploads(ReadOnlySpan<byte> uploads)
    {
        if (uploads.IsEmpty)
        {
            return;
        }

        States.BeginPass();
        for (int offset = 0; offset < uploads.Length;)
        {
            _uses.Clear();
            offset = Uses.ForPass(uploads, offset, _uses);
            NeedAll(-1, CommandKind.CopyBufferToBuffer);
        }

        WriteBarrier(States.EndPass());
        for (int offset = 0; offset < uploads.Length;)
        {
            _uses.Clear();
            int end = Uses.ForPass(uploads, offset, _uses);
            foreach (ResourceUse use in _uses.Items)
            {
                if (use.State == ResourceState.CopyDestination)
                {
                    WriteBarrier(States.Rewrite(use));
                }
            }

            Write(uploads[offset..end]);
            offset = end;
        }
    }

    private void NeedAll(int pass, CommandKind kind)
    {
        foreach (ResourceUse use in _uses.Items)
        {
            if (!States.Need(use, out ResourceState held, out int mip, out int layer))
            {
                string unit = pass >= 0 ? string.Create(CultureInfo.InvariantCulture, $"pass {pass}") : $"a {kind} record";
                string? name = States.NameOf(use.Resource);
                string texture = string.IsNullOrEmpty(name) ? string.Create(CultureInfo.InvariantCulture, $"with backend id {use.Resource}") : $"'{name}'";
                throw new InvalidOperationException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"SubmitFrame: {unit} uses texture {texture} (mip {mip}, layer {layer}) as both {held} and {use.State}; one subresource can't be in two states in one pass or copy."));
            }
        }
    }

    // A transient render target's content is undefined until the frame uses it: its first use must clear or discard it.
    private void ThrowIfLoadsUndefined(ReadOnlySpan<byte> record, int pass)
    {
        var reader = new CommandReader(record);
        _ = reader.MoveNext();
        foreach (AttachmentCommand attachment in reader.Trailing<AttachmentCommand>())
        {
            if (attachment.Load != LoadOp.Load)
            {
                continue;
            }

            Uses.GetView(attachment.View, out ulong texture, out SubresourceRange range);
            if (States.TryFindUnusedTransient(texture, range, out int mip, out int layer))
            {
                string? name = States.NameOf(texture);
                string named = string.IsNullOrEmpty(name) ? string.Create(CultureInfo.InvariantCulture, $"with backend id {texture}") : $"'{name}'";
                throw new InvalidOperationException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"SubmitFrame: pass {pass} loads transient texture {named} (mip {mip}, layer {layer}) at its first use in the frame, where its content is undefined; use LoadOp.Clear or LoadOp.DontCare there."));
            }
        }
    }

    private void NeedOne(in ResourceUse use) => _ = States.Need(use, out _, out _, out _);

    private void WriteBarrier(ReadOnlySpan<ResourceTransition> transitions)
    {
        if (transitions.IsEmpty)
        {
            return;
        }

        long size = CommandRecordHeader.TrailingOffset(sizeof(BarrierCommand)) + ((long)transitions.Length * sizeof(ResourceTransition));
        byte* record = Reserve(size);
        *(CommandRecordHeader*)record = new CommandRecordHeader(CommandKind.Barrier, (int)size);
        *(BarrierCommand*)(record + CommandRecordHeader.Alignment) = new BarrierCommand { Count = transitions.Length };
        long trailing = CommandRecordHeader.TrailingOffset(sizeof(BarrierCommand));

        // Sound: Reserve made room for the whole padded record at record.
        transitions.CopyTo(new Span<ResourceTransition>(record + trailing, transitions.Length));
    }

    private void WriteClear(int index)
    {
        long size = CommandRecordHeader.TrailingOffset(sizeof(ClearSwapchainImageCommand));
        byte* record = Reserve(size);
        *(CommandRecordHeader*)record = new CommandRecordHeader(CommandKind.ClearSwapchainImage, (int)size);
        *(ClearSwapchainImageCommand*)(record + CommandRecordHeader.Alignment) = new ClearSwapchainImageCommand { AcquiredIndex = index };
    }

    // Copies whole records, already padded to 8-byte multiples.
    private void Write(ReadOnlySpan<byte> records) => records.CopyTo(new Span<byte>(Reserve(records.Length), records.Length));

    // Room for a record of size bytes, padded and zeroed, at the end of the plan; grows the block by doubling.
    private byte* Reserve(long size)
    {
        long padded = CommandRecordHeader.AlignUp(size);
        long required = _length + padded;
        if (required > CommandWriter.MaxCapacity)
        {
            throw new InvalidOperationException("SubmitFrame: the frame plan would be larger than a command stream's maximum size.");
        }

        if (required > _capacity)
        {
            Grow(required);
        }

        // Sound: _length + padded <= _capacity after the growth above.
        byte* record = _block + _length;
        new Span<byte>(record, (int)padded).Clear();
        _length = (int)required;
        return record;
    }

    // Replaces the block with one of at least `required` bytes (at most the stream maximum), keeping the written bytes.
    private void Grow(long required)
    {
        long capacity = Math.Max(CommandWriter.DefaultInitialCapacity, (long)_capacity);
        while (capacity < required)
        {
            capacity *= 2;
        }

        int newCapacity = (int)Math.Min(capacity, CommandWriter.MaxCapacity);
        byte* block = (byte*)allocator.Allocate((nuint)newCapacity, CommandRecordHeader.Alignment);

        // Sound: the new block holds newCapacity >= _length bytes; the old one holds _length written bytes.
        new ReadOnlySpan<byte>(_block, _length).CopyTo(new Span<byte>(block, _length));
        if (_block != null)
        {
            allocator.Free(_block);
        }

        _block = block;
        _capacity = newCapacity;
    }

    /// <summary>A removal <see cref="Forget"/> deferred to the next <see cref="EndFrame"/>.</summary>
    private readonly record struct Pending(BackendObjectKind Kind, ulong Id);
}

/// <summary>An image the frame acquired: its texture's backend id, and whether the plan clears it (nothing wrote it).</summary>
/// <param name="Texture">The image's texture id.</param>
/// <param name="Clear">Whether to add a <see cref="CommandKind.ClearSwapchainImage"/> for it.</param>
internal readonly record struct AcquiredTexture(ulong Texture, bool Clear);
