using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Assets;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers;

/// <summary>
/// What the outputs of an import must be, beyond what <see cref="ImportContext.AddOutput"/> checks of each one: together,
/// and compared with the sidecar (docs/design/asset-pipeline.md, section 2).
/// </summary>
internal static class OutputRules
{
    /// <summary>Checks the outputs of an import whose importer returned success.</summary>
    /// <param name="outputs">The outputs, as <see cref="OutputCollector.GetOutputs"/> gives them.</param>
    /// <param name="entries">Their entries in the sidecar, as <see cref="OutputCollector.GetEntries"/> gives them.</param>
    /// <param name="source">The source's path.</param>
    /// <param name="sidecar">The sidecar's path.</param>
    /// <returns>
    /// An error for every broken rule, in this order; empty when the outputs may be used:
    /// <list type="number">
    /// <item><description>The main output is there. <c>BEC0004</c>.</description></item>
    /// <item><description>
    /// Each output has the kind that the sidecar lists it with. <c>BEC1007</c>, which names the sidecar as its file.
    /// </description></item>
    /// <item><description>
    /// No output depends on the default id or on itself, or lists a dependency twice. <c>BEC0004</c>, at most one for each
    /// of the three and each output. It may depend on another output of the import.
    /// </description></item>
    /// </list>
    /// </returns>
    public static IReadOnlyList<ImportDiagnostic> Check(
        IReadOnlyList<ImportOutput> outputs,
        IReadOnlyList<AssetMetaEntry> entries,
        VfsPath source,
        VfsPath sidecar)
    {
        List<ImportDiagnostic> broken = [];
        if (!outputs.Any(o => o.Name.Length == 0))
        {
            broken.Add(Error("BEC0004", "the main output is missing: the importer returned success without adding it", source));
        }

        var listed = entries.ToDictionary(e => e.Name, StringComparer.Ordinal);
        foreach (ImportOutput output in outputs)
        {
            AssetKind kind = listed[output.Name].Kind;
            if (output.Kind != kind)
            {
                broken.Add(Error("BEC1007", $"{OutputCollector.Quoted(output.Name)} has the kind {output.Kind}, and the sidecar lists it as {kind}", sidecar));
            }
        }

        foreach (ImportOutput output in outputs)
        {
            string name = OutputCollector.Quoted(output.Name);
            if (output.Dependencies.Any(d => d.IsNone))
            {
                broken.Add(Error("BEC0004", $"{name} depends on the default id, which no asset has", source));
            }

            if (output.Dependencies.Contains(listed[output.Name].Id))
            {
                broken.Add(Error("BEC0004", $"{name} depends on itself", source));
            }

            HashSet<AssetId> seen = [];
            foreach (AssetId dependency in output.Dependencies)
            {
                if (!seen.Add(dependency) && !dependency.IsNone)
                {
                    broken.Add(Error("BEC0004", $"{name} lists the dependency {dependency} more than once", source));
                    break;
                }
            }
        }

        return broken;
    }

    private static ImportDiagnostic Error(string code, string message, VfsPath file) =>
        new() { Severity = DiagnosticSeverity.Error, Code = code, Message = message, File = file };
}
