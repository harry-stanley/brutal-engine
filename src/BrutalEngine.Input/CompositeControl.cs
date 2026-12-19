namespace BrutalEngine.Input;

/// <summary>One part of a composite binding: the control that drives that part.</summary>
/// <param name="Part">The part the control drives. Which parts a binding uses depends on its <see cref="CompositeKind"/>.</param>
/// <param name="Control">The control that drives the part.</param>
/// <remarks>
/// <para>
/// <c>default(CompositeControl)</c> is <see cref="CompositePart.None"/> and the unbound control. Nothing is checked
/// here: a binding's parts are checked when an input map is created from it.
/// </para>
/// <para>
/// Equality compares <see cref="Part"/> and <see cref="Control"/>. Immutable and safe to use from any thread. No member
/// allocates, except <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct CompositeControl(CompositePart Part, InputControl Control);
