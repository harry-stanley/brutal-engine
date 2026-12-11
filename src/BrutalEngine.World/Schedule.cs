using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Internal;
using BrutalEngine.World.Transforms;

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
/// The world's <see cref="ScheduleLabel.PostUpdate"/> holds its <see cref="TransformSystem"/> from the start, under
/// <see cref="TransformSystem.SystemName"/>, pinned last: <see cref="Build"/> orders every other entry before a sync
/// point named <see cref="TransformSyncPointName"/> that runs immediately before the system (docs/design/world.md,
/// section 8, "Ordering: pinned last in <c>PostUpdate</c>"), so the buffers of every earlier system are played back
/// before it runs. Both count in <see cref="SystemCount"/> and appear in the report and the timings.
/// </para>
/// <para>
/// <b>Conflicts.</b> A system's access set is its queries' terms plus its declared reads and writes
/// (<see cref="SystemBuilder"/>). Two systems conflict when one writes a component the other reads or writes, or either
/// is exclusive. <see cref="Build"/> reports each conflicting pair with no ordering path between them in
/// <see cref="ScheduleReport.UnorderedConflicts"/>; that isn't an error. Sync points have no access.
/// </para>
/// <para>
/// <b>Running.</b> <see cref="Run"/> runs the entries in the order <see cref="Build"/> reports, on the calling thread.
/// Before each system the world advances <see cref="EcsWorld.ChangeTick"/>; when the system's
/// <see cref="ISystem.Run"/> returns, its last-run tick becomes the current change tick. Each system has its own command
/// buffer (<see cref="SystemContext.Commands"/>). A sync point plays back, in run order, the buffers of the systems
/// before it not yet played; so do the start of each exclusive system and the end of every run. Each playback
/// advances the change tick first, so systems after it see what it placed and changed (docs/design/world.md, section 7,
/// "Sync points" and "Ticks"). While a system runs, the world enforces its declared access (<see cref="EcsWorld"/>,
/// "Inside a running system"). Each system's run and each sync point's playback is timed with
/// <see cref="WorldOptions.Clock"/> (<see cref="GetTimings"/>).
/// </para>
/// <para>
/// <b>Allocation and threading.</b> Setup work: <see cref="Add"/>, <see cref="AddSyncPoint"/> and <see cref="Build"/>
/// allocate. <see cref="Run"/> allocates no managed memory once the schedule is built and the archetypes its commands
/// need exist, a system's first run included: configuring a system binds its <see cref="ISystem.Run"/> to a delegate,
/// and runs call that delegate, so no run makes an interface call into a system (under NativeAOT, the first interface
/// call from one call site to a new type allocates while the runtime resolves it). Every member but the properties is for the world's owner thread and throws
/// <see cref="WrongThreadException"/> on any other thread, and <see cref="ObjectDisposedException"/> once the world is
/// disposed; and none of them can be called while a schedule of the same world runs. The properties only read fields.
/// The schedule doesn't own its systems; the world owns the systems' command buffers and disposes them with itself.
/// </para>
/// </remarks>
public sealed class Schedule
{
    /// <summary>
    /// The name reserved for the sync point placed before <c>TransformSystem</c> in <see cref="ScheduleLabel.PostUpdate"/>,
    /// and the name it has in <see cref="ScheduleReport.Order"/>: <c>"TransformSystem.SyncPoint"</c>. No system or sync
    /// point added through this class can take it.
    /// </summary>
    public const string TransformSyncPointName = "TransformSystem.SyncPoint";

    private readonly EcsWorld _world;
    private readonly List<Entry> _entries = [];
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private bool _building;

    // Set by InstallTransformSystem: Build pins the transform system and its sync point last.
    private bool _pinsTransformSystem;

    // The entries in run order, from the last build; null until the first build and after an addition.
    private Entry[]? _runOrder;

    // The timings of the current or last run, in run order, sized by the last build; _timingCount are valid.
    private SystemTiming[] _timings = [];
    private int _timingCount;

