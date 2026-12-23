using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BrutalEngine.Core;

namespace BrutalEngine.Assets.Internal;

/// <summary>
/// Why an asset couldn't be loaded: an error, and the dependencies that lead from the asset to the one that has it.
/// </summary>
/// <remarks>
/// A failed dependency fails everything that depends on it, with its kind and the message
/// <c>dependency &lt;id&gt; failed: &lt;its message&gt;</c>, once for each asset in between. A message names at most 16 of
/// them: of a longer path the first 8 and the last 8, with <c>... (&lt;n&gt; more) ...</c> between them. A failure keeps no
/// more ids than that, so a long chain in which every asset has failed costs each of them the same. Never changes.
/// </remarks>
internal sealed class AssetFailure
{
    // The most ids of one path in a message.
    private const int MaxNamedIds = 16;
    private const int Half = MaxNamedIds / 2;

    private readonly EngineError _cause;

    // The dependencies, or of a long path only those that a message names; and the length of the whole path.
    private readonly AssetId[] _path;
    private readonly int _length;

    /// <summary>Creates the failure of an asset that has an error of its own.</summary>
    /// <param name="cause">The error.</param>
    internal AssetFailure(EngineError cause)
        : this(cause, [], 0)
    {
    }

    private AssetFailure(EngineError cause, AssetId[] path, int length)
    {
        _cause = cause;
        _path = path;
        _length = length;
        Error = length == 0
            ? cause
            : new EngineError(
                cause.Kind, string.Join(' ', [.. Name(path, length, id => $"dependency {id} failed:"), cause.Message]), cause.NativeCode);
    }

    /// <summary>The error of the asset, with the kind and the native code of the one at the end of the path.</summary>
    internal EngineError Error { get; }

    /// <summary>Gets the text for each id of a path, with the middle of a long one left out.</summary>
    /// <param name="ids">The ids of the path. Of one with more than 16, its first 8 and its last 8 are enough.</param>
    /// <param name="length">How many ids the whole path has.</param>
    /// <param name="name">Makes the text of one id.</param>
    /// <returns>At most 17 texts.</returns>
    internal static IEnumerable<string> Name(AssetId[] ids, int length, Func<AssetId, string> name)
    {
        int left = length - MaxNamedIds;
        return left <= 0
            ? ids.Select(name)
            : [.. ids[..Half].Select(name), string.Create(CultureInfo.InvariantCulture, $"... ({left} more) ..."), .. ids[^Half..].Select(name)];
    }

    /// <summary>Makes the failure of an asset that depends on this failure's one.</summary>
    /// <param name="path">
    /// The dependencies between the two, from one in the asset's own list down to this failure's asset, which is the last.
    /// Empty when the asset is this failure's own.
    /// </param>
    /// <returns>The failure, whose path goes on with this one's.</returns>
    internal AssetFailure Nest(List<AssetId> path)
    {
        int length = path.Count + _length;
        AssetId[] ids = [.. path, .. _path];
        return new(_cause, length <= MaxNamedIds ? ids : [.. ids[..Half], .. ids[^Half..]], length);
    }
}
