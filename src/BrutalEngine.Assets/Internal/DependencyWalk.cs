using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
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
/// <b>Problems.</b> The walk ends at the first one, which fails the asset that was asked for, as <see cref="AssetFailure"/>
/// describes. The message of a cycle names at most 16 ids, by the same rule.
/// </para>
/// </remarks>
internal static class DependencyWalk
{
    /// <summary>What the walk asks about assets. Every answer has to stay the same for a whole walk.</summary>
    internal interface ICatalogue
    {
        /// <summary>
        /// Whether an asset is loaded. The walk doesn't go into it then: its dependencies are loaded too, or were lost with the
        /// graphics device since.
        /// </summary>
        /// <param name="id">The asset's id.</param>
        /// <returns><see langword="true"/> when the asset is loaded.</returns>
        public bool IsLoaded(AssetId id);

        /// <summary>Gets why an asset has failed to load. The walk ends at the first one it comes to.</summary>
        /// <param name="id">The asset's id.</param>
        /// <param name="failure">The failure, when this returns <see langword="true"/>.</param>
        /// <returns><see langword="true"/> when the asset has failed and isn't unloaded yet.</returns>
        public bool TryGetFailure(AssetId id, [NotNullWhen(true)] out AssetFailure? failure);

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
    /// The assets to load; or the first problem, in <see cref="Plan.Problem"/>:
    /// <list type="bullet">
    /// <item><see cref="ErrorKind.InvalidData"/>: an asset depends on itself. The message names the cycle, starting and
    /// ending with its lowest id.</item>
    /// <item><see cref="ErrorKind.NotFound"/>: no mounted pack has a dependency.</item>
    /// <item><see cref="ErrorKind.Unsupported"/>: no loader is registered for the kind of a dependency.</item>
    /// <item>The error of a dependency that has failed already.</item>
    /// </list>
    /// </returns>
    internal static Plan Find(AssetId id, ICatalogue catalogue)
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
                return Fail(dependency, new AssetFailure(Cycle(dependency, [.. cycle])));
            }

            if (catalogue.IsLoaded(dependency) || !dependants.TryAdd(dependency, current))
            {
                continue;
            }

            if (catalogue.TryGetFailure(dependency, out AssetFailure? failure))
            {
                return Fail(dependency, failure);
            }

            if (!catalogue.TryGetKind(dependency, out AssetKind kind))
            {
                return Fail(dependency, new AssetFailure(NotFound(dependency)));
            }

            if (!catalogue.HasLoader(kind))
            {
                return Fail(dependency, new AssetFailure(NoLoader(dependency, kind)));
            }

            path.Add((dependency, 0));
            open.Add(dependency);
        }

        return new Plan(order, dependants);

        Plan Fail(AssetId failed, AssetFailure failure) => new([], dependants) { Problem = Nest(id, failed, dependants, failure) };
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
        AssetId[] closed = [.. cycle[lowest..], .. cycle[..(lowest + 1)]];
        return new EngineError(
            ErrorKind.InvalidData,
            $"asset {id}: it depends on itself: {string.Join(" -> ", AssetFailure.Name(closed, closed.Length, step => step.ToString()))}");
    }

    // The failure of the asset that was asked for, when an asset that the walk came to has failed.
    private static AssetFailure Nest(AssetId root, AssetId failed, Dictionary<AssetId, AssetId> dependants, AssetFailure failure)
    {
        List<AssetId> path = [];
        for (AssetId id = failed; id != root; id = dependants[id])
        {
            path.Add(id);
        }

        path.Reverse();
        return failure.Nest(path);
    }

    /// <summary>The assets to load for one asset.</summary>
    /// <param name="assets">Their ids, each once, dependencies first.</param>
    /// <param name="dependants">For each of them, the asset in whose list the walk first found it.</param>
    internal sealed class Plan(List<AssetId> assets, Dictionary<AssetId, AssetId> dependants)
    {
        /// <summary>
        /// The ids of the assets to load, each once, and each after everything it depends on. The last one is the asset
        /// that was asked for. Empty when there is a <see cref="Problem"/>.
        /// </summary>
        internal IReadOnlyList<AssetId> Assets { get; } = assets;

        /// <summary>Why the asset that was asked for can't be loaded; <see langword="null"/> when the walk found nothing.</summary>
        internal AssetFailure? Problem { get; init; }

        /// <summary>Makes the failure of the asset that was asked for, when one of <see cref="Assets"/> failed to load.</summary>
        /// <param name="failed">The first of <see cref="Assets"/> that failed.</param>
        /// <param name="failure">Its failure.</param>
        /// <returns>The failure, with the dependencies in between.</returns>
        internal AssetFailure Fail(AssetId failed, AssetFailure failure) => Nest(assets[^1], failed, dependants, failure);
    }
}
