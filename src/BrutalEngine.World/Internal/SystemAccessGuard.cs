using System;

namespace BrutalEngine.World.Internal;

/// <summary>
/// The world's record of the system that is running, and the access checks its direct calls make
/// (docs/design/world.md, section 7, "Enforcement while a schedule runs").
/// </summary>
/// <remarks>
/// While a system runs, random access needs the system's declared access: read access (a <c>Reads</c>, <c>Writes</c>
/// or read or write query term) for <c>Has</c>, <c>Get</c> and <c>TryGet</c>, write access for <c>Write</c> and
/// <c>Set</c>; and a structural call needs <see cref="SystemBuilder.Exclusive"/>. Outside a system's run every check
/// passes. Each check is one field test when no system runs and allocates nothing unless it throws. Owner thread only,
/// like the world.
/// </remarks>
internal sealed class SystemAccessGuard
{
    private SystemBuilder? _system;
    private string _name = string.Empty;

    /// <summary>Starts enforcing <paramref name="system"/>'s access: the schedule calls it just before the system runs.</summary>
    /// <param name="system">The running system's builder, with its completed access set.</param>
    /// <param name="name">The system's name in its schedule, for the messages.</param>
    public void Enter(SystemBuilder system, string name)
    {
        _system = system;
        _name = name;
    }

    /// <summary>Stops enforcing: the system has returned or thrown.</summary>
    public void Exit() => _system = null;

    /// <summary>Throws unless no system runs or the running system may read <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="components">The world's registry.</param>
    /// <param name="apiName">The member's name, for the message.</param>
    /// <exception cref="InvalidOperationException">The running system didn't declare read access to <typeparamref name="T"/>.</exception>
    public void ThrowIfCannotRead<T>(ComponentRegistry components, string apiName)
        where T : unmanaged, IComponent => ThrowIfUndeclared<T>(components, write: false, apiName);

    /// <summary>Throws unless no system runs or the running system may write <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="components">The world's registry.</param>
    /// <param name="apiName">The member's name, for the message.</param>
    /// <exception cref="InvalidOperationException">The running system didn't declare write access to <typeparamref name="T"/>.</exception>
    public void ThrowIfCannotWrite<T>(ComponentRegistry components, string apiName)
        where T : unmanaged, IComponent => ThrowIfUndeclared<T>(components, write: true, apiName);

    /// <summary>Throws unless no system runs or the running system is exclusive.</summary>
    /// <param name="apiName">The member's name, for the message.</param>
    /// <exception cref="InvalidOperationException">The running system isn't exclusive.</exception>
    public void ThrowIfNotExclusive(string apiName)
    {
        if (_system is not null && !_system.IsExclusive)
        {
            throw new InvalidOperationException(
                $"{apiName}: the running system '{_name}' isn't exclusive, so it can't change structure directly; record the change in context.Commands, or declare Exclusive() in its Configure.");
        }
    }

    private void ThrowIfUndeclared<T>(ComponentRegistry components, bool write, string apiName)
        where T : unmanaged, IComponent
    {
        if (_system is null
            || (components.TryGetId<T>(out ComponentId id) && _system.Access.TryGetValue(id.Index, out bool written) && (written || !write)))
        {
            return;
        }

        string kind = write ? "write" : "read";
        throw new InvalidOperationException(
            $"{apiName}<{T.Info.FullName}>: the running system '{_name}' didn't declare {kind} access to {T.Info.FullName}; declare it with {(write ? "Writes" : "Reads")}<T>() or a query term in its Configure.");
    }
}
