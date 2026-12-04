using System;
using System.Collections.Generic;
using System.Linq;

namespace BrutalEngine.Runtime.Tests.Modules;

/// <summary>Builds module descriptions from a compact text form, so test rows stay readable and serialisable.</summary>
internal static class ModuleSpec
{
    /// <summary>
    /// Parses space-separated modules in registration order, each <c>name</c> or <c>name:dependency,dependency</c>; for
    /// example <c>"app:render,audio render audio"</c>.
    /// </summary>
    public static ModuleInfo[] Parse(string spec) =>
        [.. spec.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Module)];

    /// <summary>The space-separated names of the modules at <paramref name="indices"/>.</summary>
    public static string Names(IReadOnlyList<ModuleInfo> modules, IEnumerable<int> indices) =>
        string.Join(' ', indices.Select(index => modules[index].Name));

    /// <summary>The index of the module named <paramref name="name"/>.</summary>
    public static int IndexOf(IReadOnlyList<ModuleInfo> modules, string name) =>
        modules.Select((module, index) => (module, index)).Single(pair => pair.module.Name == name).index;

    private static ModuleInfo Module(string entry)
    {
        string[] parts = entry.Split(':');
        return new ModuleInfo { Name = parts[0], DependsOn = parts.Length == 1 ? [] : parts[1].Split(',') };
    }
}
