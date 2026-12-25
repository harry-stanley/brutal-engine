using System.Collections.Generic;

namespace BrutalEngine.Input;

/// <summary>
/// What became of a player's bindings: how many a service uses now, and which it can't use.
/// <see cref="InputService.ApplyUserBindings"/> and <see cref="UserBindingsFile.Load"/> make it, with a list that nothing can
/// write to, so theirs is safe to use from any thread. The list is kept as given, not copied. Two reports are equal when their
/// counts are, and their lists are the same object.
/// </summary>
/// <param name="Applied">The number of entries that are in use now.</param>
/// <param name="Ignored">
/// A text for each of the others, in the order of the entries: the action's name, the binding and the part, then the reason. Each
/// has at most 400 characters, and control characters are escaped, so it can go into a log.
/// </param>
public sealed record UserBindingsReport(int Applied, IReadOnlyList<string> Ignored);
