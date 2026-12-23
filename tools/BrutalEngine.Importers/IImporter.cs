using System;
using System.Text.Json;
using BrutalEngine.Core;

namespace BrutalEngine.Importers;

/// <summary>
/// Turns one kind of source file into cooked assets (docs/design/asset-pipeline.md, section 2). A project implements
/// this for its own formats, as the engine does for the formats it supports.
/// </summary>
/// <remarks>
/// <para>
/// Register one in an <see cref="ImporterRegistry"/>. <see cref="SourceImport.Run"/> then calls it for every source whose
/// sidecar names it.
/// </para>
/// <para>
/// <b>Threads.</b> An importer is thread-safe: several threads call it at once, for different sources. When it starts
/// threads of its own, it waits for each of them before it returns, and catches what they throw. Nobody else can: an
/// exception on such a thread ends the process, and with it the import of every other source.
/// </para>
/// <para>
/// <b>Failures.</b> A problem with the source or its settings is a failed result, never an exception: the source's
/// assets aren't cooked, and the error's message says why. An exception is a bug in the importer.
/// </para>
/// <para>
/// <b>Inputs.</b> Everything an import reads comes through its <see cref="ImportContext"/>, so that whoever runs it
/// knows what the output depends on. An importer opens no files itself, and its output doesn't depend on the clock,
/// random numbers, the environment, the machine's culture or the order of an unordered collection: the same inputs give
/// the same bytes on every machine. So it computes its output with integers, or with <c>+ - * /</c> and
/// <c>Math.Sqrt</c> in a fixed order: the last bits of <c>Math.Sin</c>, <c>Exp</c>, <c>Pow</c> and other functions the C
/// runtime computes differ between Windows and Linux.
/// </para>
/// <para>
/// <b>Versions.</b> Raise <see cref="ImporterInfo.Version"/> in the same commit as any change that can give other output
/// bytes for the same inputs. It is how a tool that keeps cooked assets can tell which of them are out of date.
/// </para>
/// <para><b>Allocation.</b> Both methods may allocate: they run when sources are cooked, not in a frame.</para>
/// </remarks>
public interface IImporter
{
    /// <summary>
    /// Gets what the importer declares about itself. Read when the importer is registered, and what it says then counts. The
    /// message about a sidecar with an unknown importer reads the id again, to name the ones there are.
    /// </summary>
    public ImporterInfo Info { get; }

    /// <summary>
    /// Checks a sidecar's settings and gives them in their canonical form, at the importer's current
    /// <see cref="ImporterInfo.SettingsVersion"/>.
    /// </summary>
    /// <param name="settings">The settings: a JSON object. Valid only during this call.</param>
    /// <param name="settingsVersion">
    /// The version the settings follow, from 1 to <see cref="ImporterInfo.SettingsVersion"/>. Settings of a lower
    /// version are migrated.
    /// </param>
    /// <returns>
    /// The canonical settings: one JSON object as UTF-8, without the settings that have their default value, so
    /// <c>{}</c> stays <c>{}</c> when every setting has a default. Settings that mean the same give the same bytes. Or a
    /// failure: <see cref="ErrorKind.InvalidData"/> naming the setting that has a wrong name, type or value.
    /// </returns>
    public Result<ReadOnlyMemory<byte>> NormalizeSettings(JsonElement settings, int settingsVersion);

    /// <summary>Imports one source.</summary>
    /// <param name="context">
    /// The source and what the import may use. Valid only during this call, on the thread that makes it.
    /// </param>
    /// <returns>
    /// Success; or why the source can't be imported: <see cref="ErrorKind.InvalidData"/> for a bad source,
    /// <see cref="ErrorKind.Unsupported"/> for a valid one that uses something the importer doesn't support, or
    /// <see cref="ErrorKind.Cancelled"/> for an import that stopped early because its
    /// <see cref="ImportContext.CancellationToken"/> was cancelled.
    /// </returns>
    public Result Import(ImportContext context);
}
