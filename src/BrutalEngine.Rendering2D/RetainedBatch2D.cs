using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;

namespace BrutalEngine.Rendering2D;

/// <summary>
/// Many sprites that seldom change, such as a chunk of a tile map, kept in a GPU buffer so that a frame draws all of
/// them as one entry of a <see cref="FramePacket2D"/> without sending them again (docs/design/rendering2d.md, section
/// 8).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Renderer2D.CreateRetainedBatch"/> makes one, for that renderer only, and
/// <see cref="FramePacket2D.AddRetained"/> gives it a place in a frame. <see cref="Renderer2D.Record"/> uploads what has
/// changed since the last upload, once for all of its draws, and nothing for a batch that no view shows.
/// </para>
/// <para>
/// Edits: a draw shows the batch as it is at <see cref="Renderer2D.Record"/>, not at <see cref="Renderer2D.Prepare"/>,
/// which only decides by the bounds it had then whether a view shows it. For a view that <see cref="Renderer2D.Record"/>
/// plans again, because its window was resized, the bounds of that moment decide. When a batch is recorded, edited and
/// recorded again in one frame of the device, both draws show the edit, because every upload of a frame comes before its
/// draws.
/// </para>
/// <para>
/// An instance is given as a <see cref="Sprite2D"/> in batch space, the space of <see cref="LocalBounds"/>, which each draw
/// places in the world as a whole. Its <see cref="Sprite2D.Transform"/>, <see cref="Sprite2D.Quad"/>,
/// <see cref="Sprite2D.Uv"/>, <see cref="Sprite2D.Color"/>, <see cref="Sprite2D.Flags"/> and
/// <see cref="Sprite2D.MaterialData"/> are kept. Its <see cref="Sprite2D.Texture"/>, <see cref="Sprite2D.Layer"/>,
/// <see cref="Sprite2D.Order"/>, <see cref="Sprite2D.Material"/> and <see cref="Sprite2D.PickId"/> are ignored: they belong
/// to the draw (<see cref="RetainedDraw2D"/>). Instances are drawn in the order they have here.
/// </para>
/// <para>
/// Ownership: the caller of <see cref="Renderer2D.CreateRetainedBatch"/> owns the batch. The batch owns an unmanaged block
/// and a GPU buffer, each of 48 bytes for every instance of <see cref="Capacity"/>, made with it; <see cref="Dispose"/>
/// frees both. It never grows. A renderer that is disposed first disposes its batches.
/// </para>
/// <para>
/// Thread-safety: the batch belongs to the thread that created it. Every member, <see cref="Dispose"/> included, checks that
/// thread first in every build and throws <see cref="WrongThreadException"/> naming the member; then every member but
/// <see cref="Dispose"/> throws <see cref="ObjectDisposedException"/> once the batch is disposed; argument checks come last.
/// </para>
/// <para>
/// Allocation: no member allocates managed memory, except the exception when one throws, and <see cref="Dispose"/> what
/// <see cref="GraphicsDevice.Destroy(BufferHandle)"/> does while a frame is open or writes are pending.
/// </para>
/// <para>
/// Device loss: a batch keeps its instances and can be edited while the device is lost.
/// <see cref="GraphicsDevice.Recover"/> gives it a new buffer, into which the next <see cref="Renderer2D.Record"/> that draws
/// it uploads all instances.
/// </para>
/// </remarks>
public sealed unsafe class RetainedBatch2D : IDisposable
{
    private const nuint InstanceAlignment = 16;

    private readonly INativeAllocator _allocator;
    private readonly ThreadAffinity _owner;
    private readonly int _capacity;
    private readonly string? _debugName;

    // Room for _capacity instances, the first _count of them written; null once disposed.
    private SpriteInstance* _instances;
    private int _count;

    // The instances changed since the last upload lie from _dirtyStart up to _dirtyEnd; equal when there is none.
    private int _dirtyStart;
    private int _dirtyEnd;

    // The bounds of the instances at the last read, and whether they have changed since.
    private Rect2D _localBounds;
    private bool _boundsAreStale;

    // What made Buffer; null as long as nothing has.
    private GraphicsDevice? _device;

