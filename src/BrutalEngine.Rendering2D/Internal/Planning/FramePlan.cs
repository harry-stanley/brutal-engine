using System;
using System.Globalization;
using System.Numerics;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>
/// What a frame's views draw, ready to be recorded: the views in drawing order, each with its camera, its sorted packet
/// indices and its batches (docs/design/rendering2d.md, sections 4 and 6). Pure CPU work with no device call.
/// </summary>
/// <remarks>
/// <para>
/// The planner's plan of one view lives in the scratch only until the next one, so each view's indices and batches are
/// copied into storage of the frame's: room for the most sprites a frame may draw, taken with the plan, and for batches,
/// which grows when a frame needs more. A retained draw takes a batch and no room for a sprite.
/// </para>
/// <para>
/// After a <see cref="Plan"/> or <see cref="PlanView"/> that failed there is no plan, as after <see cref="Clear"/>:
/// <see cref="Count"/> is 0. Only a <see cref="PlanView"/> of a place that has no view leaves the plan as it is.
/// </para>
/// <para>
/// Not thread-safe: the renderer's owner thread is the only caller. All unmanaged memory comes from the allocator given to
/// the constructor, which the plan doesn't own. Only the constructor allocates managed memory, apart from the exception
/// when a member throws; growth is unmanaged.
/// </para>
/// </remarks>
internal sealed unsafe class FramePlan : IDisposable
{
    private readonly INativeAllocator _allocator;
    private readonly SpritePlanScratch _scratch;
    private readonly int _maxInstances;

    // The views in the order they were given, and for each place in drawing order the index of its view.
    private readonly PlannedView[] _views;
    private readonly int[] _places;

    // The modes of the last Plan, for PlanView.
    private readonly LayerSortMode[] _layerModes = new LayerSortMode[RenderLayer.Count];

    // Room for _maxInstances packet indices and _batchCapacity batches. The views' parts follow each other in drawing order
    // without gaps, InstanceCount indices and _batchCount batches in all.
    private uint* _order;
    private SpriteBatch* _batches;
    private int _batchCapacity;
    private int _batchCount;

    /// <summary>Allocates the memory for a frame, its planner's included.</summary>
    /// <param name="allocator">Source of the unmanaged memory. Not owned; must outlive the plan.</param>
    /// <param name="maxViews"><see cref="Renderer2DOptions.MaxViews"/>, checked by the caller.</param>
    /// <param name="maxInstances"><see cref="Renderer2DOptions.MaxInstancesPerFrame"/>, checked by the caller.</param>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the memory. Nothing stays allocated.</exception>
    public FramePlan(INativeAllocator allocator, int maxViews, int maxInstances)
    {
        _allocator = allocator;
        _maxInstances = maxInstances;
        _views = new PlannedView[maxViews];
        _places = new int[maxViews];
        _scratch = new SpritePlanScratch(allocator, maxInstances);
        try
        {
            _order = (uint*)allocator.Allocate((nuint)maxInstances * sizeof(uint), SpritePlanScratch.BlockAlignment);
            _batches = AllocateBatches(SpritePlanScratch.InitialBatchCapacity);
            _batchCapacity = SpritePlanScratch.InitialBatchCapacity;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>The number of planned views; 0 also when there is no plan.</summary>
    public int Count { get; private set; }

    /// <summary>The number of sprites all views draw together, at most the maximum given to the constructor.</summary>
    public int InstanceCount { get; private set; }

    /// <summary>Returns a planned view.</summary>
    /// <param name="place">Its place in drawing order, from 0 to <see cref="Count"/> - 1.</param>
    /// <returns>The view, valid until the plan changes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="place"/> has no view.</exception>
    public ref readonly PlannedView this[int place]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(place);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(place, Count);
            return ref _views[_places[place]];
        }
    }

    /// <summary>Returns which of the views given to <see cref="Plan"/> is drawn at a place.</summary>
    /// <param name="place">Its place in drawing order, from 0 to <see cref="Count"/> - 1.</param>
    /// <returns>The view's index in the span.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="place"/> has no view.</exception>
    public int IndexOf(int place)
    {
        _ = this[place];
        return _places[place];
    }

