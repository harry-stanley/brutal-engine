using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers;

/// <summary>
/// The importers a tool or a game's development build uses, and which of them a source file belongs to
/// (docs/design/asset-pipeline.md, section 2).
/// </summary>
/// <remarks>
/// <para>
/// A new registry is empty. Fill it, freeze it, then look importers up:
/// <code>
/// ImporterRegistry registry = new();
/// registry.Add(new HexMapImporter());
/// registry.Freeze();
/// </code>
/// </para>
/// <para>
/// <b>Threads.</b> Call <see cref="Add"/> and <see cref="Freeze"/> on one thread. A frozen registry never changes, and
/// any thread may use it.
/// </para>
/// <para>
/// <b>Allocation.</b> Any member may allocate: importers are looked up when sources are cooked, not in a frame.
/// </para>
/// </remarks>
public sealed class ImporterRegistry
{
    private readonly Dictionary<string, RegisteredImporter> _byId = new(StringComparer.Ordinal);

    private readonly Dictionary<string, RegisteredImporter> _byExtension = new(StringComparer.Ordinal);

    // Null until the registry is frozen. Volatile, so that a thread that sees the list sees the whole dictionaries too.
    private volatile IReadOnlyList<IImporter>? _importers;

    /// <summary>Creates an empty registry that isn't frozen.</summary>
    public ImporterRegistry()
    {
    }

    /// <summary>Gets whether <see cref="Freeze"/> was called.</summary>
    /// <value><see langword="false"/> while importers can be added, <see langword="true"/> once they can be looked up.</value>
    public bool IsFrozen => _importers is not null;

    /// <summary>Gets every importer of a frozen registry.</summary>
    /// <value>The importers in ordinal order of their ids: always the same read-only list.</value>
    /// <exception cref="InvalidOperationException">The registry isn't frozen.</exception>
    public IReadOnlyList<IImporter> Importers => _importers ?? throw NotFrozen();

    /// <summary>Gets the ids of the importers, as they declared them when they were added.</summary>
    /// <value>A new list in ordinal order, made without a call to any importer.</value>
    internal IReadOnlyList<string> Ids => [.. _byId.Keys.Order(StringComparer.Ordinal)];

    /// <summary>Adds an importer, which claims its id and all its extensions for itself.</summary>
    /// <param name="importer">
    /// The importer. Its <see cref="IImporter.Info"/> is read once, here, and the registry keeps a copy, the extensions
    /// included: what the importer declares later changes nothing.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="importer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <see cref="IImporter.Info"/> is <see langword="null"/> or breaks a rule in the descriptions of its properties. The
    /// message names the importer's type and the first broken rule.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The registry is frozen; or another importer has the id or one of the extensions. The message then names the id, or
    /// the first such extension, and the types of both importers.
    /// </exception>
    /// <remarks>
    /// The checks are made in this order: <see langword="null"/>, frozen, the rules, the id, the extensions. Frozen is
    /// checked again after the rules, so an importer whose <see cref="IImporter.Info"/> freezes this registry is refused
    /// too. An exception from <see cref="IImporter.Info"/> or its list of extensions isn't caught. Whatever is thrown,
    /// nothing is added.
    /// </remarks>
    public void Add(IImporter importer)
    {
        ArgumentNullException.ThrowIfNull(importer);
        ThrowIfFrozen(importer);
        ImporterInfo info = ReadInfo(importer);

        // Reading the declaration ran the importer's own code, which may have frozen this registry.
        ThrowIfFrozen(importer);
        if (_byId.TryGetValue(info.Id, out RegisteredImporter? owner))
        {
            throw new InvalidOperationException(
                $"{importer.GetType()} can't be registered: {owner.Importer.GetType()} already has the id '{info.Id}'");
        }

        // Every extension is checked before anything is added, so a clash leaves nothing behind.
        foreach (string extension in info.Extensions)
        {
            if (_byExtension.TryGetValue(extension, out owner))
            {
                throw new InvalidOperationException(
                    $"{importer.GetType()} can't be registered: {owner.Importer.GetType()} already claims the extension '{extension}'");
            }
        }

        RegisteredImporter added = new(importer, info);
        _byId.Add(info.Id, added);
        foreach (string extension in info.Extensions)
        {
            _byExtension.Add(extension, added);
        }
    }

    /// <summary>Ends the adding: from now on the registry never changes, and importers can be looked up.</summary>
    /// <remarks>Does nothing when the registry is frozen already.</remarks>
    public void Freeze() =>
        _importers ??= [.. _byId.Values.OrderBy(r => r.Info.Id, StringComparer.Ordinal).Select(r => r.Importer)];