    /// <summary>Makes an empty schedule for <paramref name="world"/>, which disposes its systems' buffers with itself.</summary>
    /// <param name="world">The world the schedule's systems belong to.</param>
    /// <param name="label">The schedule's label.</param>
    internal Schedule(EcsWorld world, ScheduleLabel label)
    {
        _world = world;
        Label = label;
        world.AddSchedule(this);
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
    /// <see cref="ISystem.Configure"/>; the next <see cref="Run"/> builds first. The same system object can be added
    /// under several names, but a system that keeps a query from <see cref="ISystem.Configure"/> in a field keeps only
    /// the last entry's, so use one system object per entry.
    /// </summary>
    /// <param name="system">The system. The schedule keeps a reference but doesn't own it.</param>
    /// <param name="options">Its name and order constraints. Validated and copied.</param>
    /// <exception cref="ArgumentNullException"><paramref name="system"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The name is <see langword="null"/>, empty, white space, <see cref="TransformSyncPointName"/> or already in the
    /// schedule, or <see cref="SystemOptions.After"/> or <see cref="SystemOptions.Before"/> is <see langword="null"/> or
    /// holds a <see langword="null"/>, empty or white-space name. Nothing is added.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Called from a system's <see cref="ISystem.Configure"/> during <see cref="Build"/>, or while a schedule of the world runs.
    /// </exception>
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
    /// <see cref="Run"/> plays back the command buffers of the systems before it there; the next run builds first.
    /// </summary>
    /// <param name="options">Its name and order constraints. Validated and copied.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The options are invalid, as for <see cref="Add"/>. Nothing is added.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called from a system's <see cref="ISystem.Configure"/> during <see cref="Build"/>, or while a schedule of the world runs.
    /// </exception>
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
    /// report. Configuring a system also makes its command buffer and registers its last-run tick with the world, at the
    /// current change tick.
    /// </summary>
    /// <returns>The order and the unordered conflicts. Allocates it.</returns>
    /// <exception cref="ArgumentException">
    /// An order constraint names no system or sync point in the schedule. The exception has no parameter name: the
    /// constraint came from an earlier <see cref="Add"/> or <see cref="AddSyncPoint"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The constraints form a cycle (the message lists it); or, in the world's <see cref="ScheduleLabel.PostUpdate"/>,
    /// an entry is ordered <see cref="SystemOptions.After"/> <see cref="TransformSystem.SystemName"/> or
    /// <see cref="TransformSyncPointName"/>; or this is called from a system's <see cref="ISystem.Configure"/> during a
    /// build or while a schedule of the world runs. All are checked before any system is configured.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The world's allocator can't provide a system's command buffer or tick slot. That system stays unconfigured.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>
    /// An exception from a system's <see cref="ISystem.Configure"/> propagates unchanged. Its builder is completed and
    /// discarded, its buffer disposed and its tick slot released, so that system stays unconfigured and the next build
    /// configures it again with a new builder, while the systems configured before it stay configured.
    /// </remarks>
    public ScheduleReport Build()
    {
        ThrowIfUnusable("Schedule.Build");
        var options = new SystemOptions[_entries.Count];
        for (int i = 0; i < options.Length; i++)
        {
            options[i] = _entries[i].Options;
        }

        var ordering = SystemOrdering.Create(options, pinTransformSystem: _pinsTransformSystem);
        ConfigureNewSystems();
        string[] order = new string[options.Length];
        var runOrder = new Entry[options.Length];
        for (int i = 0; i < order.Length; i++)
        {
            order[i] = options[ordering.Order[i]].Name;
            runOrder[i] = _entries[ordering.Order[i]];
        }

        _runOrder = runOrder;
        _timings = new SystemTiming[runOrder.Length];
        _timingCount = 0;
        return new ScheduleReport(order, FindConflicts(ordering));
    }

    /// <summary>
    /// Runs the schedule once (see the class remarks, "Running"), building it first if a system or sync point was
    /// added since the last build. Each system's <see cref="ISystem.Run"/> gets its own buffer, <paramref name="delta"/>
    /// and its last-run tick, with <see cref="SystemContext.IsFirstRun"/> set on its first run.
    /// </summary>
    /// <param name="delta">The time step handed to every system.</param>
    /// <exception cref="InvalidOperationException">
    /// Called from a system's <see cref="ISystem.Configure"/> during <see cref="Build"/> or while a schedule of the
    /// world runs (a system can't run a schedule); or a playback refuses a command (<see cref="CommandBuffer.Playback"/>).
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed, before the run or by one of its systems.</exception>
    /// <remarks>
    /// A build this run makes throws what <see cref="Build"/> throws, before any system runs. An exception from a system
    /// or a playback propagates unchanged: the run stops there, every buffer of the schedule not played back yet is
    /// cleared (its reservations released), and the schedule stays usable. A system that throws doesn't complete its
    /// run, so its last-run tick and first-run flag stay as they were. The entries run on the calling thread, one after
    /// another; the M2 executor will keep this order.
    /// </remarks>
    public void Run(TimeSpan delta)
    {
        ThrowIfUnusable("Schedule.Run");
        if (_runOrder is null)
        {
            _ = Build();
        }

        Entry[] order = _runOrder!;
        int played = 0;
        _timingCount = 0;
        _world.RunningSchedule = this;
        try
        {
            for (int position = 0; position < order.Length; position++)
            {
                Entry entry = order[position];
                if (entry.System is not null && entry.Access!.IsExclusive)
                {
                    played = PlayBack(order, played, position);
                }

                long start = _world.Clock.GetTimestamp();
                if (entry.System is null)
                {
                    played = PlayBack(order, played, position);
                }
                else
                {
                    RunSystem(entry, delta);
                }

                _timings[_timingCount++] = new SystemTiming(entry.Options.Name, _world.Clock.GetElapsedTime(start));
            }

            _ = PlayBack(order, played, order.Length);
        }
        catch
        {
            // A world disposed by a system has disposed the buffers already.
            if (!_world.IsDisposed)
            {
                ClearBuffers(order);
            }

            throw;
        }
        finally
        {
            _world.AccessGuard.Exit();
            _world.RunningSchedule = null;
        }
    }

    /// <summary>
    /// Copies the timings of the schedule's current or last run into <paramref name="destination"/>: one per system and
    /// sync point, in run order, each with its name and the time its run or playback took by
    /// <see cref="WorldOptions.Clock"/>. The playbacks at the start of an exclusive system and at the end of a run aren't
    /// listed.
    /// </summary>
    /// <param name="destination">Where to copy them; at least as long as the timings (<see cref="SystemCount"/> suffices).</param>
    /// <returns>
    /// The number copied: <c>0</c> before the first run and after a build; after a run that threw, the entries that
    /// completed before the exception; called from a system during this schedule's run, the entries before it.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than the timings. Nothing is copied.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>
    /// Unlike the other members it can be called while a schedule runs, so a system (the debug overlay) can read other
    /// schedules' timings. Allocates nothing.
    /// </remarks>
    public int GetTimings(Span<SystemTiming> destination)
    {
        _world.ThrowIfUnusableFor("Schedule.GetTimings");
        if (destination.Length < _timingCount)
        {
            throw new ArgumentException($"The destination holds {destination.Length} timings; the last run has {_timingCount}.", nameof(destination));
        }

        _timings.AsSpan(0, _timingCount).CopyTo(destination);
        return _timingCount;
    }

    /// <summary>
    /// Adds <paramref name="system"/> under <see cref="TransformSystem.SystemName"/> behind a sync point named
    /// <see cref="TransformSyncPointName"/>, and pins both last: the world's <see cref="ScheduleLabel.PostUpdate"/>
    /// calls it once, while the schedule is empty.
    /// </summary>
    /// <param name="system">The system to pin.</param>
    /// <remarks>The sync point goes in past <see cref="AddEntry"/>'s reserved-name check, the only way to add it.</remarks>
    internal void InstallTransformSystem(TransformSystem system)
    {
        _ = _names.Add(TransformSyncPointName);
        _ = _names.Add(TransformSystem.SystemName);
        _entries.Add(new Entry(null, new SystemOptions { Name = TransformSyncPointName }));
        _entries.Add(new Entry(system, new SystemOptions { Name = TransformSystem.SystemName, After = [TransformSyncPointName] }));
        _pinsTransformSystem = true;
        _runOrder = null;
    }

    /// <summary>Disposes the systems' command buffers: the world calls it once, when it is disposed.</summary>
    internal void ReleaseBuffers()
    {
        foreach (Entry entry in _entries)
        {
            entry.Buffer?.Dispose();
        }
    }

    // Plays back, in run order, the buffers of the systems at positions from..to-1, and returns to.
    private static int PlayBack(Entry[] order, int from, int to)
    {
        for (int position = from; position < to; position++)
        {
            order[position].Buffer?.Playback();
        }

        return to;
    }

    private static void ClearBuffers(Entry[] order)
    {
        foreach (Entry entry in order)
        {
            entry.Buffer?.Clear();
        }
    }

    private void RunSystem(Entry entry, TimeSpan delta)
    {
        SystemBuilder system = entry.Access!;
        _world.Advance();
        SystemContext context = new(_world, entry.Buffer!, delta, system.LastRunTick, !system.HasRun);
        _world.AccessGuard.Enter(system, entry.Options.Name);
        entry.Run!(in context);
        _world.AccessGuard.Exit();

        // A system that disposed the world ends the run here, before its tick slot (freed with the world) is touched.
        _world.ThrowIfUnusableFor("Schedule.Run");
        system.CompleteRun();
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
                    Configure(entry, entry.System);
                }
            }
        }
        finally
        {
            _building = false;
        }
    }

    // The buffer and the tick slot come first, so Configure's queries can link to the slot; both go if anything throws.
    private void Configure(Entry entry, ISystem system)
    {
        SystemBuilder builder = new(_world);
        CommandBuffer buffer = new(_world);
        try
        {
            builder.RegisterTick();
            try
            {
                system.Configure(builder);
            }
            finally
            {
                // Completed even when Configure throws, so a builder the system kept can't be used afterwards.
                builder.Complete();
            }
        }
        catch
        {
            builder.ReleaseTick();
            buffer.Dispose();
            throw;
        }

        entry.Access = builder;
        entry.Buffer = buffer;

        // Resolved here, at build time, so the run's call is a delegate call rather than an interface call.
        entry.Run = system.Run;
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
                $"The name '{name}' is reserved for the sync point placed before TransformSystem in PostUpdate.",
                nameof(options));
        }

        string[] after = CopyNames(options.After, name, nameof(SystemOptions.After), nameof(options));
        string[] before = CopyNames(options.Before, name, nameof(SystemOptions.Before), nameof(options));
        if (!_names.Add(name))
        {
            throw new ArgumentException($"The schedule already has a system or sync point named '{name}'.", nameof(options));
        }

        _entries.Add(new Entry(system, options with { After = after, Before = before }));
        _runOrder = null;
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

        if (_world.RunningSchedule is not null)
        {
            throw new InvalidOperationException($"{apiName}: a schedule of this world is running; schedules can't change, build or run until it returns.");
        }
    }

    /// <summary>A system's <see cref="ISystem.Run"/>, bound when the schedule configures the system.</summary>
    /// <param name="context">The context for this run.</param>
    private delegate void SystemRun(in SystemContext context);

    /// <summary>
    /// A system or sync point, with its validated options and, once configured, the system's access, buffer and bound
    /// <see cref="ISystem.Run"/>.
    /// </summary>
    private sealed class Entry(ISystem? system, SystemOptions options)
    {
        public ISystem? System { get; } = system;

        public SystemOptions Options { get; } = options;

        public SystemBuilder? Access { get; set; }

        public CommandBuffer? Buffer { get; set; }

        public SystemRun? Run { get; set; }
    }
}
