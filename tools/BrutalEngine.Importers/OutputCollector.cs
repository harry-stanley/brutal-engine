using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers.Meta;

namespace BrutalEngine.Importers;

/// <summary>
/// What one import made: its outputs, the ids of their names, why it can't have one of them, and what it reported. An
/// <see cref="ImportContext"/> fills it, and whoever runs the import reads it afterwards.
/// </summary>
/// <remarks>Not thread-safe: it belongs to one import, on one thread.</remarks>
internal sealed class OutputCollector
{
    /// <summary>The most diagnostics that are kept.</summary>
    internal const int MaxDiagnostics = 1000;

    private readonly IReadOnlyList<AssetMetaEntry> _sidecar;
    private readonly AssetKind _mainKind;
    private readonly bool _allowNewOutputs;
    private readonly ImportLimits _limits;

    // Every name that is known: those of the sidecar, then the new ones, with no id when they may not have one.
    private readonly Dictionary<string, AssetId> _ids = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, ImportOutput> _outputs = new(StringComparer.Ordinal);
    private readonly List<ImportDiagnostic> _diagnostics = [];

    private bool _hasWarning;

    /// <summary>Creates the collector of one import.</summary>
    /// <param name="sidecar">The assets in the source's sidecar, as <see cref="AssetMeta.Assets"/> has them. Not copied.</param>
    /// <param name="mainKind">The importer's <see cref="ImporterInfo.MainKind"/>.</param>
    /// <param name="allowNewOutputs">Whether a name that the sidecar doesn't list gets an id.</param>
    /// <param name="limits">The import's limits, already checked.</param>
    public OutputCollector(IReadOnlyList<AssetMetaEntry> sidecar, AssetKind mainKind, bool allowNewOutputs, ImportLimits limits)
    {
        _sidecar = sidecar;
        _mainKind = mainKind;
        _allowNewOutputs = allowNewOutputs;
        _limits = limits;
        foreach (AssetMetaEntry entry in sidecar)
        {
            _ids.Add(entry.Name, entry.Id);
        }
    }

    /// <summary>Gets why the first output that <see cref="Add"/> refused can't be had.</summary>
    /// <value>The failure of the import, whatever its importer returns; <see langword="null"/> when none was refused.</value>
    public EngineError? Failure { get; private set; }

    /// <summary>
    /// Gets what was reported first, in that order: at most <see cref="MaxDiagnostics"/>, and behind them the first warning
    /// and the first error when they came later.
    /// </summary>
    /// <value>Their messages aren't checked, as <see cref="ImportContext.Report"/> says.</value>
    public IReadOnlyList<ImportDiagnostic> Diagnostics => _diagnostics;

    /// <summary>Gets the first error that was reported. It is always among <see cref="Diagnostics"/>.</summary>
    /// <value>The failure of the import, whatever its importer returns; <see langword="null"/> when none was reported.</value>
    public ImportDiagnostic? FirstError { get; private set; }

