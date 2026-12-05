using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.World.Queries;

namespace BrutalEngine.World;

/// <summary>
/// Collects what a system touches while its <see cref="ISystem.Configure"/> runs: its queries and its random access
/// (docs/design/world.md, section 7, "Access and conflicts"). Schedules make it; setup work, not frame work.
/// </summary>
/// <remarks>
/// <para>
/// <b>Access set.</b> The union of the terms of the system's queries (<c>Read</c>, <c>OptionalRead</c>,
/// <c>Changed</c> and <c>Added</c> read; <c>Write</c> and <c>OptionalWrite</c> write; <c>With</c> and <c>Without</c>
/// neither), <see cref="Reads{T}"/> and <see cref="Writes{T}"/>; writing a component includes reading it.
/// <see cref="Exclusive"/> makes the system conflict with every other system. The set is taken from the queries' terms
/// when <see cref="ISystem.Configure"/> returns, so terms added to a query builder later don't count.
/// </para>
/// <para>
/// <b>System-owned queries.</b> A query built from <see cref="Query"/> belongs to the system: its <c>Changed</c> and
/// <c>Added</c> filters compare against the system's last-run tick (<see cref="SystemContext.LastRunTick"/>) and match
/// every chunk until the system's first run completes, and its enumerations neither set a tick of their own nor advance
/// the world's change tick. So the system never sees its own writes as changes, however many loops it runs and whether
/// or not it enumerates the query on a given run (docs/design/world.md, section 5).
/// </para>
/// <para>
/// <b>Lifetime, allocation and threading.</b> Usable only until <see cref="ISystem.Configure"/> returns or throws:
/// afterwards every member throws <see cref="InvalidOperationException"/>. Members allocate as the set grows and register
/// types as the query terms do. Every member is for the world's owner thread and throws <see cref="WrongThreadException"/> on
/// any other thread, and <see cref="ObjectDisposedException"/> once the world is disposed.
/// </para>
/// </remarks>
public sealed class SystemBuilder
{
    private const TermFlags ReadTerms = TermFlags.Read | TermFlags.OptionalRead | TermFlags.Changed | TermFlags.Added;
    private const TermFlags WriteTerms = TermFlags.Write | TermFlags.OptionalWrite;

    private readonly EcsWorld _world;
    private readonly List<QueryBuilder> _queries = [];

    // Component id index to write access, sorted by index so conflicts are reported in id order.
    private readonly SortedDictionary<int, bool> _access = [];
    private bool _exclusive;
    private bool _complete;

    // The system's slot in the world's tick consumers, or -1 before the schedule registers it and after a release.
    private int _tickSlot = -1;

    internal SystemBuilder(EcsWorld world) => _world = world;

    /// <summary>Gets whether the system has completed a run: until then its queries' change filters match every chunk.</summary>
    internal bool HasRun { get; private set; }

    /// <summary>
    /// Gets the system's last-run tick: the change tick when its last run returned, or, before its first run, when its
    /// schedule built it. <c>0</c> while no slot is registered (a system whose <see cref="ISystem.Configure"/> threw).
    /// </summary>
    internal uint LastRunTick => _tickSlot >= 0 ? _world.TickConsumers.Get(_tickSlot) : 0u;

    /// <summary>Gets the access set (see the class remarks): component id index to write access, by index.</summary>
    internal IReadOnlyDictionary<int, bool> Access => _access;

    /// <summary>Gets whether the system declared <see cref="Exclusive"/>.</summary>
    internal bool IsExclusive => _exclusive;

    /// <summary>Starts a query that belongs to the system: its terms declare the system's access.</summary>
    /// <returns>A new query builder for the system's world. Allocates it.</returns>
    /// <exception cref="InvalidOperationException">The system's <see cref="ISystem.Configure"/> has returned or thrown.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    public QueryBuilder Query()
    {
        ThrowIfUnusable("SystemBuilder.Query");
        QueryBuilder query = new(_world, this);
        _queries.Add(query);
        return query;
    }

    /// <summary>
    /// Declares random read access to <typeparamref name="T"/> (<c>EcsWorld.Get</c>, <c>TryGet</c>, <c>Has</c>),
    /// registering the type as <see cref="ComponentRegistry.Register{T}"/> does.
    /// </summary>
    /// <typeparam name="T">The component type.</typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">
    /// The system's <see cref="ISystem.Configure"/> has returned or thrown, or registering the type fails as
    /// <see cref="ComponentRegistry.Register{T}"/> documents.
    /// </exception>
    /// <exception cref="ArgumentException">The type can't be registered (<see cref="ComponentRegistry.Register{T}"/>).</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    public SystemBuilder Reads<T>()
        where T : unmanaged, IComponent => Declare<T>(write: false, "SystemBuilder.Reads");