    /// <summary>Makes an empty batch and allocates its memory. It has no buffer yet, and is in no renderer's list.</summary>
    /// <param name="options">The batch's settings.</param>
    /// <param name="allocator">Source of the memory. Not owned; must outlive the batch.</param>
    /// <remarks>
    /// The calling thread becomes the batch's owner thread. The options are checked first, so a refused batch takes no memory.
    /// </remarks>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="RetainedBatch2DOptions.Capacity"/> is outside its range.</exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the memory.</exception>
    internal RetainedBatch2D(RetainedBatch2DOptions options, INativeAllocator allocator)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(allocator);
        options.Validate();

        _owner = ThreadAffinity.CurrentThread();
        _allocator = allocator;
        _capacity = options.Capacity;
        _debugName = options.DebugName;
        Node = new LinkedListNode<RetainedBatch2D>(this);
        _instances = (SpriteInstance*)allocator.Allocate((nuint)_capacity * SpriteInstance.Size, InstanceAlignment);
    }

    /// <summary>The number of instances the batch has room for, from <see cref="RetainedBatch2DOptions.Capacity"/>.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The batch is disposed.</exception>
    public int Capacity
    {
        get
        {
            ThrowIfUnusable("RetainedBatch2D.Capacity");
            return _capacity;
        }
    }

    /// <summary>The number of instances the last <see cref="SetInstances"/> gave the batch; 0 in a new one.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The batch is disposed.</exception>
    public int Count
    {
        get
        {
            ThrowIfUnusable("RetainedBatch2D.Count");
            return _count;
        }
    }

    /// <summary>
    /// The smallest rectangle in batch space that holds the flipped and transformed quad of every instance, those without an
    /// area included; <c>default</c>, which is empty, when there is no instance.
    /// </summary>
    /// <value>
    /// The bounds of the instances as they are now, rounded to <see cref="float"/>. Its size is infinite when the instances
    /// lie further apart than a <see cref="float"/> can say: nothing in such a batch is ever visible.
    /// </value>
    /// <remarks>
    /// Worked out from all instances at the first read after a <see cref="SetInstances"/> or <see cref="SetInstance"/>,
    /// whatever that changed, and then kept, so many edits in a row cost one pass.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The batch is disposed.</exception>
    public Rect2D LocalBounds
    {
        get
        {
            ThrowIfUnusable("RetainedBatch2D.LocalBounds");
            if (_boundsAreStale)
            {
                _localBounds = Union(Instances);
                _boundsAreStale = false;
            }

            return _localBounds;
        }
    }

    /// <summary>
    /// Whether instances have changed since <see cref="Renderer2D.Record"/> last uploaded the batch, or a recovery of the
    /// device has discarded what was uploaded. A failed upload leaves it <see langword="true"/>. <see langword="false"/>
    /// while there is no instance: a new batch and one set to no instances have nothing to upload.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The batch is disposed.</exception>
    public bool IsDirty
    {
        get
        {
            ThrowIfUnusable("RetainedBatch2D.IsDirty");
            return _dirtyEnd > _dirtyStart;
        }
    }

    /// <summary>
    /// The batch's entry in the list of its renderer. It is in none before it's added, once the batch is disposed, and
    /// if no renderer made the batch.
    /// </summary>
    internal LinkedListNode<RetainedBatch2D> Node { get; }

    /// <summary>
    /// The buffer that holds the uploaded instances. The null handle before <see cref="CreateBuffer"/>, after
    /// <see cref="ForgetBuffer"/> and once the batch is disposed. Checks nothing.
    /// </summary>
    internal BufferHandle Buffer { get; private set; }

    /// <summary>Whether <see cref="Dispose"/> has run. Checks nothing.</summary>
    internal bool IsDisposed => _instances == null;

    /// <summary>The instances as the GPU is to read them, valid until the next change of the batch. Checks nothing.</summary>
    internal ReadOnlySpan<SpriteInstance> Instances =>
        // Sound: the first _count instances of the live block are written; a disposed batch has none.
        new(_instances, _count);

    /// <summary>
    /// The instances that have changed since the last <see cref="MarkUploaded"/>: the place of the first one and their number,
    /// 0 for none. Instances between two changed ones count too. Checks nothing.
    /// </summary>
    internal (int First, int Count) Dirty => (_dirtyStart, _dirtyEnd - _dirtyStart);

    /// <summary>Whether the bounds are to be worked out again at the next read, for tests. Checks nothing.</summary>
    internal bool AreBoundsStale => _boundsAreStale;

    /// <summary>
    /// Replaces all instances with copies of <paramref name="instances"/> and sets <see cref="Count"/>. The whole batch then
    /// counts as changed, whether the instances differ from the old ones or not.
    /// </summary>
    /// <param name="instances">
    /// The new instances in batch space, in the order they are drawn, at most <see cref="Capacity"/>. None empties the batch.
    /// The class remarks list the fields that count.
    /// </param>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The batch is disposed.</exception>
    /// <exception cref="ArgumentException">
    /// There are more instances than <see cref="Capacity"/>. Or the bounds of an instance's transformed quad or its texture
    /// coordinates aren't finite, because of a NaN, an infinity or numbers too large for a <see cref="float"/>: the message
    /// names the first such instance by its place. The batch is unchanged.
    /// </exception>
    public void SetInstances(ReadOnlySpan<Sprite2D> instances)
    {
        ThrowIfUnusable("RetainedBatch2D.SetInstances");
        if (instances.Length > _capacity)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"The batch can't hold {instances.Length} instances: its Capacity is {_capacity}."),
                nameof(instances));
        }

        // All of them before the first is written, so a refused call changes nothing.
        for (int i = 0; i < instances.Length; i++)
        {
            if (!IsFinite(SpriteInstance.Create(instances[i], 0)))
            {
                ThrowNotFinite(i, nameof(instances));
            }
        }

        for (int i = 0; i < instances.Length; i++)
        {
            // Sound: the live block has room for _capacity instances, which the check above keeps i below.
            _instances[i] = SpriteInstance.Create(instances[i], 0);
        }

        _count = instances.Length;
        (_dirtyStart, _dirtyEnd) = (0, _count);
        _boundsAreStale = true;
    }

    /// <summary>Replaces one instance with a copy of <paramref name="instance"/>, which then counts as changed.</summary>
    /// <param name="index">Its place, from 0 to <see cref="Count"/> - 1.</param>
    /// <param name="instance">The new instance in batch space. The class remarks list the fields that count.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The batch is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="index"/> is negative, or <see cref="Count"/> or more. The batch is unchanged.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The bounds of the instance's transformed quad or its texture coordinates aren't finite, as for
    /// <see cref="SetInstances"/>. The message names <paramref name="index"/>; the batch is unchanged.
    /// </exception>
    public void SetInstance(int index, in Sprite2D instance)
    {
        ThrowIfUnusable("RetainedBatch2D.SetInstance");
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _count);
        var changed = SpriteInstance.Create(instance, 0);
        if (!IsFinite(changed))
        {
            ThrowNotFinite(index, nameof(instance));
        }

        // Sound: index is below _count, and the live block holds that many instances.
        _instances[index] = changed;
        (_dirtyStart, _dirtyEnd) = IsDirty ? (Math.Min(_dirtyStart, index), Math.Max(_dirtyEnd, index + 1)) : (index, index + 1);
        _boundsAreStale = true;
    }

    /// <summary>
    /// Frees the batch's memory and destroys its GPU buffer. Later calls do nothing; every other member then throws.
    /// </summary>
    /// <remarks>
    /// A frame that already draws the batch may still use the buffer: the device keeps it until that frame has completed.
    /// Works on a lost device, and while another resource owner is called in its recovery.
    /// </remarks>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the creating thread, even when the batch is already disposed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device was disposed first. The batch is disposed all the same.</exception>
    /// <exception cref="OutOfMemoryException">
    /// The device had no memory to queue the destruction of the buffer. The batch is disposed all the same, but its buffer
    /// stays until the device is disposed, which reports it as a leak.
    /// </exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("RetainedBatch2D.Dispose");
        if (IsDisposed)
        {
            return;
        }

        // Before the two calls that can throw, so a later call frees and destroys nothing again.
        SpriteInstance* instances = _instances;
        BufferHandle buffer = Buffer;
        _instances = null;
        _count = 0;
        Buffer = default;
        Node.List?.Remove(Node);
        try
        {
            _allocator.Free(instances);
        }
        finally
        {
            if (!buffer.IsNull)
            {
                _device!.Destroy(buffer);
            }
        }
    }

    /// <summary>Makes the buffer, with room for <see cref="Capacity"/> instances. The batch has none.</summary>
    /// <param name="device">The device to make it on, which then has to outlive the batch. Not owned.</param>
    /// <returns>Success; or the device's error, unchanged, with the batch as it was.</returns>
    internal Result CreateBuffer(GraphicsDevice device)
    {
        Result<BufferHandle> made = device.CreateBuffer(new BufferDescription
        {
            Size = (long)_capacity * SpriteInstance.Size,
            Usage = BufferUsage.Vertex | BufferUsage.CopyDestination,
            Memory = MemoryIntent.GpuOnly,
            DebugName = _debugName,
        });
        if (!made.TryGetValue(out BufferHandle buffer))
        {
            return made.Error;
        }

        (_device, Buffer) = (device, buffer);
        return Result.Success;
    }

    /// <summary>
    /// Forgets the buffer without a call to the device, which has discarded it. All instances then count as changed.
    /// </summary>
    internal void ForgetBuffer()
    {
        Buffer = default;
        (_dirtyStart, _dirtyEnd) = (0, _count);
    }

    /// <summary>Notes that every instance has been uploaded as it is now. Checks nothing.</summary>
    internal void MarkUploaded() => (_dirtyStart, _dirtyEnd) = (0, 0);

    // The smallest and largest coordinates of an instance's four corners.
    private static (Vector2 Min, Vector2 Max) Corners(in SpriteInstance instance)
    {
        Vector2 first = instance.Row2;
        Vector2 right = first + instance.Row0;
        Vector2 below = first + instance.Row1;
        Vector2 last = right + instance.Row1;
        return (Vector2.Min(Vector2.Min(first, right), Vector2.Min(below, last)), Vector2.Max(Vector2.Max(first, right), Vector2.Max(below, last)));
    }

    // The rule by which a view culls a sprite, on the bounds, and the texture coordinates. A NaN or an infinity in any corner
    // reaches the size, because Min and Max pass a NaN on.
    private static bool IsFinite(in SpriteInstance instance)
    {
        (Vector2 min, Vector2 max) = Corners(instance);
        Vector2 size = max - min;
        return float.IsFinite(size.X) && float.IsFinite(size.Y)
            && float.IsFinite(instance.Uv.X) && float.IsFinite(instance.Uv.Y) && float.IsFinite(instance.Uv.Z) && float.IsFinite(instance.Uv.W);
    }

    private static Rect2D Union(ReadOnlySpan<SpriteInstance> instances)
    {
        if (instances.IsEmpty)
        {
            return default;
        }

        (Vector2 min, Vector2 max) = Corners(instances[0]);
        foreach (ref readonly SpriteInstance instance in instances[1..])
        {
            (Vector2 instanceMin, Vector2 instanceMax) = Corners(instance);
            min = Vector2.Min(min, instanceMin);
            max = Vector2.Max(max, instanceMax);
        }

        return Rect2D.FromMinMax(min, max);
    }

    [DoesNotReturn]
    private static void ThrowNotFinite(int index, string paramName) => throw new ArgumentException(
        string.Create(
            CultureInfo.InvariantCulture,
            $"Instance {index} isn't finite: its transformed quad or its texture coordinates hold a NaN, an infinity or a number too large for a float."),
        paramName);

    /// <summary>Makes the thread check and then the disposal check of every member, for a call that takes the batch.</summary>
    /// <param name="apiName">The member being called, named in the first exception.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the creating thread.</exception>
    /// <exception cref="ObjectDisposedException">The batch is disposed.</exception>
    internal void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
    }
}
