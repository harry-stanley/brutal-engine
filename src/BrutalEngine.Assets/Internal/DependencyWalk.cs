using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BrutalEngine.Core;

namespace BrutalEngine.Assets.Internal;

/// <summary>
/// Finds everything that has to be loaded for one asset, in an order in which each asset comes after what it depends on
/// (docs/design/assets.md section 3).
/// </summary>
/// <remarks>
/// <para>
/// The walk goes depth first, through the dependencies of each asset in ascending id order, so the same assets always give
/// the same order and the same first problem. It uses only what the catalogue knows and reads no content. It keeps its own
/// stack: a pack can hold a chain as long as its number of assets.
/// </para>
/// <para>
/// <b>Problems.</b> A failed dependency fails everything that depends on it, with its kind and the message
/// <c>dependency &lt;id&gt; failed: &lt;its message&gt;</c>, once for each asset in between. A message nests at most 16
/// dependencies and names at most 16 ids of a cycle. Of a longer path it names the first 8 and the last 8, with
/// <c>... (&lt;n&gt; more) ...</c> between them.
/// </para>
/// </remarks>
internal static class DependencyWalk
{
    // The most ids of one path in a message.
    private const int MaxNamedIds = 16;

    /// <summary>What the walk asks about assets. Every answer has to stay the same for a whole walk.</summary>
    internal interface ICatalogue
    {
        /// <summary>Whether an asset is loaded. The walk doesn't go into it then: its dependencies are loaded too.</summary>
        /// <param name="id">The asset's id.</param>
        /// <returns><see langword="true"/> when the asset is loaded.</returns>
        public bool IsLoaded(AssetId id);

        /// <summary>Gets the error of an asset that has failed to load. The walk ends at the first one it comes to.</summary>
        /// <param name="id">The asset's id.</param>
        /// <param name="error">The error, when this returns <see langword="true"/>.</param>
        /// <returns><see langword="true"/> when the asset has failed and isn't unloaded yet.</returns>
        public bool TryGetError(AssetId id, out EngineError error);

        /// <summary>Finds an asset in the mounted packs.</summary>
        /// <param name="id">The asset's id.</param>
        /// <param name="kind">The asset's kind, when this returns <see langword="true"/>.</param>
        /// <returns><see langword="true"/> when a mounted pack has the asset.</returns>
        public bool TryGetKind(AssetId id, out AssetKind kind);

        /// <summary>Whether a loader is registered for a kind.</summary>
        /// <param name="kind">The kind.</param>
        /// <returns><see langword="true"/> when there is one.</returns>
        public bool HasLoader(AssetKind kind);

        /// <summary>Gets the ids an asset depends on.</summary>
        /// <param name="id">The id of an asset that a mounted pack has.</param>
        /// <returns>The ids, in ascending order.</returns>
        public ReadOnlySpan<AssetId> GetDependencies(AssetId id);
    }

    /// <summary>Finds what to load for an asset.</summary>
    /// <param name="id">
    /// An asset that a mounted pack has, that has a loader, and that is neither loaded nor failed. None of this is checked.
    /// </param>
    /// <param name="catalogue">What is known of the assets.</param>
    /// <returns>
    /// The assets to load; or the first problem:
    /// <list type="bullet">
    /// <item><see cref="ErrorKind.InvalidData"/>: an asset depends on itself. The message names the cycle, starting and
    /// ending with its lowest id.</item>
    /// <item><see cref="ErrorKind.NotFound"/>: no mounted pack has a dependency.</item>
    /// <item><see cref="ErrorKind.Unsupported"/>: no loader is registered for the kind of a dependency.</item>
    /// <item>The error of a dependency that has failed already.</item>
    /// </list>
    /// </returns>
    internal static Result<Plan> Find(AssetId id, ICatalogue catalogue)
    {
        List<AssetId> order = [];

        // Every asset the walk has seen, with the one in whose list it first found it.
        Dictionary<AssetId, AssetId> dependants = new() { [id] = default };

        // The assets between the one asked for and the current one, both included, each with the place in its list where
        // the walk goes on; and the same ids as a set.
        List<(AssetId Id, int Next)> path = [(id, 0)];
        HashSet<AssetId> open = [id];
        while (path.Count > 0)
        {
            (AssetId current, int next) = path[^1];
            ReadOnlySpan<AssetId> dependencies = catalogue.GetDependencies(current);
            if (next == dependencies.Length)
            {
                path.RemoveAt(path.Count - 1);
                open.Remove(current);
                order.Add(current);
                continue;
            }

            path[^1] = (current, next + 1);
            AssetId dependency = dependencies[next];
            if (open.Contains(dependency))
            {
                // A copy: a lambda that captured the loop's variable would cost an allocation in every step.
                AssetId start = dependency;
                IEnumerable<AssetId> cycle = path.Select(step => step.Id).SkipWhile(step => step != start);
                return Nest(id, dependency, dependants, Cycle(dependency, [.. cycle]));
            }

            if (catalogue.IsLoaded(dependency) || !dependants.TryAdd(dependency, current))
            {
                continue;
            }

            if (catalogue.TryGetError(dependency, out EngineError failure))
            {
                return Nest(id, dependency, dependants, failure);
            }

            if (!catalogue.TryGetKind(dependency, out AssetKind kind))
            {
                return Nest(id, dependency, dependants, NotFound(dependency));
            }

            if (!catalogue.HasLoader(kind))
            {
                return Nest(id, dependency, dependants, NoLoader(dependency, kind));
            }

            path.Add((dependency, 0));
            open.Add(dependency);
        }

        return new Plan(order, dependants);
    }

