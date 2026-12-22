using System;
using System.Collections.Generic;
using Brutal.SdlApi;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Platform.Sdl3;

/// <summary>
/// The platform's open gamepads (docs/design/input.md section 6, "What Platform adds after the 0.2.0 release"): opens
/// each gamepad SDL reports, closes it when it's unplugged, and keeps the list the platform returns.
/// </summary>
/// <remarks>
/// <para>
/// SDL sends button and axis events only for an open gamepad, so every gamepad is opened as soon as its event is
/// pumped. One that was connected before SDL's gamepad subsystem started is reported by an added event too.
/// </para>
/// <para>
/// <b>Threads:</b> the platform's main thread; not thread-safe. <b>Allocation:</b> each change makes a new list, so a
/// list read earlier stays as it was; reading <see cref="Gamepads"/> allocates nothing. <b>Ownership:</b> the platform
/// disposes it before its video session, because SDL frees every open gamepad when the subsystem stops.
/// </para>
/// </remarks>
internal sealed class SdlGamepads : SdlEventPump.IGamepadEvents, IDisposable
{
    // Few gamepads are connected at once, so a list searched in order serves every lookup.
    private readonly List<(SdlGamepad Handle, GamepadInfo Info)> _open = [];
    private readonly LogCategory _log;
    private IReadOnlyList<GamepadInfo> _list = [];

    /// <summary>Creates an empty set.</summary>
    /// <param name="log">Where a gamepad that can't be opened is reported.</param>
    public SdlGamepads(LogCategory log) => _log = log;

    /// <summary>Gets the open gamepads, in the order they were connected.</summary>
    /// <value>The same read-only list until a gamepad is added, removed or remapped; empty after <see cref="Dispose"/>.</value>
    public IReadOnlyList<GamepadInfo> Gamepads => _list;

    /// <inheritdoc/>
    /// <remarks>
    /// Opens it and adds it at the end of the list. An id that is already open is ignored. A gamepad SDL can't open (it
    /// may be unplugged again already) adds nothing and logs a warning with its id and SDL's message.
    /// </remarks>
    public void Added(uint id)
    {
        if (IndexOf(id) >= 0)
        {
            return;
        }

        SdlGamepad handle = Sdl.PInvoke.OpenGamepad(id);
        if (handle.IsNull())
        {
            string message = SdlCheck.Error("SDL_OpenGamepad").Message;
            _log.Warning($"Gamepad {id} was connected but can't be used: {message}");
            return;
        }

        _open.Add((handle, ReadInfo(handle, id)));
        RebuildList();
    }

    /// <inheritdoc/>
    /// <remarks>Closes it and takes it off the list. An id that isn't open is ignored.</remarks>
    public void Removed(uint id)
    {
        int index = IndexOf(id);
        if (index < 0)
        {
            return;
        }

        Sdl.PInvoke.CloseGamepad(_open[index].Handle);
        _open.RemoveAt(index);
        RebuildList();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Reads its info again, because a mapping can name the gamepad and set its type. An id that isn't open is ignored.
    /// </remarks>
    public void Remapped(uint id)
    {
        int index = IndexOf(id);
        if (index < 0)
        {
            return;
        }

        SdlGamepad handle = _open[index].Handle;
        _open[index] = (handle, ReadInfo(handle, id));
        RebuildList();
    }

    /// <summary>Closes every open gamepad and empties the list. Later calls do nothing.</summary>
    public void Dispose()
    {
        foreach ((SdlGamepad handle, _) in _open)
        {
            Sdl.PInvoke.CloseGamepad(handle);
        }

        _open.Clear();
        _list = [];
    }

    /// <summary>Reads what SDL knows about an open gamepad.</summary>
    /// <param name="gamepad">The open gamepad.</param>
    /// <param name="id">Its SDL joystick id.</param>
    /// <returns>The info: an empty name, 0 ids and no rumble where SDL knows nothing.</returns>
    internal static GamepadInfo ReadInfo(SdlGamepad gamepad, uint id)
    {
        // 0 when SDL has no properties for it; reading a property of 0 gives the default passed.
        uint properties = Sdl.PInvoke.GetGamepadProperties(gamepad);
        return new GamepadInfo
        {
            Id = new GamepadId(id),
            Name = Sdl.PInvoke.GetGamepadName(gamepad) ?? string.Empty,
            Type = ToType(Sdl.PInvoke.GetGamepadType(gamepad)),
            VendorId = Sdl.PInvoke.GetGamepadVendor(gamepad),
            ProductId = Sdl.PInvoke.GetGamepadProduct(gamepad),
            HasRumble = Sdl.PInvoke.GetBooleanProperty(properties, Sdl.Constants.PropJoystickCapRumbleBoolean, 0) != 0,
        };
    }

    /// <summary>Converts SDL's gamepad type, whose values <see cref="GamepadType"/> shares.</summary>
    /// <param name="type">SDL's type.</param>
    /// <returns>The same type, or <see cref="GamepadType.Unknown"/> for one a newer SDL added.</returns>
    internal static GamepadType ToType(SdlGamepadType type) =>
        type <= SdlGamepadType.Gamecube ? (GamepadType)type : GamepadType.Unknown;

    private int IndexOf(uint id)
    {
        for (int i = 0; i < _open.Count; i++)
        {
            if (_open[i].Info.Id.Value == id)
            {
                return i;
            }
        }

        return -1;
    }

    private void RebuildList()
    {
        var infos = new GamepadInfo[_open.Count];
        for (int i = 0; i < infos.Length; i++)
        {
            infos[i] = _open[i].Info;
        }

        // Spread, so the list is a read-only wrapper rather than an array a caller could cast and write to.
        _list = [.. infos];
    }
}
