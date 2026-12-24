using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Importers.Meta;

namespace BrutalEngine.Importers;

/// <summary>What <see cref="SourceImport.Run"/> made of a source, or why it couldn't.</summary>
/// <remarks>
/// As <see cref="SourceImport.Run"/> returns it, immutable and safe to use from any thread, as long as nothing changes the
/// memory of the outputs. Equality is compiler-generated: the lists and the exception compare by reference, not by
/// content. <see cref="object.ToString"/> is compiler-generated too, and has the text of the <see cref="Exception"/>, which
/// is the importer's own code and can throw.
/// </remarks>
public sealed record SourceImportResult
{
    /// <summary>Gets why the import failed.</summary>
    /// <value>
    /// <see langword="null"/> when it succeeded. The message can be text of the importer, which isn't checked, so treat it as
    /// the messages of the <see cref="Diagnostics"/> before you print it.
    /// </value>
    public EngineError? Error { get; init; }

    /// <summary>Gets what the importer threw, for its stack.</summary>
    /// <value>
    /// The exception behind a <c>BEC0002</c> among the <see cref="Diagnostics"/>; <see langword="null"/> after every other
    /// failure, a cancelled run included, and after a success. It can keep the importer's assembly in memory, so a program
    /// that unloads importers has to let go of the result first. Its message and its text are the importer's code, and
    /// reading them can throw.
    /// </value>
    public Exception? Exception { get; init; }

    /// <summary>Gets the sidecar as it should be.</summary>
    /// <value>
    /// After a success, the sidecar with the importer's current settings version, the settings in their canonical form, and
    /// the assets that were produced, new ones included. An asset that wasn't produced isn't in it, except the main one,
    /// which a sidecar can't be without. Once this is written, the id of such an asset is gone, and an output of its name
    /// that comes back later gets another one. After a failure, the sidecar as it was read, or <see langword="null"/> when
    /// it couldn't be.
    /// </value>
    public AssetMeta? Meta { get; init; }

    /// <summary>Gets whether the sidecar's file should be written again.</summary>
    /// <value>
    /// Whether what <see cref="AssetMeta.ToJson"/> gives for <see cref="Meta"/> differs from the bytes of the file, by its
    /// layout alone too. Always <see langword="false"/> after a failure.
    /// </value>
    public bool MetaChanged { get; init; }

    /// <summary>Gets the cooked assets.</summary>
    /// <value>In ordinal order of their names, so the main one is first; empty after a failure.</value>
    public required IReadOnlyList<ImportOutput> Outputs { get; init; }

    /// <summary>Gets everything that was read, and what was looked for in vain. The outputs depend on it.</summary>
    /// <value>
    /// In ordinal order of the paths, each path once. The sidecar is always among them, unless the file system couldn't say
    /// what is there. So is the source after a success, with its hash, whether or not the importer read it. After a failure,
    /// what was read until then: the source can be imported again once one of them changes. After an
    /// <see cref="ErrorKind.Io"/> or <see cref="ErrorKind.Unavailable"/>, the file that couldn't be read may not be among
    /// them, so try again without waiting for a change.
    /// </value>
    public required IReadOnlyList<ImportRead> Reads { get; init; }

    /// <summary>Gets the problems to show to people.</summary>
    /// <value>
    /// In the order they were reported, also after a failure, which always has an error among them. That can be another one
    /// than <see cref="Error"/>, because an importer can report one problem and return another, so show both. Of what the
    /// importer reported, the first 1,000, and behind them the first warning and the first error if they came later; a last
    /// <c>BEC0004</c> says how many more there were. The importer's messages aren't checked: they can have line breaks and
    /// control characters and be of any length, so escape and cut them before you print them.
    /// </value>
    public required IReadOnlyList<ImportDiagnostic> Diagnostics { get; init; }
}