    /// <summary>The error of an asset that no mounted pack has.</summary>
    /// <param name="id">The asset's id.</param>
    /// <returns>An error of kind <see cref="ErrorKind.NotFound"/>.</returns>
    internal static EngineError NotFound(AssetId id) => new(ErrorKind.NotFound, $"asset {id}: no mounted pack has it");

    /// <summary>The error of an asset whose kind has no loader.</summary>
    /// <param name="id">The asset's id.</param>
    /// <param name="kind">Its kind.</param>
    /// <returns>An error of kind <see cref="ErrorKind.Unsupported"/>.</returns>
    internal static EngineError NoLoader(AssetId id, AssetKind kind) =>
        new(ErrorKind.Unsupported, $"asset {id}: no loader is registered for its kind {kind}");

    // The error of an asset on a cycle. The ids are in the order of the cycle, each once, from any of them on.
    private static EngineError Cycle(AssetId id, List<AssetId> cycle)
    {
        int lowest = cycle.IndexOf(cycle.Min());
        List<AssetId> closed = [.. cycle[lowest..], .. cycle[..(lowest + 1)]];
        return new EngineError(
            ErrorKind.InvalidData,
            $"asset {id}: it depends on itself: {string.Join(" -> ", Name(closed, step => step.ToString()))}");
    }

    // The error of the asset that was asked for, when an asset that the walk came to has an error.
    private static EngineError Nest(AssetId root, AssetId failed, Dictionary<AssetId, AssetId> dependants, EngineError error)
    {
        List<AssetId> path = [];
        for (AssetId id = failed; id != root; id = dependants[id])
        {
            path.Add(id);
        }

        path.Reverse();
        string message = string.Join(' ', [.. Name(path, id => $"dependency {id} failed:"), error.Message]);
        return new EngineError(error.Kind, message, error.NativeCode);
    }

    // The text for each id of a path, with the middle of a long one left out.
    private static IEnumerable<string> Name(List<AssetId> path, Func<AssetId, string> name)
    {
        const int Half = MaxNamedIds / 2;
        int left = path.Count - MaxNamedIds;
        return left <= 0
            ? path.Select(name)
            : [.. path[..Half].Select(name), string.Create(CultureInfo.InvariantCulture, $"... ({left} more) ..."), .. path[^Half..].Select(name)];
    }

    /// <summary>The assets to load for one asset.</summary>
    /// <param name="assets">Their ids, each once, dependencies first.</param>
    /// <param name="dependants">For each of them, the asset in whose list the walk first found it.</param>
    internal sealed class Plan(List<AssetId> assets, Dictionary<AssetId, AssetId> dependants)
    {
        /// <summary>
        /// The ids of the assets to load, each once, and each after everything it depends on. The last one is the asset
        /// that was asked for.
        /// </summary>
        internal IReadOnlyList<AssetId> Assets { get; } = assets;

        /// <summary>Makes the error of the asset that was asked for, when one of <see cref="Assets"/> failed to load.</summary>
        /// <param name="failed">The first of <see cref="Assets"/> that failed.</param>
        /// <param name="error">Its error.</param>
        /// <returns>
        /// The error, with its kind and its native code, and its message nested in one for each dependency in between;
        /// <paramref name="error"/> as it is when the asset that was asked for failed itself.
        /// </returns>
        internal EngineError Fail(AssetId failed, EngineError error) => Nest(assets[^1], failed, dependants, error);
    }
}
