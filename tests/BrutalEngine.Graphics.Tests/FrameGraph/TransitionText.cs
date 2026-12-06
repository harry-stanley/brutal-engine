using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>A text form of uses, transitions and plans that the frame-graph rows compare exactly.</summary>
/// <remarks>
/// A transition reads <c>b5 CopyDestination&gt;VertexBuffer</c> for buffer 5, or
/// <c>t7[m0+2,l1+1] ColorTarget&gt;SampledRead@F</c> for texture 7's mips 0-1 of layer 1; shader stages print as
/// <c>@V</c>, <c>@F</c>, <c>@C</c> and their combinations, only when not None. A use reads the same with one state. A plan
/// reads one line per record: the kind, and for a barrier its transitions after a colon, joined by <c>"; "</c>.
/// </remarks>
internal static class TransitionText
{
    public static string Text(in ResourceTransition t) =>
        $"{Resource(t.Resource, t.IsTexture, t.BaseMipLevel, t.MipLevelCount, t.BaseArrayLayer, t.ArrayLayerCount)} {t.Before}{Stages(t.BeforeStages)}>{t.After}{Stages(t.AfterStages)}";

    public static string Text(in ResourceUse u) =>
        $"{Resource(u.Resource, u.IsTexture, u.Range.BaseMipLevel, u.Range.MipLevelCount, u.Range.BaseArrayLayer, u.Range.ArrayLayerCount)} {u.State}{Stages(u.Stages)}";

    public static List<string> Texts(ReadOnlySpan<ResourceTransition> transitions) => [.. transitions.ToArray().Select(t => Text(t))];

    public static List<string> Texts(ReadOnlySpan<ResourceUse> uses) => [.. uses.ToArray().Select(u => Text(u))];

    public static string Stages(ShaderStages stages) => stages == ShaderStages.None ? string.Empty
        : "@" + ((stages & ShaderStages.Vertex) != 0 ? "V" : string.Empty) + ((stages & ShaderStages.Fragment) != 0 ? "F" : string.Empty)
            + ((stages & ShaderStages.Compute) != 0 ? "C" : string.Empty);

    /// <summary>One line per record of a stream.</summary>
    public static List<string> Lines(ReadOnlySpan<byte> stream)
    {
        var lines = new List<string>();
        var reader = new CommandReader(stream);
        while (reader.MoveNext())
        {
            lines.Add(reader.Kind == CommandKind.Barrier
                ? "Barrier: " + string.Join("; ", reader.Trailing<ResourceTransition>().ToArray().Select(t => Text(t)))
                : reader.Kind.ToString());
        }

        return lines;
    }

    private static string Resource(ulong id, bool isTexture, int mip, int mips, int layer, int layers) => isTexture
        ? string.Create(CultureInfo.InvariantCulture, $"t{id}[m{mip}+{mips},l{layer}+{layers}]")
        : string.Create(CultureInfo.InvariantCulture, $"b{id}");
}