    /// <summary>
    /// Declares random write access to <typeparamref name="T"/> (<c>EcsWorld.Write</c>, <c>Set</c>), which includes read
    /// access, registering the type as <see cref="ComponentRegistry.Register{T}"/> does.
    /// </summary>
    /// <typeparam name="T">
    /// The component type, other than <see cref="Hierarchy.Parent"/> and <see cref="Hierarchy.Children"/>, which only
    /// <see cref="EcsWorld.SetParent"/> and <see cref="EcsWorld.ClearParent"/> change (declare <see cref="Reads{T}"/>).
    /// </typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">
    /// The system's <see cref="ISystem.Configure"/> has returned or thrown, which is checked first; or
    /// <typeparamref name="T"/> is <see cref="Hierarchy.Parent"/> or <see cref="Hierarchy.Children"/>, checked before the
    /// type is registered: the call throws inside <see cref="ISystem.Configure"/>, so <see cref="Schedule.Build"/> throws
    /// it; or registering the type fails as <see cref="ComponentRegistry.Register{T}"/> documents.
    /// </exception>
    /// <exception cref="ArgumentException">The type can't be registered (<see cref="ComponentRegistry.Register{T}"/>).</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    public SystemBuilder Writes<T>()
        where T : unmanaged, IComponent => Declare<T>(write: true, "SystemBuilder.Writes");

    /// <summary>
    /// Declares that the system makes structural calls on the world directly, so it conflicts with every other system.
    /// Calling it again changes nothing.
    /// </summary>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The system's <see cref="ISystem.Configure"/> has returned or thrown.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    public SystemBuilder Exclusive()
    {
        ThrowIfUnusable("SystemBuilder.Exclusive");
        _exclusive = true;
        return this;
    }

    /// <summary>
    /// Ends configuration: adds the queries' terms to the access set, and makes every public member throw from now on.
    /// The schedule calls it once, when <see cref="ISystem.Configure"/> returns or throws.
    /// </summary>
    internal void Complete()
    {
        _complete = true;
        foreach (QueryBuilder query in _queries)
        {
            foreach (QueryTerm term in query.Terms)
            {
                if ((term.Flags & WriteTerms) != 0)
                {
                    _access[term.Component] = true;
                }
                else if ((term.Flags & ReadTerms) != 0)
                {
                    _ = _access.TryAdd(term.Component, false);
                }
            }
        }
    }

    /// <summary>
    /// Registers the system's last-run tick with the world's tick consumers, at the current change tick, so the world's
    /// clamp reaches it. The schedule calls it once, before <see cref="ISystem.Configure"/>.
    /// </summary>
    /// <exception cref="OutOfMemoryException">The allocator can't grow the tick-consumer list. Nothing is registered.</exception>
    internal void RegisterTick() => _tickSlot = _world.TickConsumers.Register(_world.ChangeTick);

    /// <summary>Releases the tick slot, if registered: the schedule calls it when <see cref="ISystem.Configure"/> throws.</summary>
    internal void ReleaseTick()
    {
        if (_tickSlot >= 0)
        {
            _world.TickConsumers.Release(_tickSlot);
            _tickSlot = -1;
        }
    }

    /// <summary>Completes a run: the last-run tick becomes the current change tick, and the system has run.</summary>
    internal void CompleteRun()
    {
        _world.TickConsumers.Set(_tickSlot, _world.ChangeTick);
        HasRun = true;
    }

    private SystemBuilder Declare<T>(bool write, string apiName)
        where T : unmanaged, IComponent
    {
        ThrowIfUnusable(apiName);
        if (write)
        {
            EcsWorld.ThrowIfHierarchy<T>(apiName);
        }

        int component = _world.Components.Register<T>().Index;
        _access[component] = write || (_access.TryGetValue(component, out bool written) && written);
        return this;
    }

    private void ThrowIfUnusable(string apiName)
    {
        _world.ThrowIfUnusableFor(apiName);
        if (_complete)
        {
            throw new InvalidOperationException($"{apiName}: the system's Configure has returned or thrown; declare access inside Configure.");
        }
    }
}
