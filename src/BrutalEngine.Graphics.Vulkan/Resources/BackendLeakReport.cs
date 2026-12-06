using System;
using Brutal.VulkanApi.Vma;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Vulkan.Memory;

namespace BrutalEngine.Graphics.Vulkan.Resources;

/// <summary>
/// The backend's own leak report at device disposal (docs/design/graphics-vulkan.md section 6, "The resource tracker and
/// leak report", and section 5's shutdown order): destroys every object still in the backend's tables, logging each one,
/// and checks that VMA holds no allocation once they are gone.
/// </summary>
/// <remarks>
/// <para>
/// The front end destroys everything it created before it disposes the device (its own leak report, graphics note
/// section 13), so an entry left here is a backend leak: each is logged at <c>Error</c> as
/// <c>Backend leak: texture 'atlas' was still alive at disposal and is destroyed now</c>, with <c>(unnamed)</c> in place
/// of a missing name. The device sweeps the kinds in section 5's order, each kind newest first.
/// </para>
/// <para>
/// Stateless; called on the device's owner thread at disposal, after the device is idle and before the allocator is
/// destroyed. May allocate (log text).
/// </para>
/// </remarks>
internal static class BackendLeakReport
{
    /// <summary>Destroys and logs every texture, then every buffer, still in their tables.</summary>
    /// <param name="textures">The device's textures.</param>
    /// <param name="buffers">The device's buffers.</param>
    /// <param name="log">Where each leak is logged (the device's <c>Graphics.Vulkan</c> category).</param>
    /// <returns>
    /// How many objects were destroyed (each factory's <c>Destroy</c> returned <see langword="true"/>). Both tables are
    /// empty afterwards unless a <c>Destroy</c> left its entry behind, as the remarks of
    /// <see cref="DestroyAll{TEntry}(ObjectTable{TEntry}, string, Func{TEntry, string?}, Func{ulong, bool}, LogCategory)"/> describe.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="textures"/> or <paramref name="buffers"/> is <see langword="null"/>.</exception>
    public static int DestroyAll(TextureFactory textures, BufferFactory buffers, LogCategory log)
    {
        ArgumentNullException.ThrowIfNull(textures);
        ArgumentNullException.ThrowIfNull(buffers);
        int destroyed = DestroyAll(textures.Table, "texture", texture => texture.Description.DebugName, textures.Destroy, log);
        return destroyed + DestroyAll(buffers.Table, "buffer", buffer => buffer.Name, buffers.Destroy, log);
    }

    /// <summary>Destroys and logs, newest first, every object of one kind still in its table.</summary>
    /// <typeparam name="TEntry">The table's entry.</typeparam>
    /// <param name="table">The kind's table.</param>
    /// <param name="kind">The kind's name in the log line, such as <c>texture view</c>.</param>
    /// <param name="name">Reads an entry's debug name; <see langword="null"/> or empty logs <c>(unnamed)</c>.</param>
    /// <param name="destroy">Destroys one object by id and removes it from <paramref name="table"/>; <see langword="true"/> when it did.</param>
    /// <param name="log">Where each leak is logged (the device's <c>Graphics.Vulkan</c> category), before its destroy.</param>
    /// <returns>
    /// How many calls of <paramref name="destroy"/> returned <see langword="true"/>. The table is empty afterwards unless a
    /// call left its entry behind (see remarks).
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="table"/>, <paramref name="kind"/>, <paramref name="name"/> or <paramref name="destroy"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// The loop takes the newest entry and destroys it, at most as many times as the table held entries when it started.
    /// So if a <c>Destroy</c> ever failed to remove a live entry, disposal would still end instead of looping forever:
    /// that entry is logged again on each remaining step and stays in the table, and so does every older entry of the
    /// kind, which the loop never reaches. The factories' <c>Destroy</c> returns <see langword="false"/> only for an id
    /// that isn't in the table, so the path is unreachable from the device.
    /// </remarks>
    public static int DestroyAll<TEntry>(ObjectTable<TEntry> table, string kind, Func<TEntry, string?> name, Func<ulong, bool> destroy, LogCategory log)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(destroy);
        int destroyed = 0;
        int left = table.Count;
        for (int step = 0; step < left && TryGetNewest(table, out ulong id, out TEntry entry); step++)
        {
            log.Error($"Backend leak: {kind} {Quoted(name(entry))} was still alive at disposal and is destroyed now");
            destroyed += destroy(id) ? 1 : 0;
        }

        return destroyed;
    }

    /// <summary>Counts the allocations VMA still holds (<c>vmaCalculateStatistics</c>, <c>Brutal.Vulkan.Vma/Generated/VmaAllocatorEx.gen.cs:88</c>).</summary>
    /// <param name="vma">The device's allocator.</param>
    /// <param name="log">Where a non-zero count is logged, at <c>Error</c>, as <c>Backend bug: VMA still holds allocations that no backend table tracks (count 1)</c>.</param>
    /// <returns>
    /// The allocation count over every memory type. After <see cref="DestroyAll"/> anything but 0 is a backend bug: an
    /// allocation that no table tracks. The backend's tests read this count.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="vma"/> is the null handle.</exception>
    public static uint VmaAllocationCount(VmaHandle vma, LogCategory log)
    {
        if (vma.IsNull)
        {
            throw new ArgumentException("The allocator is the null handle.", nameof(vma));
        }

        vma.CalculateStatistics(out VmaTotalStatistics statistics);
        uint count = statistics.Total.Statistics.AllocationCount;
        if (count != 0)
        {
            log.Error($"Backend bug: VMA still holds allocations that no backend table tracks (count {count})");
        }

        return count;
    }

    private static bool TryGetNewest<TEntry>(ObjectTable<TEntry> table, out ulong id, out TEntry entry)
    {
        foreach ((ulong Id, TEntry Entry) newest in table)
        {
            (id, entry) = newest;
            return true;
        }

        (id, entry) = (0, default!);
        return false;
    }

    private static string Quoted(string? name) => string.IsNullOrEmpty(name) ? "(unnamed)" : "'" + name + "'";
}
