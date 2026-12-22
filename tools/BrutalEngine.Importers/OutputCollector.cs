using System;
using System.Collections.Generic;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers.Meta;

namespace BrutalEngine.Importers;

/// <summary>
/// What one import made: the ids of its outputs' names, and what was reported about them. An <see cref="ImportContext"/>
/// fills it, and whoever runs the import reads it afterwards.
/// </summary>
/// <remarks>Not thread-safe: it belongs to one import, on one thread.</remarks>
internal sealed class OutputCollector
{
    private readonly IReadOnlyList<AssetMetaEntry> _sidecar;
    private readonly bool _allowNewOutputs;
    private readonly ImportLimits _limits;

    // Every name that is known: those of the sidecar, then the new ones, with no id when they may not have one.
    private readonly Dictionary<string, AssetId> _ids = new(StringComparer.Ordinal);
    private readonly List<ImportDiagnostic> _diagnostics = [];

    /// <summary>Creates the collector of one import.</summary>
    /// <param name="sidecar">The assets in the source's sidecar, as <see cref="AssetMeta.Assets"/> has them. Not copied.</param>
    /// <param name="allowNewOutputs">Whether a name that the sidecar doesn't list gets an id.</param>
    /// <param name="limits">The import's limits, already checked.</param>
    public OutputCollector(IReadOnlyList<AssetMetaEntry> sidecar, bool allowNewOutputs, ImportLimits limits)
    {
        _sidecar = sidecar;
        _allowNewOutputs = allowNewOutputs;
        _limits = limits;
        foreach (AssetMetaEntry entry in sidecar)
        {
            _ids.Add(entry.Name, entry.Id);
        }
    }

    /// <summary>Gets what was reported, in that order.</summary>
    public IReadOnlyList<ImportDiagnostic> Diagnostics => _diagnostics;

    /// <summary>Gives the id of an output's name.</summary>
    /// <param name="name">The name.</param>
    /// <returns>As <see cref="ImportContext.GetOutputId"/> documents.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or can't be an output's name.</exception>
    public Result<AssetId> GetId(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        ThrowIfInvalid(name, nameof(name));
        if (!_ids.TryGetValue(name, out AssetId id))
        {
            // Names that get no id count too, so that a source can't make this table grow without end.
            int newNames = _ids.Count - _sidecar.Count;
            if (newNames == _limits.MaxOutputs)
            {
                return TooMany(name, $"the import has used the {newNames} new names that MaxOutputs allows");
            }

            if (_ids.Count == AssetMeta.MaxAssets)
            {
                return TooMany(name, $"a sidecar lists at most {AssetMeta.MaxAssets} assets, and {_sidecar.Count} are in this one already");
            }

            id = _allowNewOutputs ? AssetId.NewId() : default;
            _ids.Add(name, id);
            if (id.IsNone)
            {
                _diagnostics.Add(new ImportDiagnostic { Severity = DiagnosticSeverity.Error, Code = "BEC1011", Message = NoId(name) });
            }
        }

        return id.IsNone ? new EngineError(ErrorKind.InvalidData, NoId(name)) : id;
    }

    private static void ThrowIfInvalid(string name, string paramName)
    {
        // The empty name is the main output's.
        if (name.Length > 0 && !AssetMeta.IsAssetName(name))
        {
            string what = ImportContext.IsQuotable(name) ? $"'{name}'" : $"A name of {name.Length} characters";
            throw new ArgumentException($"{what} can't be an output's name: it must be empty or match ^[a-z0-9][a-z0-9._-]{{0,63}}$.", paramName);
        }
    }

    private static string NoId(string name) => $"{Quoted(name)} has no id: run brutal-cook assets";

    private static EngineError TooMany(string name, string why) => new(ErrorKind.InvalidData, $"{Quoted(name)} is one too many: {why}");

    private static string Quoted(string name) => name.Length == 0 ? "the main output" : $"output '{name}'";
}
