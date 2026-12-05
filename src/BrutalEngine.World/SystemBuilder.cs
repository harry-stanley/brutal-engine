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

    internal SystemBuilder(EcsWorld world) => _world = world;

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
        QueryBuilder query = new(_world);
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
    /// <typeparam name="T">The component type.</typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">
    /// The system's <see cref="ISystem.Configure"/> has returned or thrown, or registering the type fails as
    /// <see cref="ComponentRegistry.Register{T}"/> documents.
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

    private SystemBuilder Declare<T>(bool write, string apiName)
        where T : unmanaged, IComponent
    {
        ThrowIfUnusable(apiName);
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
