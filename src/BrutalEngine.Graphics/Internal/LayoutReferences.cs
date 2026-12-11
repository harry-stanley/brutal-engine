using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Internal;

/// <summary>
/// Which layouts each live dependent was made from, so a destroyed layout's backend object lives as long as the
/// pipeline layouts, pipelines and persistent bind groups made from it (docs/design/graphics.md section 1, "Dependent
/// objects").
/// </summary>
/// <remarks>
/// <para>
/// A pipeline layout depends on each of its bind group layouts (once per group number that names one), a persistent
/// bind group on its bind group layout, and a pipeline on its pipeline layout. Frame groups aren't recorded: they are
/// used only in the open frame, whose deletion queue already holds any layout destroyed during it. Objects are keyed by
/// kind and backend id, which a backend device never reuses; <see cref="Clear"/> drops everything when the backend
/// device is replaced.
/// </para>
/// <para>
/// A layout has an entry only while it has live dependents. Destroying it then marks it <i>kept</i>
/// (<see cref="TryKeep"/>): its handle is gone, its backend object stays until <see cref="Release"/> drops its last
/// dependent, and the device then queues it for destruction.
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread only. Only <see cref="Reserve"/> and <see cref="TakeKept"/> allocate;
/// <see cref="Add"/> after a matching <see cref="Reserve"/> allocates nothing.
/// </para>
/// </remarks>
internal sealed class LayoutReferences
{
    private readonly Dictionary<(BackendObjectKind Kind, ulong Id), Layout> _layouts = [];
    private readonly Dictionary<(BackendObjectKind Kind, ulong Id), ulong[]> _parents = [];

    /// <summary>Returns the kind of the layouts a dependent kind is made from.</summary>
    /// <param name="dependent">A pipeline layout, bind group or pipeline kind.</param>
    /// <returns>Bind group layout for a pipeline layout or bind group; pipeline layout for a pipeline.</returns>
    public static BackendObjectKind ParentKind(BackendObjectKind dependent) =>
        dependent is BackendObjectKind.PipelineLayout or BackendObjectKind.BindGroup ? BackendObjectKind.BindGroupLayout : BackendObjectKind.PipelineLayout;

    /// <summary>
    /// Makes room so the next <see cref="Add"/> of a dependent made from that many layouts can't fail.
    /// </summary>
    /// <param name="parentCount">The number of layouts the dependent names.</param>
    /// <exception cref="OutOfMemoryException">A table couldn't grow; nothing changed.</exception>
    public void Reserve(int parentCount)
    {
        _ = _layouts.EnsureCapacity(_layouts.Count + parentCount);
        _ = _parents.EnsureCapacity(_parents.Count + 1);
    }

    /// <summary>Records a new dependent and adds one reference to each layout it names.</summary>
    /// <param name="kind">The dependent's kind.</param>
    /// <param name="id">The dependent's backend id.</param>
    /// <param name="parents">
    /// The backend ids of the layouts it names, of <see cref="ParentKind"/>; kept, not copied.
    /// </param>
    public void Add(BackendObjectKind kind, ulong id, ulong[] parents)
    {
        BackendObjectKind parentKind = ParentKind(kind);
        foreach (ulong parent in parents)
        {
            CollectionsMarshal.GetValueRefOrAddDefault(_layouts, (parentKind, parent), out _).Dependents++;
        }

        _parents.Add((kind, id), parents);
    }

    /// <summary>Marks a layout whose handle is being destroyed as kept, if dependents still use it.</summary>
    /// <param name="kind">The layout's kind.</param>
    /// <param name="id">The layout's backend id.</param>
    /// <returns><see langword="true"/> when it has live dependents, so its backend object must stay.</returns>
    public bool TryKeep(BackendObjectKind kind, ulong id)
    {
        ref Layout layout = ref CollectionsMarshal.GetValueRefOrNullRef(_layouts, (kind, id));
        if (Unsafe.IsNullRef(ref layout))
        {
            return false;
        }

        layout.Kept = true;
        return true;
    }

    /// <summary>Removes a destroyed dependent's record.</summary>
    /// <param name="kind">The dependent's kind.</param>
    /// <param name="id">The dependent's backend id.</param>
    /// <param name="parents">The layouts it named, for <see cref="Release"/>; empty when it had no record.</param>
    /// <returns><see langword="true"/> when it had a record.</returns>
    public bool TryTakeParents(BackendObjectKind kind, ulong id, out ulong[] parents)
    {
        if (_parents.Remove((kind, id), out ulong[]? taken))
        {
            parents = taken;
            return true;
        }

        parents = [];
        return false;
    }

    /// <summary>
    /// Whether dropping one reference would free a layout: it is kept, and this is its last dependent.
    /// </summary>
    /// <param name="kind">The layout's kind.</param>
    /// <param name="id">The layout's backend id.</param>
    /// <returns><see langword="true"/> when <see cref="Release"/> would leave nothing using the kept layout.</returns>
    public bool IsLastReference(BackendObjectKind kind, ulong id)
    {
        ref Layout layout = ref CollectionsMarshal.GetValueRefOrNullRef(_layouts, (kind, id));
        return !Unsafe.IsNullRef(ref layout) && layout.Kept && layout.Dependents == 1;
    }

    /// <summary>Drops one reference to a layout; its entry goes with its last reference.</summary>
    /// <param name="kind">The layout's kind.</param>
    /// <param name="id">The layout's backend id; it has an entry (a dependent named it).</param>
    public void Release(BackendObjectKind kind, ulong id)
    {
        ref Layout layout = ref CollectionsMarshal.GetValueRefOrNullRef(_layouts, (kind, id));
        if (--layout.Dependents == 0)
        {
            _ = _layouts.Remove((kind, id));
        }
    }

    /// <summary>Removes every kept layout and every record, for the device's disposal.</summary>
    /// <returns>The kept layouts, pipeline layouts first (they name bind group layouts). Allocates the list.</returns>
    public List<(BackendObjectKind Kind, ulong Id)> TakeKept()
    {
        var kept = new List<(BackendObjectKind Kind, ulong Id)>();
        foreach (((BackendObjectKind Kind, ulong Id) key, Layout layout) in _layouts)
        {
            if (layout.Kept)
            {
                kept.Add(key);
            }
        }

        kept.Sort(static (a, b) => b.Kind.CompareTo(a.Kind));
        Clear();
        return kept;
    }

    /// <summary>
    /// Forgets everything without destroying anything, when the backend device that issued the ids is gone.
    /// </summary>
    public void Clear()
    {
        _layouts.Clear();
        _parents.Clear();
    }

    // Dependents counts the live dependents' references; Kept marks a layout whose handle was destroyed.
    private struct Layout
    {
        public int Dependents;
        public bool Kept;
    }
}
