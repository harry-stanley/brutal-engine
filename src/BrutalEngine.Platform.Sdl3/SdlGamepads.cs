using System;
using System.Collections.Generic;
using System.Globalization;
using Brutal.SdlApi;
using BrutalEngine.Core;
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
/// list read earlier stays as it was; reading <see cref="Gamepads"/> and a successful <see cref="Rumble"/> allocate
/// nothing. <b>Ownership:</b> the platform disposes it before its video session, because SDL frees every open gamepad
/// when the subsystem stops.
/// </para>
/// </remarks>
internal sealed class SdlGamepads : SdlEventPump.IGamepadEvents, IDisposable
{
    // The longest SDL runs a rumble (SDL_MAX_RUMBLE_DURATION_MS), whatever duration it is given (observed: 200,000 ms
    // ended after 65.6 s). Clamping to it also keeps a longer duration from wrapping in SDL's 32 bits.
    private const uint MaxRumbleMilliseconds = 65535;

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
    /// may be unplugged again already) adds nothing and logs a warning with its id and SDL's message. Both return
    /// <see langword="false"/>.
    /// </remarks>
    public bool Added(uint id)
    {
        if (IndexOf(id) >= 0)
        {
            return false;
        }

        SdlGamepad handle = Sdl.PInvoke.OpenGamepad(id);
        if (handle.IsNull())
        {
            string message = SdlCheck.Error("SDL_OpenGamepad").Message;
            _log.Warning($"Gamepad {id} was connected but can't be used: {message}");
            return false;
        }

        _open.Add((handle, ReadInfo(handle, id)));
        RebuildList();
        return true;
    }

    /// <inheritdoc/>
    /// <remarks>Closes it and takes it off the list. An id that isn't open is ignored.</remarks>
    public bool Removed(uint id)
    {
        int index = IndexOf(id);
        if (index < 0)
        {
            return false;
        }

        Sdl.PInvoke.CloseGamepad(_open[index].Handle);
        _open.RemoveAt(index);
        RebuildList();
        return true;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Reads its info again, because a mapping can name the gamepad and set its type. An id that isn't open is ignored.
    /// </remarks>
    public bool Remapped(uint id)
    {
        int index = IndexOf(id);
        if (index < 0)
        {
            return false;
        }

        SdlGamepad handle = _open[index].Handle;
        _open[index] = (handle, ReadInfo(handle, id));
        RebuildList();
        return true;
    }

    /// <summary>Rumbles an open gamepad, in place of any rumble it is still doing.</summary>
    /// <param name="gamepad">The gamepad.</param>
    /// <param name="rumble">The strengths and the duration.</param>
    /// <returns>As <see cref="IPlatform.RumbleGamepad"/>. SDL isn't called for the first two failures.</returns>
    /// <exception cref="ArgumentException"><paramref name="gamepad"/> is <c>default(GamepadId)</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A strength is outside 0 to 1 or NaN, or the duration is negative; the message names the field.
    /// </exception>
    public Result Rumble(GamepadId gamepad, GamepadRumble rumble)
    {
        CheckArguments(gamepad, rumble);
        int index = IndexOf(gamepad.Value);
        if (index < 0)
        {
            return new EngineError(ErrorKind.NotFound, string.Create(CultureInfo.InvariantCulture, $"Gamepad {gamepad.Value} isn't connected."));
        }

        if (!_open[index].Info.HasRumble)
        {
            return new EngineError(ErrorKind.Unsupported, string.Create(CultureInfo.InvariantCulture, $"Gamepad {gamepad.Value} can't rumble."));
        }

        // SDL never ends a rumble given with a duration of 0, so zero turns the motors off instead.
        uint milliseconds = ToMilliseconds(rumble.Duration);
        ushort low = milliseconds == 0 ? (ushort)0 : ToMotor(rumble.LowFrequency);
        ushort high = milliseconds == 0 ? (ushort)0 : ToMotor(rumble.HighFrequency);
        return SdlCheck.Check(Sdl.PInvoke.RumbleGamepad(_open[index].Handle, low, high, milliseconds), "SDL_RumbleGamepad");
    }

    /// <summary>Converts a rumble's duration to the whole milliseconds SDL takes, rounded up.</summary>
    /// <param name="duration">The duration; not negative.</param>
    /// <returns>0 only for <see cref="TimeSpan.Zero"/>; at most 65,535, the longest SDL runs a rumble for.</returns>
    internal static uint ToMilliseconds(TimeSpan duration) =>
        duration.Ticks >= MaxRumbleMilliseconds * TimeSpan.TicksPerMillisecond
            ? MaxRumbleMilliseconds
            : (uint)((duration.Ticks + TimeSpan.TicksPerMillisecond - 1) / TimeSpan.TicksPerMillisecond);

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

    // SDL's motor strengths are 0 to 65535.
    private static ushort ToMotor(float strength) => (ushort)MathF.Round(strength * ushort.MaxValue);

    private static void CheckArguments(GamepadId gamepad, GamepadRumble rumble)
    {
        if (gamepad == default)
        {
            throw new ArgumentException("default(GamepadId) names no gamepad: pass an id from Gamepads.", nameof(gamepad));
        }

        // The patterns are false for NaN too.
        if (rumble.LowFrequency is not (>= 0f and <= 1f))
        {
            throw new ArgumentOutOfRangeException(nameof(rumble), rumble.LowFrequency, "LowFrequency must be from 0 to 1.");
        }

        if (rumble.HighFrequency is not (>= 0f and <= 1f))
        {
            throw new ArgumentOutOfRangeException(nameof(rumble), rumble.HighFrequency, "HighFrequency must be from 0 to 1.");
        }

        if (rumble.Duration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(rumble), rumble.Duration, "Duration must not be negative.");
        }
    }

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
