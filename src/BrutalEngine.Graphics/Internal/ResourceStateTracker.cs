using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Internal;

/// <summary>
/// The state each buffer and texture subresource is in, by backend id, across passes and frames, and the transitions a
/// pass's uses need (docs/design/graphics.md section 10, "Barrier insertion is hidden").
/// </summary>
/// <remarks>
/// <para>
/// <b>States.</b> A buffer holds a set of states (it has no layout, so a pass may use it as a vertex buffer and a uniform
/// buffer at once, or copy within it); a texture subresource (one mip level of one layer) holds exactly one. Shader
/// states carry the stages that used them, one stage set per buffer or subresource. A new resource is
/// <see cref="ResourceState.Undefined"/> (the empty set).
/// </para>
/// <para>
/// <b>Rule.</b> A pass collects its uses with <see cref="Need"/>; <see cref="EndPass"/> compares each resource's needed
/// set with its current set. When the current set is empty, either set holds a write
/// (<see cref="ResourceState.CopyDestination"/>, <see cref="ResourceState.StorageReadWrite"/>,
/// <see cref="ResourceState.ColorTarget"/>, <see cref="ResourceState.DepthReadWrite"/>, <see cref="ResourceState.Present"/>),
/// or a texture's state changes (a layout change), there is one transition from each current state (or from
/// <see cref="ResourceState.Undefined"/>) to each needed state, leaving out a read state to itself whose stages are
/// already covered, and the needed set becomes current. Otherwise only reads follow reads: each needed state not yet
/// current, or a shader state whose stages widen, gets one transition from the lowest current state, and the sets and
/// stages merge; when nothing is new, there is no transition. Write-after-write therefore always transitions, and
/// repeated reads in one state never do.
/// </para>
/// <para>
/// <b>Textures.</b> State is tracked per subresource. A texture used whole in one state gives one transition for the
/// whole range; otherwise each mip level gives one transition per run of layers in the same states, and runs that match
/// the previous mip level's are folded into it. A pass that needs one subresource in two states can't be expressed:
/// <see cref="Need"/> reports it.
/// </para>
/// <para>
/// <b>Frames.</b> Changes are working state until <see cref="Commit"/>: a plan that throws commits nothing, so the
/// tracked states stay where the last submitted frame left them. Buffers registered with <see cref="AddBuffer"/> keep
/// their state across frames; any other buffer id (staging blocks, the upload ring, transient allocations) is added
/// when first used and dropped by <see cref="EndFrame"/>, so its state never outlives its frame. Textures must be
/// registered with <see cref="AddTexture"/>. A texture the open frame uses as a transient render target
/// (<see cref="AddTransientTexture"/>) starts each plan of that frame <see cref="ResourceState.Undefined"/>, whatever
/// the frame before left it in.
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread only. Nothing allocates once the tables and lists have grown to the most a
/// frame has needed, except <see cref="AddTexture"/>'s state array and the exceptions.
/// </para>
/// </remarks>
internal sealed class ResourceStateTracker
{
    private const int WriteStates = (1 << (int)ResourceState.CopyDestination) | (1 << (int)ResourceState.StorageReadWrite)
        | (1 << (int)ResourceState.ColorTarget) | (1 << (int)ResourceState.DepthReadWrite) | (1 << (int)ResourceState.Present);

    private const int ShaderStates = (1 << (int)ResourceState.UniformRead) | (1 << (int)ResourceState.StorageRead)
        | (1 << (int)ResourceState.StorageReadWrite) | (1 << (int)ResourceState.SampledRead);

    private readonly IdTable<BufferEntry> _buffers = new();
    private readonly IdTable<TextureEntry> _textures = new();
    private ResourceTransition[] _transitions = new ResourceTransition[16];
    private int _transitionCount;
    private Touch[] _passTouched = new Touch[16];
    private int _passTouchedCount;
    private Touch[] _frameTouched = new Touch[16];
    private int _frameTouchedCount;
    private ulong[] _transients = new ulong[16];
    private int _transientCount;
    private ulong[] _transientTextures = new ulong[16];
    private int _transientTextureCount;
    private long _pass;
    private long _frame;

