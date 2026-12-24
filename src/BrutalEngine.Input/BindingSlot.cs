namespace BrutalEngine.Input;

/// <summary>One place in an action's bindings that holds a control: what a player rebinds.</summary>
/// <param name="Action">The action, by the id its service gave out. An id of one kind has it in its <c>Id</c>.</param>
/// <param name="Binding">
/// The index of the binding in the action's <see cref="InputActionDefinition.Bindings"/>, then among those the player added.
/// The number of bindings names a new one, added after the last. An action has at most 16.
/// </param>
/// <param name="Part">
/// The part of a composite binding, or <see cref="CompositePart.None"/> for a simple or a new binding.
/// </param>
/// <remarks>
/// <para>
/// Nothing is checked here: <see cref="InputService.StartRebind"/> and <see cref="InputService.SetBinding"/> check the slot
/// they are given.
/// </para>
/// <para>
/// Equality compares all three. Immutable and safe to use from any thread. No member allocates, except <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct BindingSlot(ActionId Action, int Binding, CompositePart Part);
