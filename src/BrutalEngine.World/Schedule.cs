using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.World.Internal;

namespace BrutalEngine.World;

/// <summary>
/// An ordered set of systems and sync points in one world, named by a <see cref="ScheduleLabel"/>
/// (docs/design/world.md, section 7). It has no public constructor: the engine makes schedules.
/// </summary>
/// <remarks>
/// <para>
/// <b>Ordering.</b> <see cref="Build"/> sorts the systems and sync points topologically by
/// <see cref="SystemOptions.After"/> and <see cref="SystemOptions.Before"/>; ties go to insertion order. Names are
/// unique within the schedule and compare ordinally. <see cref="TransformSyncPointName"/> is reserved in every schedule.
/// </para>
/// <para>
/// <b>Conflicts.</b> A system's access set is its queries' terms plus its declared reads and writes
/// (<see cref="SystemBuilder"/>). Two systems conflict when one writes a component the other reads or writes, or either
/// is exclusive. <see cref="Build"/> reports each conflicting pair with no ordering path between them in
/// <see cref="ScheduleReport.UnorderedConflicts"/>; that isn't an error. Sync points have no access.
/// </para>
/// <para>
/// <b>Allocation and threading.</b> Setup work: <see cref="Add"/>, <see cref="AddSyncPoint"/> and <see cref="Build"/>
/// allocate. They are for the world's owner thread and throw <see cref="WrongThreadException"/> on any other thread,
/// and <see cref="ObjectDisposedException"/> once the world is disposed. The properties only read fields. The schedule
/// doesn't own its systems.
/// </para>
/// </remarks>
public sealed class Schedule
{
    /// <summary>
    /// The name of the sync point the world places before <c>TransformSystem</c> in <see cref="ScheduleLabel.PostUpdate"/>,
    /// as it appears in <see cref="ScheduleReport.Order"/>: <c>"TransformSystem.SyncPoint"</c>. No system or sync point
    /// added through this class can take it.
    /// </summary>
    public const string TransformSyncPointName = "TransformSystem.SyncPoint";

    private readonly EcsWorld _world;
    private readonly List<Entry> _entries = [];
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private bool _building;

    /// <summary>Makes an empty schedule for <paramref name="world"/>.</summary>
    /// <param name="world">The world the schedule's systems belong to.</param>
    /// <param name="label">The schedule's label.</param>
    internal Schedule(EcsWorld world, ScheduleLabel label)
    {
        _world = world;
        Label = label;
    }

    /// <summary>Gets the schedule's label.</summary>
    public ScheduleLabel Label { get; }

    /// <summary>
    /// Gets the number of systems and sync points added: the length of the <see cref="ScheduleReport.Order"/> that
    /// <see cref="Build"/> returns.
    /// </summary>
    public int SystemCount => _entries.Count;

    /// <summary>
    /// Adds a system under <paramref name="options"/>. The first <see cref="Build"/> afterwards calls its
    /// <see cref="ISystem.Configure"/>. The same system object can be added under several names.
    /// </summary>
    /// <param name="system">The system. The schedule keeps a reference but doesn't own it.</param>
    /// <param name="options">Its name and order constraints. Validated and copied.</param>
    /// <exception cref="ArgumentNullException"><paramref name="system"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The name is <see langword="null"/>, empty, white space, <see cref="TransformSyncPointName"/> or already in the
    /// schedule, or <see cref="SystemOptions.After"/> or <see cref="SystemOptions.Before"/> is <see langword="null"/> or
    /// holds a <see langword="null"/>, empty or white-space name. Nothing is added.
    /// </exception>
    /// <exception cref="InvalidOperationException">Called from a system's <see cref="ISystem.Configure"/> during <see cref="Build"/>.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    public void Add(ISystem system, SystemOptions options)
    {
        ThrowIfUnusable("Schedule.Add");
        ArgumentNullException.ThrowIfNull(system);
        AddEntry(system, options);
    }

    /// <summary>
    /// Adds a sync point under <paramref name="options"/>: an entry ordered like a system, with no access of its own.
    /// Sync points are where a running schedule will play back the command buffers of the systems before them.
    /// </summary>
    /// <param name="options">Its name and order constraints. Validated and copied.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The options are invalid, as for <see cref="Add"/>. Nothing is added.</exception>
    /// <exception cref="InvalidOperationException">Called from a system's <see cref="ISystem.Configure"/> during <see cref="Build"/>.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    public void AddSyncPoint(SystemOptions options)
    {
        ThrowIfUnusable("Schedule.AddSyncPoint");
        AddEntry(null, options);
    }

