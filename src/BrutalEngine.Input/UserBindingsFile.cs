using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Input;

/// <summary>
/// Keeps a player's bindings in a file: a game loads them at its start, and saves them when the player leaves the settings menu.
/// </summary>
/// <remarks>
/// <see cref="Load"/> and <see cref="Save"/> run on the thread that owns the service. They read or write the file there and
/// allocate, so they don't belong in a frame of gameplay. The format is that of <see cref="UserBindings.FromJson"/>.
/// </remarks>
public static class UserBindingsFile
{
    /// <summary>Where a game keeps the bindings of a map, unless it has a place of its own: <c>user://input/&lt;name&gt;.json</c>.</summary>
    /// <remarks>Can be called from any thread. Allocates.</remarks>
    /// <param name="map">The map. Only its name counts.</param>
    /// <returns>The path. Nothing has to be there.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The map has the name of a Windows device, such as <c>con</c>, alone or before a dot, and no file can have that on every
    /// platform (<see cref="VfsPath"/>). Such a map needs another name or a path of the game's own.
    /// </exception>
    public static VfsPath GetDefaultPath(InputMap map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return VfsPath.TryParse($"user://input/{map.Name}.json", out VfsPath path)
            ? path
            : throw new ArgumentException($"Input map '{map.Name}' has a name that a file can't have on every platform.", nameof(map));
    }

    /// <summary>
    /// Loads a player's bindings into a service, as <see cref="InputService.ApplyUserBindings"/> does. A file that is missing,
    /// damaged or from another version of the game never stops the game: it goes on with the bindings that it has.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A missing file, or a path at whose scheme nothing is mounted, is a success with nothing applied, and nothing is logged.
    /// </para>
    /// <para>
    /// A failure leaves the service as it was and is logged as one <see cref="LogLevel.Warning"/> with the path. A file with
    /// entries that the map can't take is a success. One warning says how many there are and names the first 8 of them.
    /// </para>
    /// <para>
    /// An exception of the file system goes through and isn't logged. After it, or when the service's
    /// <see cref="InputOptions.Logger"/> throws, the service is as it was: the bindings change only after the line is written.
    /// </para>
    /// </remarks>
    /// <param name="input">The service.</param>
    /// <param name="files">The files.</param>
    /// <param name="path">The file, <see cref="GetDefaultPath"/> for example.</param>
    /// <returns>
    /// What was applied and what wasn't, or an error that names the problem: <see cref="ErrorKind.InvalidData"/> for a file that
    /// <see cref="UserBindings.FromJson"/> can't read or that is for a map of another name, <see cref="ErrorKind.Unsupported"/>
    /// for one that a newer version of the game wrote, or the file system's own.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> or <paramref name="files"/> is <see langword="null"/>.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the one that owns the service.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <c>default(VfsPath)</c>.</exception>
    public static Result<UserBindingsReport> Load(InputService input, VirtualFileSystem files, VfsPath path)
    {
        ThrowIfMisused(input, files, path, "UserBindingsFile.Load");
        Result<UserBindings> read = Read(input.Map, files, path);
        if (read.TryGetValue(out UserBindings? bindings))
        {
            return input.UseUserBindings(bindings, path);
        }

        if (read.Error.Kind == ErrorKind.NotFound)
        {
            return new UserBindingsReport(0, []);
        }

        input.LogUserBindingsFailure(path, read.Error);
        return read.Error;
    }

    /// <summary>Saves the bindings of a service's player: what <see cref="InputService.GetUserBindings"/> gives.</summary>
    /// <remarks>
    /// Replaces the file as a whole (<see cref="IFileSystem.WriteAllBytes"/>) and creates the folder if it is missing. Nothing is
    /// logged. An exception of the file system goes through.
    /// </remarks>
    /// <param name="input">The service. It doesn't change.</param>
    /// <param name="files">The files.</param>
    /// <param name="path">The file, <see cref="GetDefaultPath"/> for example.</param>
    /// <returns>
    /// A success, the file system's error, or <see cref="ErrorKind.InvalidData"/> for bindings that
    /// <see cref="UserBindings.FromJson"/> wouldn't read back: more than 4,096 entries, or more than 1 MiB of JSON. Entries that
    /// the map couldn't take can add up to that. Nothing is written then, so a file that is there stays.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> or <paramref name="files"/> is <see langword="null"/>.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the one that owns the service.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <c>default(VfsPath)</c>.</exception>
    public static Result Save(InputService input, VirtualFileSystem files, VfsPath path)
    {
        ThrowIfMisused(input, files, path, "UserBindingsFile.Save");
        UserBindings bindings = input.CollectUserBindings();
        if (bindings.Entries.Length > UserBindingsJson.MaxOverrides)
        {
            return TooMuch(bindings, $"{bindings.Entries.Length} overrides, expected at most {UserBindingsJson.MaxOverrides}");
        }

        byte[] json = bindings.ToJson();
        return json.Length > UserBindingsJson.MaxBytes
            ? TooMuch(bindings, $"{json.Length} bytes of JSON, expected at most {UserBindingsJson.MaxBytes}")
            : files.WriteAllBytes(path, json);
    }

    private static EngineError TooMuch(UserBindings bindings, FormattableString problem) =>
        new(ErrorKind.InvalidData, $"user bindings of input map '{bindings.MapName}': {FormattableString.Invariant(problem)}");

    private static Result<UserBindings> Read(InputMap map, VirtualFileSystem files, VfsPath path)
    {
        Result<byte[]> file = files.ReadAllBytes(path);
        if (!file.TryGetValue(out byte[]? json))
        {
            return file.Error;
        }

        Result<UserBindings> read = UserBindings.FromJson(json);
        return read.TryGetValue(out UserBindings? bindings) && bindings.MapName != map.Name
            ? new EngineError(ErrorKind.InvalidData, $"user bindings of input map '{bindings.MapName}', expected '{map.Name}'")
            : read;
    }

    private static void ThrowIfMisused(InputService input, VirtualFileSystem files, VfsPath path, string apiName)
    {
        ArgumentNullException.ThrowIfNull(input);
        input.ThrowIfNotOwnerThread(apiName);
        ArgumentNullException.ThrowIfNull(files);
        if (path.IsDefault)
        {
            throw new ArgumentException("The path is default(VfsPath), which isn't a path.", nameof(path));
        }
    }
}
