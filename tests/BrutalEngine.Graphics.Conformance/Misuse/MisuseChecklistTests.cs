using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Misuse;

/// <summary>
/// Checks <see cref="MisuseChecklist"/> from metadata and the note itself. No <c>Gpu</c> trait: nothing here needs a
/// driver, so the build-and-test job runs it too.
/// </summary>
public sealed class MisuseChecklistTests
{
    // Every entry names a test of this assembly that exists (a public method with [Fact] or [Theory] on a type of that
    // name), and its row, when it names one, is a row of that theory's member data.
    [Fact]
    public void Checklist_EveryEntryNamesAnExistingTest()
    {
        List<string> problems = [];
        foreach (MisuseChecklist.Entry entry in MisuseChecklist.Entries)
        {
            string? problem = Find(entry);
            if (problem is not null)
            {
                problems.Add($"{entry.Test}({entry.Row}): {problem}");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    // Every MisuseTests row is the row of some entry, and no entry is listed twice.
    [Fact]
    public void Checklist_CitesEveryMisuseRowOnce()
    {
        HashSet<string> cited = [.. MisuseChecklist.Entries.Where(e => e.Test.StartsWith(nameof(MisuseTests) + ".", StringComparison.Ordinal)).Select(e => e.Row!)];
        IEnumerable<string> rows = MisuseTests.Rows.Keys.Concat(MisuseTests.WindowRows.Keys).Concat(MisuseTests.LostRows.Keys);

        string[] uncited = [.. rows.Where(row => !cited.Contains(row))];
        MisuseChecklist.Entry[] repeated = [.. MisuseChecklist.Entries.GroupBy(e => e).Where(g => g.Count() > 1).Select(g => g.Key)];

        Assert.True(uncited.Length == 0, "not cited: " + string.Join(", ", uncited));
        Assert.True(repeated.Length == 0, "listed twice: " + string.Join(", ", repeated.Select(e => e.ToString())));
    }

    // Every quote is in the note, in the section the entry names (from its heading to the next heading): a number names a
    // numbered heading, any other text an unnumbered heading exactly; a heading the note doesn't have fails the row.
    [Fact]
    public void Checklist_EveryQuoteIsInItsSection()
    {
        string note = File.ReadAllText(NotePath()).ReplaceLineEndings("\n");
        List<string> missing = [];
        foreach (MisuseChecklist.Entry entry in MisuseChecklist.Entries)
        {
            string heading = entry.Section.All(char.IsAsciiDigit) ? $"\n## {entry.Section}. " : $"\n## {entry.Section}\n";
            int start = note.IndexOf(heading, StringComparison.Ordinal);
            int end = start < 0 ? -1 : note.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
            if (start < 0 || note.AsSpan(start, (end < 0 ? note.Length : end) - start).IndexOf(entry.Quote, StringComparison.Ordinal) < 0)
            {
                missing.Add($"section {entry.Section}: \"{entry.Quote}\"");
            }
        }

        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }

    // Why the entry's test or row can't be found, or null when it is there.
    private static string? Find(MisuseChecklist.Entry entry)
    {
        string[] parts = entry.Test.Split('.');
        Type[] types = [.. typeof(MisuseChecklistTests).Assembly.GetTypes().Where(t => parts.Length == 2 && t.Name == parts[0])];
        if (types.Length != 1)
        {
            return $"{types.Length} types named {parts[0]}";
        }

        MethodInfo? method = types[0].GetMethod(parts[1], BindingFlags.Public | BindingFlags.Instance);
        if (method is null || (method.GetCustomAttribute<FactAttribute>() is null))
        {
            return "no such test method";
        }

        if (entry.Row is null)
        {
            return null;
        }

        MemberDataAttribute? data = method.GetCustomAttribute<MemberDataAttribute>();
        if (data is null)
        {
            return "a row of a test without member data";
        }

        MemberInfo? member = types[0].GetMember(data.MemberName, BindingFlags.Public | BindingFlags.Static).SingleOrDefault();
        object? rows = member switch
        {
            PropertyInfo property => property.GetValue(null),
            FieldInfo field => field.GetValue(null),
            _ => null,
        };
        foreach (object? row in rows as IEnumerable ?? Array.Empty<object>())
        {
            object?[] arguments = row is ITheoryDataRow theoryRow ? theoryRow.GetData() : (object?[])row!;
            if (arguments.Length > 0 && arguments[0]?.ToString() == entry.Row)
            {
                return null;
            }
        }

        return $"no row {entry.Row} in {data.MemberName}";
    }

    // docs/design/graphics.md, found from the test's output directory up through the repository.
    private static string NotePath()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string path = Path.Combine(directory.FullName, "docs", "design", "graphics.md");
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new FileNotFoundException("docs/design/graphics.md isn't in any directory above the test's.", AppContext.BaseDirectory);
    }
}