    /// <summary>Makes room for one more buffer or texture, so the next add can't fail for the table.</summary>
    /// <param name="isTexture">Whether the room is for a texture.</param>
    /// <exception cref="OutOfMemoryException">The table couldn't grow; it keeps its entries.</exception>
    internal void Reserve(bool isTexture)
    {
        if (isTexture)
        {
            _textures.EnsureRoom(1);
        }
        else
        {
            _buffers.EnsureRoom(1);
        }
    }

    /// <summary>Registers a buffer whose state carries across frames, starting <see cref="ResourceState.Undefined"/>.</summary>
    /// <param name="buffer">The buffer's backend id: non-zero.</param>
    /// <exception cref="OutOfMemoryException">The table couldn't grow (no room was reserved).</exception>
    internal void AddBuffer(ulong buffer) => _buffers.GetOrAdd(buffer, out _) = new BufferEntry { Persistent = true };

    /// <summary>Registers a texture, every subresource starting <see cref="ResourceState.Undefined"/>.</summary>
    /// <param name="texture">The texture's backend id: non-zero.</param>
    /// <param name="mipLevels">Its mip levels: at least 1.</param>
    /// <param name="arrayLayers">Its array layers: at least 1.</param>
    /// <param name="name">Its debug name, for error messages.</param>
    /// <exception cref="OutOfMemoryException">The state array or the table couldn't be allocated; nothing changed.</exception>
    internal void AddTexture(ulong texture, int mipLevels, int arrayLayers, string? name)
    {
        var units = new Unit[checked(mipLevels * arrayLayers)];
        _textures.GetOrAdd(texture, out _) = new TextureEntry { Units = units, Layers = arrayLayers, Name = name };
    }

    /// <summary>Drops a buffer's or texture's state; nothing happens for an id that has none.</summary>
    /// <param name="isTexture">Whether <paramref name="id"/> is a texture id.</param>
    /// <param name="id">The backend id.</param>
    internal void Remove(bool isTexture, ulong id) => _ = isTexture ? _textures.Remove(id) : _buffers.Remove(id);

    /// <summary>Drops every state, for a device recovery.</summary>
    internal void Clear()
    {
        _buffers.Clear();
        _textures.Clear();
        (_passTouchedCount, _frameTouchedCount, _transientCount, _transitionCount, _transientTextureCount) = (0, 0, 0, 0, 0);
    }

    /// <summary>
    /// Starts a frame's working state from the committed state, with every texture <see cref="AddTransientTexture"/>
    /// listed since the last <see cref="EndFrame"/> in <see cref="ResourceState.Undefined"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">A listed texture isn't registered (a front-end bug).</exception>
    internal void BeginFrame()
    {
        _frame++;
        _frameTouchedCount = 0;
        for (int i = 0; i < _transientTextureCount; i++)
        {
            Discard(_transientTextures[i]);
            FindTexture(_transientTextures[i]).TransientFrame = _frame;
        }
    }

    /// <summary>Lists a registered texture as a transient render target of the open frame, until <see cref="EndFrame"/>.</summary>
    /// <param name="texture">The texture's backend id.</param>
    /// <exception cref="OutOfMemoryException">The list couldn't grow; nothing changed.</exception>
    /// <remarks>Allocates only when the list grows past the most a frame has had.</remarks>
    internal void AddTransientTexture(ulong texture) => Append(ref _transientTextures, ref _transientTextureCount, texture);