    /// <summary>
    /// Orders the systems and sync points, calls <see cref="ISystem.Configure"/> on each system not configured yet (in
    /// insertion order), and reports the order and the unordered conflicts. The same additions always give an equal
    /// report.
    /// </summary>
    /// <returns>The order and the unordered conflicts. Allocates it.</returns>
    /// <exception cref="ArgumentException">
    /// An order constraint names no system or sync point in the schedule. The exception has no parameter name: the
    /// constraint came from an earlier <see cref="Add"/> or <see cref="AddSyncPoint"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The constraints form a cycle (the message lists it), or this is called from a system's
    /// <see cref="ISystem.Configure"/> during a build. Both are checked before any system is configured.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>
    /// An exception from a system's <see cref="ISystem.Configure"/> propagates unchanged. Its builder is completed and
    /// discarded, so that system stays unconfigured and the next build configures it again with a new builder, while the
    /// systems configured before it stay configured.
    /// </remarks>
    public ScheduleReport Build()
    {
        ThrowIfUnusable("Schedule.Build");
        var options = new SystemOptions[_entries.Count];
        for (int i = 0; i < options.Length; i++)
        {
            options[i] = _entries[i].Options;
        }

        var ordering = SystemOrdering.Create(options);
        ConfigureNewSystems();
        string[] order = new string[options.Length];
        for (int i = 0; i < order.Length; i++)
        {
            order[i] = options[ordering.Order[i]].Name;
        }

        return new ScheduleReport(order, FindConflicts(ordering));
    }

    private void ConfigureNewSystems()
    {
        _building = true;
        try
        {
            foreach (Entry entry in _entries)
            {
                if (entry.System is not null && entry.Access is null)
                {
                    // Completed even when Configure throws, so a builder the system kept can't be used afterwards.
                    SystemBuilder builder = new(_world);
                    try
                    {
                        entry.System.Configure(builder);
                    }
                    finally
                    {
                        builder.Complete();
                    }

                    entry.Access = builder;
                }
            }
        }
        finally
        {
            _building = false;
        }
    }

    // Pairs in run order: a later entry never has a path to an earlier one, so one HasPath per pair is enough.
    private List<SystemConflict> FindConflicts(SystemOrdering ordering)
    {
        List<SystemConflict> conflicts = [];
        IReadOnlyList<int> order = ordering.Order;
        for (int a = 0; a < order.Count; a++)
        {
            for (int b = a + 1; b < order.Count; b++)
            {
                Entry first = _entries[order[a]];
                Entry second = _entries[order[b]];
                if (first.Access is not null && second.Access is not null && !ordering.HasPath(order[a], order[b]))
                {
                    AddConflicts(conflicts, first, second);
                }
            }
        }

        return conflicts;
    }

    private void AddConflicts(List<SystemConflict> conflicts, Entry first, Entry second)
    {
        SystemBuilder firstAccess = first.Access!;
        SystemBuilder secondAccess = second.Access!;
        if (firstAccess.IsExclusive || secondAccess.IsExclusive)
        {
            conflicts.Add(new SystemConflict(first.Options.Name, second.Options.Name, SystemConflict.ExclusiveAccess));
            return;
        }

        foreach ((int component, bool write) in firstAccess.Access)
        {
            if (secondAccess.Access.TryGetValue(component, out bool otherWrite) && (write || otherWrite))
            {
                string name = _world.Components.GetComponentType(new ComponentId(component)).Info.FullName;
                conflicts.Add(new SystemConflict(first.Options.Name, second.Options.Name, name));
            }
        }
    }

    // Validates everything before the name is taken, so a rejected addition leaves the schedule unchanged.
    private void AddEntry(ISystem? system, SystemOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string name = options.Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("SystemOptions.Name must not be null, empty or white space.", nameof(options));
        }

        if (string.Equals(name, TransformSyncPointName, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"The name '{name}' is reserved for the sync point the world places before TransformSystem in PostUpdate.",
                nameof(options));
        }

        string[] after = CopyNames(options.After, name, nameof(SystemOptions.After), nameof(options));
        string[] before = CopyNames(options.Before, name, nameof(SystemOptions.Before), nameof(options));
        if (!_names.Add(name))
        {
            throw new ArgumentException($"The schedule already has a system or sync point named '{name}'.", nameof(options));
        }

        _entries.Add(new Entry(system, options with { After = after, Before = before }));
    }

    private static string[] CopyNames(IReadOnlyList<string>? names, string owner, string list, string paramName)
    {
        if (names is null)
        {
            throw new ArgumentException($"SystemOptions.{list} of '{owner}' is null; use an empty list.", paramName);
        }

        string[] copy = new string[names.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            copy[i] = !string.IsNullOrWhiteSpace(names[i])
                ? names[i]
                : throw new ArgumentException($"SystemOptions.{list} of '{owner}' has a null, empty or white-space name at {i}.", paramName);
        }

        return copy;
    }

    private void ThrowIfUnusable(string apiName)
    {
        _world.ThrowIfUnusableFor(apiName);
        if (_building)
        {
            throw new InvalidOperationException($"{apiName}: the schedule is building; a system's Configure can't change or build its schedule.");
        }
    }

    /// <summary>A system or sync point, with its validated options and, once configured, the system's access.</summary>
    private sealed class Entry(ISystem? system, SystemOptions options)
    {
        public ISystem? System { get; } = system;

        public SystemOptions Options { get; } = options;

        public SystemBuilder? Access { get; set; }
    }
}