    /// <summary>Gets how many diagnostics were reported and aren't among those.</summary>
    public int DroppedDiagnostics { get; private set; }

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
                return TooMany(name, $"a sidecar lists at most {AssetMeta.MaxAssets} assets, and this import has {_sidecar.Count} from the sidecar and {newNames} with new names");
            }

            id = _allowNewOutputs ? AssetId.NewId() : default;
            _ids.Add(name, id);
            if (id.IsNone)
            {
                Report(new ImportDiagnostic { Severity = DiagnosticSeverity.Error, Code = "BEC1011", Message = NoId(name) });
            }
        }

        return id.IsNone ? new EngineError(ErrorKind.InvalidData, NoId(name)) : id;
    }

    /// <summary>Keeps an output, or the first reason not to.</summary>
    /// <param name="output">The output. Its dependencies are copied, its data isn't.</param>
    /// <exception cref="ArgumentException">As <see cref="ImportContext.AddOutput"/> documents. Nothing has changed then.</exception>
    public void Add(ImportOutput output)
    {
        string name = output.Name ?? throw new ArgumentException("The output's name is null.", nameof(output));
        ThrowIfInvalid(name, nameof(output));
        string? mistake = _outputs.ContainsKey(name) ? "it has been added already"
            : output.Kind.IsDefault ? "it has no kind"
            : name.Length == 0 && output.Kind != _mainKind ? $"it has the kind {output.Kind}, and the importer declares {_mainKind} as its MainKind"
            : output.Dependencies is null ? "its dependencies are null; an empty list means none"
            : !_allowNewOutputs && _ids.GetValueOrDefault(name).IsNone ? "it has no id, and this import may not have new outputs; ask GetOutputId first, and return its failure"
            : null;
        if (mistake is not null)
        {
            throw new ArgumentException($"Can't add {Quoted(name)}: {mistake}.", nameof(output));
        }

        IReadOnlyList<AssetId> dependencies = [.. output.Dependencies!];

        // The id comes last: an output that is refused for another reason takes no new name.
        EngineError? refused =
            _outputs.Count == _limits.MaxOutputs ? TooMany(name, $"the import has the {_outputs.Count} outputs that MaxOutputs allows")
            : output.Data.Length > _limits.MaxOutputBytes ? new EngineError(
                ErrorKind.InvalidData,
                $"{Quoted(name)} is too long: it has {output.Data.Length} bytes, over the MaxOutputBytes of {_limits.MaxOutputBytes}")
            : GetId(name).TryGetError(out EngineError noName) ? noName
            : null;
        if (refused is not null)
        {
            Failure ??= refused;
            return;
        }

        _outputs.Add(name, output with { Dependencies = dependencies });
    }

    /// <summary>Keeps a diagnostic, or counts it when there are enough.</summary>
    /// <param name="diagnostic">The diagnostic.</param>
    /// <exception cref="ArgumentException">As <see cref="ImportContext.Report"/> documents.</exception>
    public void Report(ImportDiagnostic diagnostic)
    {
        string? mistake = !Enum.IsDefined(diagnostic.Severity) ? "severity isn't a DiagnosticSeverity"
            : diagnostic.Code is not { Length: >= 1 and <= 32 } || !diagnostic.Code.All(char.IsAsciiLetterOrDigit) ? "code isn't 1 to 32 ASCII letters and digits"
            : string.IsNullOrEmpty(diagnostic.Message) ? "message is null or empty"
            : null;
        if (mistake is not null)
        {
            throw new ArgumentException($"The diagnostic's {mistake}.", nameof(diagnostic));
        }

        // An import that fails because of an error shows it, however much was reported before it. So does one with a
        // warning, for a run in which warnings count as errors.
        bool isFirstError = FirstError is null && diagnostic.Severity == DiagnosticSeverity.Error;
        bool isFirstWarning = !_hasWarning && diagnostic.Severity == DiagnosticSeverity.Warning;
        FirstError = isFirstError ? diagnostic : FirstError;
        _hasWarning |= isFirstWarning;
        if (isFirstError || isFirstWarning || _diagnostics.Count < MaxDiagnostics)
        {
            _diagnostics.Add(diagnostic);
        }
        else
        {
            DroppedDiagnostics++;
        }
    }

    /// <summary>Gives the outputs that were kept.</summary>
    /// <returns>A new list in ordinal order of the names, so the main output is first.</returns>
    public IReadOnlyList<ImportOutput> GetOutputs() => [.. _outputs.Values];

    /// <summary>Gives the assets that the sidecar should list: those that were produced, and the main one.</summary>
    /// <returns>
    /// A new list that <see cref="AssetMeta.WithAssets"/> accepts, with one entry for each output that was kept: the
    /// sidecar's own as it is, or a new one for a new name. The main asset's entry is there without an output too, because
    /// a sidecar can't be without it.
    /// </returns>
    public IReadOnlyList<AssetMetaEntry> GetEntries() =>
    [
        .. _sidecar
            .Where(e => e.Name.Length == 0 || _outputs.ContainsKey(e.Name))
            .UnionBy(_outputs.Values.Select(o => new AssetMetaEntry(o.Name, _ids[o.Name], o.Kind)), e => e.Name, StringComparer.Ordinal)
            .OrderBy(e => e.Name, StringComparer.Ordinal),
    ];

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

    /// <summary>What a message calls an output with a valid name.</summary>
    internal static string Quoted(string name) => name.Length == 0 ? "the main output" : $"output '{name}'";
}