    /// <summary>Plans a frame's views in place of the last plan.</summary>
    /// <param name="views">
    /// The views. They are drawn by <see cref="RenderView2D.Order"/>, equal ones in the order they are given in.
    /// </param>
    /// <param name="sizes">The size of each view's target, by the view's index in <paramref name="views"/>.</param>
    /// <param name="layerModes">Each layer's sort mode, by <see cref="RenderLayer.Value"/>: 64 modes. They are copied.</param>
    /// <remarks>
    /// Every view is checked before the first is planned, in the order given, so the first invalid one of
    /// <paramref name="views"/> is the one an exception names, wherever it is drawn. The views share the texture and
    /// material slots of section 3, given in drawing order. A view with no pixel is kept, with nothing to draw.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">
    /// The plan or a view's packet is disposed. Or the batch of a retained draw, drawn or not, has been since it was added: the
    /// message names the view, the packet and the draw, as for a stale material.
    /// </exception>
    /// <exception cref="WrongThreadException">A view's packet belongs to another thread.</exception>
    /// <exception cref="InvalidOperationException">
    /// There are more views than <see cref="Renderer2DOptions.MaxViews"/>, or together they draw more sprites than
    /// <see cref="Renderer2DOptions.MaxInstancesPerFrame"/>; culled sprites, those of other layers and retained draws don't
    /// count. The message names the option.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// A view has no packet or no target, or <see cref="Camera2D.ComputeView"/> refuses its camera, viewport or size: its
    /// exception is then the inner one. The message starts with the view, as "views[2]: ". Or <paramref name="sizes"/> or
    /// <paramref name="layerModes"/> has the wrong length.
    /// </exception>
    /// <exception cref="StaleHandleException">
    /// An entry of a view's packet, drawn or not, has a material other than the built-in one: nothing issues others yet. The
    /// message names the first view that has the packet, the packet and the entry. Each packet is checked once, its sprites
    /// before its retained draws.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the memory to grow.</exception>
    public void Plan(ReadOnlySpan<RenderView2D> views, ReadOnlySpan<TargetSize> sizes, ReadOnlySpan<LayerSortMode> layerModes)
    {
        ObjectDisposedException.ThrowIf(_order == null, this);
        Clear();
        if (views.Length > _views.Length)
        {
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture, $"A frame can't have {views.Length} views: Renderer2DOptions.MaxViews is {_views.Length}."));
        }

        if (sizes.Length != views.Length)
        {
            throw new ArgumentException("There must be one target size per view.", nameof(sizes));
        }

        if (layerModes.Length != RenderLayer.Count)
        {
            throw new ArgumentException("There must be one sort mode per render layer (64).", nameof(layerModes));
        }

        layerModes.CopyTo(_layerModes);
        try
        {
            for (int i = 0; i < views.Length; i++)
            {
                _views[i].View = views[i];
                _views[i].Camera = Check(views[i], i, sizes[i]);

                // Once for each packet. An earlier view that shares it has passed.
                bool isChecked = false;
                for (int earlier = 0; earlier < i && !isChecked; earlier++)
                {
                    isChecked = ReferenceEquals(views[earlier].Packet, views[i].Packet);
                }

                if (!isChecked)
                {
                    CheckEntries(views[i].Packet, i);
                }

                // Only past views with a higher order, so views with equal orders keep the order they were given in.
                int place = i;
                for (; place > 0 && _views[_places[place - 1]].View.Order > views[i].Order; place--)
                {
                    _places[place] = _places[place - 1];
                }

                _places[place] = i;
            }

            Count = views.Length;
            _scratch.BeginFrame();
            for (int place = 0; place < Count; place++)
            {
                Store(place, RunPlanner(place));
            }
        }
        catch
        {
            Clear();
            throw;
        }
    }

    /// <summary>
    /// Plans one view again for a new size of its target: afterwards its plan is what a new <see cref="Plan"/> of all views
    /// with that size would give it. The other views keep their indices and batches.
    /// </summary>
    /// <param name="place">The view's place in drawing order.</param>
    /// <param name="size">The new size of its target.</param>
    /// <remarks>
    /// It reads the packet as it is now, and the layers' sort modes as <see cref="Plan"/> got them. The views before it are
    /// run through the planner once more, because the view's sort depends on the slots they took: when every view has a new
    /// size, <see cref="Plan"/> is cheaper. Storage of the views after it moves when the view draws more or less than
    /// before, so every span read from the plan is invalid afterwards. Only this view's entries are checked for stale
    /// materials: when the packet of a view before it has got one since, a new <see cref="Plan"/> would throw and this
    /// doesn't, but that view's <see cref="PlannedView.PacketVersion"/> shows the change.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="place"/> has no view. The plan stays as it is.</exception>
    /// <exception cref="ObjectDisposedException">
    /// The packet of this view or of one before it is disposed. Or the batch of a retained draw is: for this view as for
    /// <see cref="Plan"/>; for one before it only when the draw's layer is drawn, and the message doesn't name the draw.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The views would draw more sprites than <see cref="Renderer2DOptions.MaxInstancesPerFrame"/> together.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <see cref="Camera2D.ComputeView"/> refuses the size. The message names the view by its index in the last
    /// <see cref="Plan"/>.
    /// </exception>
    /// <exception cref="StaleHandleException">As for <see cref="Plan"/>, in this view's packet.</exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the memory to grow.</exception>
    public void PlanView(int place, TargetSize size)
    {
        // Throws for a place without a view, with the plan as it was.
        _ = this[place];
        try
        {
            ref PlannedView view = ref _views[_places[place]];
            view.Camera = Check(view.View, _places[place], size);
            CheckEntries(view.View.Packet, _places[place]);

            // The slots as a new Plan would have them when it comes to this view.
            _scratch.BeginFrame();
            for (int earlier = 0; earlier < place; earlier++)
            {
                _ = RunPlanner(earlier);
            }

            Store(place, RunPlanner(place));
        }
        catch
        {
            Clear();
            throw;
        }
    }

    /// <summary>Returns what a view draws.</summary>
    /// <param name="place">The view's place in drawing order.</param>
    /// <returns>
    /// Its indices and batches in the plan's storage, over the entries its packet holds now: valid until the plan or the
    /// packet changes. The caller compares <see cref="PlannedView.PacketVersion"/> first.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="place"/> has no view.</exception>
    /// <exception cref="ObjectDisposedException">The view's packet is disposed.</exception>
    public SpritePlan GetPlan(int place)
    {
        ref readonly PlannedView view = ref this[place];

        // Sound: both blocks are live while there is a plan, and a view's part of each is inside it and written.
        return new SpritePlan(
            view.View.Packet.Sprites,
            new ReadOnlySpan<uint>(_order + view.FirstInstance, view.InstanceCount),
            new ReadOnlySpan<SpriteBatch>(_batches + view.FirstBatch, view.BatchCount),
            VirtualPixelsPerUnit(view.View.Camera));
    }

    /// <summary>Forgets the plan and lets go of its packets. Keeps the memory.</summary>
    public void Clear()
    {
        // All of them: a Plan that failed may have written views it never counted.
        Array.Clear(_views);
        Count = 0;
        InstanceCount = 0;
        _batchCount = 0;
    }

    /// <summary>Forgets the plan and frees the memory. Later calls do nothing.</summary>
    public void Dispose()
    {
        Clear();

        // The allocator ignores the null pointers of a failed constructor or an earlier call.
        _scratch.Dispose();
        _allocator.Free(_order);
        _allocator.Free(_batches);
        _order = null;
        _batches = null;
        _batchCapacity = 0;
    }

    // Checks one view and computes its camera. The exceptions name the view by its index in Plan's span.
    private static CameraView2D Check(in RenderView2D view, int index, TargetSize size)
    {
        if (view.Packet is null || !view.Target.IsSwapchain)
        {
            string missing = view.Packet is null ? "packet" : "target";
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"views[{index}]: it has no {missing}."));
        }

        try
        {
            return view.Camera.ComputeView(size.Width, size.Height, view.Viewport);
        }
        catch (ArgumentException e)
        {
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"views[{index}]: {e.Message}"), e);
        }
    }

    // Throws for the first sprite whose material isn't the built-in one, then for the first retained draw with such a material
    // or a disposed batch, naming the first view that has the packet.
    private static void CheckEntries(FramePacket2D packet, int index)
    {
        ReadOnlySpan<Sprite2D> sprites = packet.Sprites;
        for (int i = 0; i < sprites.Length; i++)
        {
            if (!sprites[i].Material.IsDefault)
            {
                throw new StaleHandleException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"views[{index}]: entry {i} of packet '{packet.Name}' has the stale material {sprites[i].Material}."));
            }
        }

        ReadOnlySpan<RetainedEntry> retained = packet.Retained;
        for (int i = 0; i < retained.Length; i++)
        {
            if (retained[i].Batch.IsDisposed)
            {
                throw new ObjectDisposedException(typeof(RetainedBatch2D).FullName, string.Create(
                    CultureInfo.InvariantCulture, $"views[{index}]: the batch of retained draw {i} of packet '{packet.Name}' is disposed."));
            }

            if (!retained[i].Draw.Material.IsDefault)
            {
                throw new StaleHandleException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"views[{index}]: retained draw {i} of packet '{packet.Name}' has the stale material {retained[i].Draw.Material}."));
            }
        }
    }

    // Plans one view into the scratch, where the next call overwrites it.
    private SpritePlan RunPlanner(int place)
    {
        ref readonly PlannedView view = ref _views[_places[place]];
        return SpritePlanner.Plan(
            view.View.Packet.Sprites, view.Camera.VisibleBounds, VirtualPixelsPerUnit(view.View.Camera), _layerModes, _scratch, view.View.Layers, view.View.Packet.Retained);
    }

    // Copies a view's plan out of the scratch, in place of what the view had, and moves the parts of the views after it.
    private void Store(int place, in SpritePlan plan)
    {
        ref PlannedView view = ref _views[_places[place]];
        long instances = (long)InstanceCount - view.InstanceCount + plan.Order.Length;
        if (instances > _maxInstances)
        {
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"The frame's views draw more sprites together than Renderer2DOptions.MaxInstancesPerFrame, which is {_maxInstances}."));
        }

        // Retained draws have no limit of their own but their packet's, and 256 views can share one: past what an int holds,
        // this throws rather than wraps.
        int batches = checked(_batchCount - view.BatchCount + plan.Batches.Length);
        EnsureBatchCapacity(batches);

        // Sound: both blocks are live, with room for _maxInstances indices and _batchCapacity batches.
        Replace(new Span<uint>(_order, _maxInstances), InstanceCount, view.FirstInstance, view.InstanceCount, plan.Order);
        Replace(new Span<SpriteBatch>(_batches, _batchCapacity), _batchCount, view.FirstBatch, view.BatchCount, plan.Batches);
        int moreInstances = plan.Order.Length - view.InstanceCount;
        int moreBatches = plan.Batches.Length - view.BatchCount;
        for (int later = place + 1; later < Count; later++)
        {
            _views[_places[later]].FirstInstance += moreInstances;
            _views[_places[later]].FirstBatch += moreBatches;
        }

        view.PacketVersion = view.View.Packet.Version;
        (view.InstanceCount, view.BatchCount) = (plan.Order.Length, plan.Batches.Length);
        (InstanceCount, _batchCount) = ((int)instances, batches);
    }

    // Puts items in the place of the count ones from first on, and moves the used ones behind them up or down to fit.
    private static void Replace<T>(Span<T> storage, int used, int first, int count, ReadOnlySpan<T> items)
        where T : unmanaged
    {
        storage[(first + count)..used].CopyTo(storage[(first + items.Length)..]);
        items.CopyTo(storage[first..]);
    }

    private void EnsureBatchCapacity(int batches)
    {
        if (batches <= _batchCapacity)
        {
            return;
        }

        // The next power of two, or all an int holds. The new block first, so a throwing allocator leaves the old one.
        int capacity = (int)Math.Min(BitOperations.RoundUpToPowerOf2((uint)batches), int.MaxValue);
        SpriteBatch* larger = AllocateBatches(capacity);

        // Sound: both blocks are live and separate, the first _batchCount batches of the old one are written, and the new
        // one is larger.
        new ReadOnlySpan<SpriteBatch>(_batches, _batchCount).CopyTo(new Span<SpriteBatch>(larger, capacity));
        _allocator.Free(_batches);
        _batches = larger;
        _batchCapacity = capacity;
    }

    // What the planner's snapping and culling take: 0 outside PixelPerfect.
    private static double VirtualPixelsPerUnit(in Camera2D camera) =>
        camera.Scaling == CameraScaling.PixelPerfect ? (double)camera.PixelsPerUnit * camera.Zoom : 0.0;

    private SpriteBatch* AllocateBatches(int capacity) =>
        (SpriteBatch*)_allocator.Allocate((nuint)capacity * (nuint)sizeof(SpriteBatch), SpritePlanScratch.BlockAlignment);
}
