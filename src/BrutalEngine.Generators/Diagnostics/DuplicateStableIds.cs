using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;

namespace BrutalEngine.Generators.Diagnostics;

/// <summary>
/// The components of a compilation whose stable ids collide (BE2004), found among the declarations that are otherwise
/// valid. None of them is emitted.
/// </summary>
/// <param name="FullNames">The full names of every component in a collision.</param>
/// <param name="Diagnostics">One BE2004 per component in a collision, at its identifier, naming it and another.</param>
internal sealed record DuplicateStableIds(EquatableArray<string> FullNames, EquatableArray<DiagnosticInfo> Diagnostics)
{
    /// <summary>
    /// Groups the valid components of <paramref name="checks"/> by stable id. In each group of two or more, ordered by
    /// full name (ordinal), every member is reported naming the group's first member, and the first names the second.
    /// </summary>
    public static DuplicateStableIds Find(ImmutableArray<ComponentCheck> checks)
    {
        List<string> names = [];
        List<DiagnosticInfo> diagnostics = [];
        IEnumerable<IGrouping<ulong, ComponentCheck>> collisions = checks
            .Where(static check => check.Model is not null)
            .GroupBy(static check => check.Model!.StableId)
            .Where(static group => group.Skip(1).Any());
        foreach (IGrouping<ulong, ComponentCheck> group in collisions)
        {
            ComponentCheck[] members = [.. group.OrderBy(static check => check.Model!.FullName, StringComparer.Ordinal)];
            string id = group.Key.ToString("X16", CultureInfo.InvariantCulture);
            for (int i = 0; i < members.Length; i++)
            {
                ComponentModel other = members[i == 0 ? 1 : 0].Model!;
                names.Add(members[i].Model!.FullName);
                diagnostics.Add(DiagnosticInfo.Create(
                    ComponentDiagnostics.DuplicateStableId, members[i].Location, members[i].Model!.FullName, other.FullName, id));
            }
        }

        return new DuplicateStableIds(new EquatableArray<string>([.. names]), new EquatableArray<DiagnosticInfo>([.. diagnostics]));
    }
}
