using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using BrutalEngine.Core;
using BrutalEngine.World.Transforms;

namespace BrutalEngine.World;

/// <summary>
/// A world's schedules by label, reached through <see cref="EcsWorld.Schedules"/> (docs/design/world.md, section 7). A
/// new world has the schedules <see cref="ScheduleLabel.FixedUpdate"/> and <see cref="ScheduleLabel.Update"/>, empty,
/// and <see cref="ScheduleLabel.PostUpdate"/>, holding only the world's <see cref="TransformSystem"/> and the sync point
/// before it (<see cref="Schedule"/>, "Ordering"); <see cref="Create"/> adds more, empty. Schedules are never removed.
/// </summary>
/// <remarks>
/// The world owns the collection and its schedules. Every member is for the world's owner thread and throws
/// <see cref="WrongThreadException"/> on any other thread, and <see cref="ObjectDisposedException"/> once the world is
/// disposed. Looking a schedule up allocates nothing; <see cref="Create"/> allocates (setup work).
/// </remarks>
[SuppressMessage(
    "Naming",
    "CA1711:Identifiers should not have incorrect suffix",
    Justification = "The design note's name (docs/design/world.md section 7): a keyed set of schedules with no enumeration, deliberately not a .NET collection.")]
public sealed class ScheduleCollection
{
    private readonly EcsWorld _world;
    private readonly Dictionary<ScheduleLabel, Schedule> _schedules = [];

    /// <summary>Makes the collection with the three built-in schedules.</summary>
    /// <param name="world">The world that owns it.</param>
    internal ScheduleCollection(EcsWorld world)
    {
        _world = world;
        Add(ScheduleLabel.FixedUpdate);
        Add(ScheduleLabel.Update);
        Add(ScheduleLabel.PostUpdate).InstallTransformSystem(new TransformSystem());
    }

    /// <summary>Gets the schedule with <paramref name="label"/>.</summary>
    /// <param name="label">The schedule's label.</param>
    /// <returns>The schedule.</returns>
    /// <exception cref="ArgumentException">The world has no schedule with <paramref name="label"/>.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    public Schedule this[ScheduleLabel label]
    {
        get
        {
            _world.ThrowIfUnusableFor("ScheduleCollection.this[]");
            return _schedules.TryGetValue(label, out Schedule? schedule)
                ? schedule
                : throw new ArgumentException($"The world has no schedule labelled '{label.Name}'; create it with ScheduleCollection.Create.", nameof(label));
        }
    }

    /// <summary>Creates an empty schedule with <paramref name="label"/>.</summary>
    /// <param name="label">A label no schedule of the world has.</param>
    /// <returns>The new schedule. Allocates it.</returns>
    /// <exception cref="ArgumentException">
    /// The world already has a schedule with <paramref name="label"/>, or it is <c>default(ScheduleLabel)</c>, which
    /// has no name. Nothing is created.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    public Schedule Create(ScheduleLabel label)
    {
        _world.ThrowIfUnusableFor("ScheduleCollection.Create");
        if (label.Name is null)
        {
            throw new ArgumentException("default(ScheduleLabel) has no name and labels no schedule.", nameof(label));
        }

        if (_schedules.ContainsKey(label))
        {
            throw new ArgumentException($"The world already has a schedule labelled '{label.Name}'.", nameof(label));
        }

        return Add(label);
    }

    /// <summary>Looks up the schedule with <paramref name="label"/>.</summary>
    /// <param name="label">The schedule's label.</param>
    /// <param name="schedule">The schedule, or <see langword="null"/> when there is none.</param>
    /// <returns>Whether the world has a schedule with <paramref name="label"/>.</returns>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    public bool TryGet(ScheduleLabel label, [NotNullWhen(true)] out Schedule? schedule)
    {
        _world.ThrowIfUnusableFor("ScheduleCollection.TryGet");
        return _schedules.TryGetValue(label, out schedule);
    }

    private Schedule Add(ScheduleLabel label)
    {
        Schedule schedule = new(_world, label);
        _schedules.Add(label, schedule);
        return schedule;
    }
}
