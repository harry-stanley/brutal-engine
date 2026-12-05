using System;

namespace BrutalEngine.World;

/// <summary>The name of a <see cref="Schedule"/> (docs/design/world.md, section 7).</summary>
/// <param name="Name">The schedule's name: not empty or white space. Labels are equal when their names are, ordinally.</param>
/// <remarks>
/// <see cref="FixedUpdate"/>, <see cref="Update"/> and <see cref="PostUpdate"/> are the labels of the world's built-in
/// schedules.
/// <c>default(ScheduleLabel)</c> has a <see langword="null"/> name and labels no schedule. An immutable value: safe from
/// any thread.
/// </remarks>
public readonly record struct ScheduleLabel(string Name)
{
    /// <summary>Gets the schedule's name.</summary>
    /// <exception cref="ArgumentNullException">The constructor's <c>Name</c> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The constructor's <c>Name</c> is empty or white space.</exception>
    public string Name { get; } = Validate(Name);

    /// <summary>Gets the label of the fixed-step schedule, <c>"FixedUpdate"</c>.</summary>
    public static ScheduleLabel FixedUpdate { get; } = new("FixedUpdate");

    /// <summary>Gets the label of the per-frame schedule, <c>"Update"</c>.</summary>
    public static ScheduleLabel Update { get; } = new("Update");

    /// <summary>Gets the label of the schedule after <see cref="Update"/>, <c>"PostUpdate"</c>.</summary>
    public static ScheduleLabel PostUpdate { get; } = new("PostUpdate");

    private static string Validate(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(Name));
        return name;
    }
}
