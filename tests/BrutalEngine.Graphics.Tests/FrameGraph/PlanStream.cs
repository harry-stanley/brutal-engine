using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;
using BrutalEngine.Graphics.Recording;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>
/// A plan's records with the planner's barrier records left out: what rows that pin recording, uploads or clears read,
/// now that every plan carries barriers. The frame-graph rows pin the barriers themselves.
/// </summary>
internal static class PlanStream
{
    /// <summary>Copies every record of a plan but its <see cref="CommandKind.Barrier"/> records, in order.</summary>
    public static byte[] WithoutBarriers(ReadOnlySpan<byte> plan)
    {
        var records = new List<byte>(plan.Length);
        for (int offset = 0; offset < plan.Length;)
        {
            int size = UsageDerivation.RecordSize(plan, offset);
            if (MemoryMarshal.Read<CommandRecordHeader>(plan[offset..]).Kind != CommandKind.Barrier)
            {
                records.AddRange(plan.Slice(offset, size));
            }

            offset += size;
        }

        return [.. records];
    }
}