    /// <summary>Finds the importer with an id, such as the one a <c>.meta</c> sidecar names.</summary>
    /// <param name="id">The id, compared ordinally. Text that can't be an id is an id nobody has.</param>
    /// <param name="importer">The importer; <see langword="null"/> when there is none.</param>
    /// <returns>Whether the registry has an importer with this id.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> is <see langword="null"/>. Checked first.</exception>
    /// <exception cref="InvalidOperationException">The registry isn't frozen.</exception>
    public bool TryGetById(string id, [NotNullWhen(true)] out IImporter? importer)
    {
        importer = FindById(id)?.Importer;
        return importer is not null;
    }

    /// <summary>
    /// Finds the importer a source file belongs to: the one that claims the longest extension the file's name ends with.
    /// </summary>
    /// <param name="source">
    /// The file's path. Only its last segment counts. ASCII letters match in either case, so <c>hero.PNG</c> has the
    /// extension <c>.png</c>; no other character is folded. An extension needs something in front of it: a file called
    /// just <c>.png</c> doesn't have the extension <c>.png</c>.
    /// </param>
    /// <param name="importer">The importer; <see langword="null"/> when there is none.</param>
    /// <returns>
    /// Whether an importer claims the file. Always <see langword="false"/> for a mount's root, which has no name.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="source"/> is <c>default(VfsPath)</c>. Checked first.</exception>
    /// <exception cref="InvalidOperationException">The registry isn't frozen.</exception>
    public bool TryGetForPath(VfsPath source, [NotNullWhen(true)] out IImporter? importer)
    {
        importer = FindForPath(source)?.Importer;
        return importer is not null;
    }

    /// <summary><see cref="TryGetById"/>, giving what the importer declared as well.</summary>
    /// <param name="id">The id.</param>
    /// <returns>The importer and its declaration, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The registry isn't frozen.</exception>
    internal RegisteredImporter? FindById(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return IsFrozen ? _byId.GetValueOrDefault(id) : throw NotFrozen();
    }

    /// <summary><see cref="TryGetForPath"/>, giving what the importer declared as well.</summary>
    /// <param name="source">The file's path.</param>
    /// <returns>The importer and its declaration, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="source"/> is <c>default(VfsPath)</c>.</exception>
    /// <exception cref="InvalidOperationException">The registry isn't frozen.</exception>
    internal RegisteredImporter? FindForPath(VfsPath source)
    {
        if (source.IsDefault)
        {
            throw new ArgumentException("The source is default(VfsPath), which is not a path.", nameof(source));
        }

        if (!IsFrozen)
        {
            throw NotFrozen();
        }

        // Two extensions of the same length can't both end one name, so the dictionary's order decides nothing.
        ReadOnlySpan<char> name = source.Name;
        RegisteredImporter? longest = null;
        int length = 0;
        foreach ((string extension, RegisteredImporter candidate) in _byExtension)
        {
            if (extension.Length > length
                && name.Length > extension.Length
                && Ascii.EqualsIgnoreCase(name[^extension.Length..], extension))
            {
                longest = candidate;
                length = extension.Length;
            }
        }

        return longest;
    }

    /// <summary>Refuses an importer when the registry is frozen.</summary>
    /// <param name="importer">The importer.</param>
    /// <exception cref="InvalidOperationException">The registry is frozen.</exception>
    private void ThrowIfFrozen(IImporter importer)
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException($"{importer.GetType()} can't be registered: the registry is frozen");
        }
    }

    /// <summary>Reads an importer's declaration, once, and checks it.</summary>
    /// <param name="importer">The importer.</param>
    /// <returns>A copy of the declaration that follows every rule and that the importer can't change.</returns>
    /// <exception cref="ArgumentException">There is no declaration, or it breaks a rule.</exception>
    private static ImporterInfo ReadInfo(IImporter importer)
    {
        ImporterInfo info = importer.Info
            ?? throw new ArgumentException($"{importer.GetType()} can't be registered: its Info is null", nameof(importer));

        // The list of extensions is the importer's own and can change at any time, so only the copy is checked and kept.
        if (info.Extensions is { } extensions)
        {
            info = info with { Extensions = [.. extensions] };
        }

        return ImporterInfoRules.Check(info) is { } broken
            ? throw new ArgumentException($"{importer.GetType()} can't be registered: {broken}", nameof(importer))
            : info;
    }

    private static InvalidOperationException NotFrozen() =>
        new("The registry isn't frozen: add every importer, then call Freeze before looking one up");
}