    /// <summary>
    /// Whether a texture is a transient render target of the frame being planned with a subresource in the range that
    /// nothing in the frame used yet: its content there is undefined.
    /// </summary>
    /// <param name="texture">A registered texture's backend id.</param>
    /// <param name="range">A range inside the texture.</param>
    /// <param name="mipLevel">On <see langword="true"/>: the first unused subresource's mip level.</param>
    /// <param name="arrayLayer">On <see langword="true"/>: its layer.</param>
    /// <returns><see langword="true"/> for an unused subresource of a listed texture; <see langword="false"/> otherwise.</returns>
    /// <exception cref="InvalidOperationException">The texture isn't registered (a front-end bug).</exception>
    internal bool TryFindUnusedTransient(ulong texture, SubresourceRange range, out int mipLevel, out int arrayLayer)
    {
        (mipLevel, arrayLayer) = (0, 0);
        ref TextureEntry entry = ref FindTexture(texture);
        if (entry.TransientFrame != _frame)
        {
            return false;
        }

        // BeginFrame made each unit's working state current and empty; an ended pass that used a unit filled it.
        for (int mip = range.BaseMipLevel; mip < range.BaseMipLevel + range.MipLevelCount; mip++)
        {
            for (int layer = range.BaseArrayLayer; layer < range.BaseArrayLayer + range.ArrayLayerCount; layer++)
            {
                if (entry.Units[(mip * entry.Layers) + layer].Working.States == 0)
                {
                    (mipLevel, arrayLayer) = (mip, layer);
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Puts every subresource of a registered texture in <see cref="ResourceState.Undefined"/> for this frame: an acquired swapchain image.</summary>
    /// <param name="texture">The texture's backend id.</param>
    /// <exception cref="InvalidOperationException">The texture isn't registered (a front-end bug).</exception>
    internal void Discard(ulong texture)
    {
        ref TextureEntry entry = ref FindTexture(texture);
        TouchFrame(ref entry.FrameTouched, texture, true);
        foreach (ref Unit unit in entry.Units.AsSpan())
        {
            (unit.Working, unit.WorkingFrame) = (default, _frame);
        }
    }

    /// <summary>Starts collecting a pass's uses.</summary>
    internal void BeginPass()
    {
        _pass++;
        _passTouchedCount = 0;
    }

    /// <summary>Adds a use to the open pass.</summary>
    /// <param name="use">The use: a shader state's stages aren't <see cref="ShaderStages.None"/>; a texture range lies inside the texture.</param>
    /// <param name="held">On <see langword="false"/>: the state the pass already needs the subresource in.</param>
    /// <param name="mipLevel">On <see langword="false"/>: the subresource's mip level.</param>
    /// <param name="arrayLayer">On <see langword="false"/>: the subresource's layer.</param>
    /// <returns>
    /// <see langword="false"/> when the pass already needs a subresource of the range in another state, which one barrier
    /// can't give it; the pass's uses are then incomplete and the plan must stop.
    /// </returns>
    /// <exception cref="InvalidOperationException">The use's texture isn't registered (a front-end bug).</exception>
    internal bool Need(in ResourceUse use, out ResourceState held, out int mipLevel, out int arrayLayer)
    {
        (held, mipLevel, arrayLayer) = (ResourceState.Undefined, 0, 0);
        Access access = new(1 << (int)use.State, IsShader(use.State) ? use.Stages : ShaderStages.None);
        if (!use.IsTexture)
        {
            ref BufferEntry buffer = ref _buffers.GetOrAdd(use.Resource, out bool added);
            if (added)
            {
                Append(ref _transients, ref _transientCount, use.Resource);
            }

            if (buffer.Unit.NeedPass != _pass)
            {
                Append(ref _passTouched, ref _passTouchedCount, new Touch(use.Resource, false));
            }

            Merge(ref buffer.Unit, access);
            return true;
        }

        ref TextureEntry texture = ref FindTexture(use.Resource);
        SubresourceRange range = use.Range;
        Debug.Assert(range.BaseMipLevel >= 0 && range.MipLevelCount > 0 && (range.BaseMipLevel + range.MipLevelCount) * texture.Layers <= texture.Units.Length
            && range.BaseArrayLayer >= 0 && range.ArrayLayerCount > 0 && range.BaseArrayLayer + range.ArrayLayerCount <= texture.Layers, "The range lies outside the texture.");
        for (int mip = range.BaseMipLevel; mip < range.BaseMipLevel + range.MipLevelCount; mip++)
        {
            for (int layer = range.BaseArrayLayer; layer < range.BaseArrayLayer + range.ArrayLayerCount; layer++)
            {
                ref Unit unit = ref texture.Units[(mip * texture.Layers) + layer];
                if (unit.NeedPass == _pass && unit.Need.States != access.States)
                {
                    (held, mipLevel, arrayLayer) = ((ResourceState)BitOperations.TrailingZeroCount(unit.Need.States), mip, layer);
                    return false;
                }
            }
        }

        if (texture.PassTouched != _pass)
        {
            texture.PassTouched = _pass;
            Append(ref _passTouched, ref _passTouchedCount, new Touch(use.Resource, true));
        }

        for (int mip = range.BaseMipLevel; mip < range.BaseMipLevel + range.MipLevelCount; mip++)
        {
            for (int layer = range.BaseArrayLayer; layer < range.BaseArrayLayer + range.ArrayLayerCount; layer++)
            {
                Merge(ref texture.Units[(mip * texture.Layers) + layer], access);
            }
        }

        return true;
    }

    /// <summary>Ends the open pass: computes its transitions and makes its needed states the working states.</summary>
    /// <returns>The transitions, valid until the next <see cref="EndPass"/> or <see cref="Rewrite"/>; empty when none is needed.</returns>
    internal ReadOnlySpan<ResourceTransition> EndPass()
    {
        _transitionCount = 0;
        for (int i = 0; i < _passTouchedCount; i++)
        {
            Touch touch = _passTouched[i];
            if (!touch.IsTexture)
            {
                ref BufferEntry buffer = ref _buffers.Find(touch.Id);
                if (buffer.Unit.WorkingFrame != _frame)
                {
                    Append(ref _frameTouched, ref _frameTouchedCount, touch);
                }

                Transition(ref buffer.Unit, touch.Id, false, default);
                continue;
            }

            ref TextureEntry texture = ref _textures.Find(touch.Id);
            TouchFrame(ref texture.FrameTouched, touch.Id, true);
            for (int mip = 0; mip < texture.Units.Length / texture.Layers; mip++)
            {
                for (int layer = 0; layer < texture.Layers; layer++)
                {
                    ref Unit unit = ref texture.Units[(mip * texture.Layers) + layer];
                    if (unit.NeedPass == _pass)
                    {
                        Transition(ref unit, touch.Id, true, SubresourceRange.Single(mip, layer));
                    }
                }

                FoldMip();
            }
        }

        _passTouchedCount = 0;
        return _transitions.AsSpan(0, _transitionCount);
    }

    /// <summary>
    /// For the upload batch, after its <see cref="EndPass"/>: a copy destination that an earlier copy of the batch already
    /// wrote gets a <see cref="ResourceState.CopyDestination"/>-to-<see cref="ResourceState.CopyDestination"/> transition;
    /// otherwise it is marked written.
    /// </summary>
    /// <param name="destination">A copy's destination use, already needed in the batch: a buffer or one texture subresource.</param>
    /// <returns>The transitions, valid until the next <see cref="EndPass"/> or <see cref="Rewrite"/>; empty for a first write.</returns>
    internal ReadOnlySpan<ResourceTransition> Rewrite(in ResourceUse destination)
    {
        _transitionCount = 0;
        if (!destination.IsTexture)
        {
            RewriteUnit(ref _buffers.Find(destination.Resource).Unit, destination.Resource, false, default);
        }
        else
        {
            // Every upload copy writes exactly one subresource.
            ref TextureEntry texture = ref _textures.Find(destination.Resource);
            SubresourceRange range = destination.Range;
            Debug.Assert(range.MipLevelCount == 1 && range.ArrayLayerCount == 1, "An upload copy writes one subresource.");
            RewriteUnit(ref texture.Units[(range.BaseMipLevel * texture.Layers) + range.BaseArrayLayer], destination.Resource, true, range);
        }

        return _transitions.AsSpan(0, _transitionCount);
    }

    /// <summary>Makes the frame's working states the committed states: the plan succeeded.</summary>
    internal void Commit()
    {
        for (int i = 0; i < _frameTouchedCount; i++)
        {
            Touch touch = _frameTouched[i];
            if (!touch.IsTexture)
            {
                CommitUnit(ref _buffers.Find(touch.Id).Unit);
                continue;
            }

            foreach (ref Unit unit in _textures.Find(touch.Id).Units.AsSpan())
            {
                CommitUnit(ref unit);
            }
        }

        _frameTouchedCount = 0;
    }

    /// <summary>
    /// Drops the buffers that weren't registered and were used since the last call, whose state ends with the frame, and
    /// the list of transient render targets.
    /// </summary>
    internal void EndFrame()
    {
        _transientTextureCount = 0;
        for (int i = 0; i < _transientCount; i++)
        {
            ref BufferEntry buffer = ref _buffers.Find(_transients[i]);
            if (!Unsafe.IsNullRef(ref buffer) && !buffer.Persistent)
            {
                _ = _buffers.Remove(_transients[i]);
            }
        }

        _transientCount = 0;
    }

    /// <summary>A registered texture's debug name, for error messages.</summary>
    /// <param name="texture">The texture's backend id.</param>
    /// <returns>The name; <see langword="null"/> when it has none or isn't registered.</returns>
    internal string? NameOf(ulong texture)
    {
        ref TextureEntry entry = ref _textures.Find(texture);
        return Unsafe.IsNullRef(ref entry) ? null : entry.Name;
    }

    /// <summary>The committed state of a buffer or a texture subresource, for tests.</summary>
    /// <param name="isTexture">Whether <paramref name="id"/> is a texture id.</param>
    /// <param name="id">The backend id.</param>
    /// <param name="mipLevel">The texture subresource's mip level.</param>
    /// <param name="arrayLayer">The texture subresource's layer.</param>
    /// <returns>The set of states as bits (<c>1 &lt;&lt; state</c>) and the stages; <see langword="null"/> when the id has no state.</returns>
    internal (int States, ShaderStages Stages)? Committed(bool isTexture, ulong id, int mipLevel = 0, int arrayLayer = 0)
    {
        if (!isTexture)
        {
            ref BufferEntry buffer = ref _buffers.Find(id);
            return Unsafe.IsNullRef(ref buffer) ? null : (buffer.Unit.Committed.States, buffer.Unit.Committed.Stages);
        }

        ref TextureEntry texture = ref _textures.Find(id);
        return Unsafe.IsNullRef(ref texture) ? null : (texture.Units[(mipLevel * texture.Layers) + arrayLayer].Committed.States, texture.Units[(mipLevel * texture.Layers) + arrayLayer].Committed.Stages);
    }

    private static bool IsShader(ResourceState state) => ((1 << (int)state) & ShaderStates) != 0;

    private static void Append<T>(ref T[] array, ref int count, T item)
    {
        if (count == array.Length)
        {
            Array.Resize(ref array, array.Length * 2);
        }

        array[count++] = item;
    }

    private void CommitUnit(ref Unit unit)
    {
        if (unit.WorkingFrame == _frame)
        {
            unit.Committed = unit.Working;
        }
    }

    private ref TextureEntry FindTexture(ulong texture)
    {
        ref TextureEntry entry = ref _textures.Find(texture);
        if (Unsafe.IsNullRef(ref entry))
        {
            throw new InvalidOperationException($"The frame planner has no texture with backend id {texture}.");
        }

        return ref entry;
    }

    private void TouchFrame(ref long stamp, ulong id, bool isTexture)
    {
        if (stamp != _frame)
        {
            stamp = _frame;
            Append(ref _frameTouched, ref _frameTouchedCount, new Touch(id, isTexture));
        }
    }

    private void Merge(ref Unit unit, Access access)
    {
        if (unit.NeedPass != _pass)
        {
            (unit.Need, unit.NeedPass) = (default, _pass);
        }

        unit.Need = new Access(unit.Need.States | access.States, unit.Need.Stages | access.Stages);
    }

    // The rule in the remarks, for one buffer or subresource.
    private void Transition(ref Unit unit, ulong id, bool isTexture, SubresourceRange range)
    {
        Access current = unit.WorkingFrame == _frame ? unit.Working : unit.Committed;
        Access needed = unit.Need;
        bool exclusive = current.States == 0 || ((current.States | needed.States) & WriteStates) != 0 || (isTexture && current.States != needed.States);
        Access next = needed;
        if (!exclusive)
        {
            int added = needed.States & ~current.States;
            ShaderStages widened = needed.Stages & ~current.Stages;
            next = new Access(current.States | needed.States, current.Stages | needed.Stages);
            var before = (ResourceState)BitOperations.TrailingZeroCount(current.States);
            for (int states = needed.States; states != 0; states &= states - 1)
            {
                var after = (ResourceState)BitOperations.TrailingZeroCount(states);
                if (((1 << (int)after) & added) != 0 || (IsShader(after) && widened != ShaderStages.None))
                {
                    Emit(id, isTexture, range, before, current.Stages, after, next.Stages);
                }
            }
        }
        else
        {
            for (int befores = current.States == 0 ? 1 : current.States; befores != 0; befores &= befores - 1)
            {
                var before = (ResourceState)BitOperations.TrailingZeroCount(befores);
                for (int states = needed.States; states != 0; states &= states - 1)
                {
                    var after = (ResourceState)BitOperations.TrailingZeroCount(states);
                    bool covered = before == after && ((1 << (int)after) & WriteStates) == 0 && (needed.Stages & ~current.Stages) == ShaderStages.None;
                    if (!covered)
                    {
                        Emit(id, isTexture, range, before, current.Stages, after, needed.Stages);
                    }
                }
            }
        }

        (unit.Working, unit.WorkingFrame) = (next, _frame);
    }

    private void RewriteUnit(ref Unit unit, ulong id, bool isTexture, SubresourceRange range)
    {
        if (unit.WrittenPass == _pass)
        {
            Emit(id, isTexture, range, ResourceState.CopyDestination, ShaderStages.None, ResourceState.CopyDestination, ShaderStages.None);
        }

        unit.WrittenPass = _pass;
    }

    // Appends a transition, extending the previous one when it is the same transition of the next layer of one mip level.
    private void Emit(ulong id, bool isTexture, SubresourceRange range, ResourceState before, ShaderStages beforeStages, ResourceState after, ShaderStages afterStages)
    {
        var transition = new ResourceTransition
        {
            Resource = id,
            IsTexture = isTexture,
            Before = before,
            After = after,
            BeforeStages = IsShader(before) ? beforeStages : ShaderStages.None,
            AfterStages = IsShader(after) ? afterStages : ShaderStages.None,
            BaseMipLevel = range.BaseMipLevel,
            MipLevelCount = range.MipLevelCount,
            BaseArrayLayer = range.BaseArrayLayer,
            ArrayLayerCount = range.ArrayLayerCount,
        };
        if (isTexture && _transitionCount > 0)
        {
            ref ResourceTransition last = ref _transitions[_transitionCount - 1];
            if (SameExceptRange(last, transition) && last.BaseMipLevel == range.BaseMipLevel && last.MipLevelCount == 1
                && last.BaseArrayLayer + last.ArrayLayerCount == range.BaseArrayLayer)
            {
                last = last with { ArrayLayerCount = last.ArrayLayerCount + 1 };
                return;
            }
        }

        Append(ref _transitions, ref _transitionCount, transition);
    }

    // After a mip level's runs: folds the last transition into the one before when it covers the same layers of the next
    // mip level with the same states.
    private void FoldMip()
    {
        if (_transitionCount < 2)
        {
            return;
        }

        ref ResourceTransition previous = ref _transitions[_transitionCount - 2];
        ResourceTransition last = _transitions[_transitionCount - 1];
        if (last.IsTexture && SameExceptRange(previous, last) && previous.BaseArrayLayer == last.BaseArrayLayer
            && previous.ArrayLayerCount == last.ArrayLayerCount && previous.BaseMipLevel + previous.MipLevelCount == last.BaseMipLevel)
        {
            previous = previous with { MipLevelCount = previous.MipLevelCount + last.MipLevelCount };
            _transitionCount--;
        }
    }

    private static bool SameExceptRange(in ResourceTransition a, in ResourceTransition b) =>
        a.Resource == b.Resource && a.IsTexture == b.IsTexture && a.Before == b.Before && a.After == b.After
        && a.BeforeStages == b.BeforeStages && a.AfterStages == b.AfterStages;

    /// <summary>A set of states as bits (<c>1 &lt;&lt; state</c>) and the stages of its shader states.</summary>
    private readonly record struct Access(int States, ShaderStages Stages);

    /// <summary>A resource touched by the open pass or the frame.</summary>
    private readonly record struct Touch(ulong Id, bool IsTexture);

    /// <summary>One buffer's or subresource's committed, working and needed states, with the stamps that say which are current.</summary>
    private struct Unit
    {
        public Access Committed;
        public Access Working;
        public Access Need;
        public long WorkingFrame;
        public long NeedPass;
        public long WrittenPass;
    }

    private struct BufferEntry
    {
        public Unit Unit;
        public bool Persistent;
    }

    private struct TextureEntry
    {
        public Unit[] Units;
        public int Layers;
        public string? Name;
        public long PassTouched;
        public long FrameTouched;
        public long TransientFrame;
    }
}
