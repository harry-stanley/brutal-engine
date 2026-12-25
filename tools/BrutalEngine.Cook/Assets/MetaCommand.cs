using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using BrutalEngine.Core;
using BrutalEngine.Importers;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Cook.Assets;

/// <summary>
/// The <c>meta</c> verb: creates the sidecar of each file it is given (docs/design/asset-pipeline.md, section 4). The
/// dispatcher doesn't have it yet.
/// </summary>
internal static class MetaCommand
{
    /// <summary>Creates the sidecars that are missing. None is changed.</summary>
    /// <param name="options">The files, and the importer and the settings to use for all of them.</param>
    /// <param name="registry">
    /// Every importer, frozen. The assemblies of <see cref="MetaOptions.Importers"/> aren't looked at here: whoever makes the
    /// registry loads them.
    /// </param>
    /// <param name="stdout">Gets nothing.</param>
    /// <param name="stderr">
    /// Gets the lines, in the order of the files, infos included, because the verb has no <c>--verbose</c>. A path is shown
    /// as it was typed.
    /// </param>
    /// <returns>
    /// <para>
    /// <see cref="CookExitCode.InputNotFound"/> when one of the files is missing, is a folder, or is a link that leads
    /// nowhere. Each such file is <c>BEC0005</c> then, and nothing is created. Otherwise one file after the other gets the
    /// first of these that applies, and the next goes on:
    /// </para>
    /// <list type="number">
    /// <item><description>
    /// <c>BEC1015</c>: its name can't be part of a <see cref="VfsPath"/>, or is too long for a sidecar's, or its folder can't
    /// be listed.
    /// </description></item>
    /// <item><description>
    /// <c>BEC1012</c>, an info: it has a sidecar, which is left as it is, whatever else is wrong. <c>BEC1015</c>: a folder has
    /// the sidecar's name.
    /// </description></item>
    /// <item><description>
    /// <c>BEC1005</c>: there is a sidecar whose name differs from its own only in letter case and that belongs to no file.
    /// Other orphans aren't looked for, because the file was named.
    /// </description></item>
    /// <item><description>
    /// <c>BEC1004</c>: it is a sidecar itself, or has the name of one of the VFS's temporary files, or the importer isn't
    /// registered, or without one no importer claims the file.
    /// </description></item>
    /// <item><description>
    /// <c>BEC1014</c>: there are no settings, and the importer makes no sidecars by itself.
    /// </description></item>
    /// <item><description>
    /// <c>BEC1008</c>: a sidecar can't hold the settings, or the importer refuses them. <c>BEC0002</c>: it threw.
    /// <c>BEC0004</c>: it gave no result, or settings that a sidecar can't hold.
    /// </description></item>
    /// <item><description>What <see cref="MetaWriter.Create"/> reports: <c>BEC1012</c> when the sidecar was created.</description></item>
    /// </list>
    /// <para>
    /// The exit code is <see cref="CookExitCode.OutputFailed"/> when a sidecar couldn't be written, otherwise
    /// <see cref="CookExitCode.AssetErrors"/> when there was another error, and otherwise <see cref="CookExitCode.Success"/>.
    /// </para>
    /// </returns>
    public static CookExitCode Run(MetaOptions options, ImporterRegistry registry, TextWriter stdout, TextWriter stderr) =>
        new Command(options, registry, stdout, stderr).Run().ToExitCode();

    /// <summary>One run, and what it has found so far.</summary>
    private sealed class Command(MetaOptions options, ImporterRegistry registry, TextWriter stdout, TextWriter stderr)
    {
        // Where a file is, because its folder alone is mounted.
        private static readonly VfsPath _root = VfsPath.Parse("res://");

        // The folders that were opened, by their full paths, or why they couldn't be.
        private readonly Dictionary<string, Result<Folder>> _folders = new(StringComparer.Ordinal);
        private CookFindings _findings;

        public CookFindings Run()
        {
            DiagnosticPrinter printer = PrinterFor(string.Empty);
            foreach (string missing in options.Sources.Where(IsMissing))
            {
                Report(printer, null, "BEC0005", Directory.Exists(missing) ? $"'{missing}' is a folder, not a file" : $"the file '{missing}' wasn't found", CookFindings.MissingInput);
            }

            if (_findings == CookFindings.None)
            {
                foreach (string source in options.Sources)
                {
                    Create(source);
                }
            }

            return _findings;
        }

        private static bool IsMissing(string file) => !File.Exists(file) || AssetsFileSystem.LeadsNowhere(new FileInfo(file));

        /// <summary>Creates the sidecar of one file, or reports why not.</summary>
        /// <param name="given">The file, as it was typed.</param>
        private void Create(string given)
        {
            string full = Path.GetFullPath(given);
            string directory = Path.GetDirectoryName(full)!;
            string name = Path.GetFileName(full);
            DiagnosticPrinter printer = PrinterFor(Path.GetDirectoryName(given) ?? string.Empty);
            if (SidecarRules.PathIn(_root, name) is not { } source)
            {
                Report(printer, null, "BEC1015", SidecarRules.DescribeName(_root, name, given));
                return;
            }

            if (!VfsPath.TryParse($"{source}{SidecarRules.Ending}", out VfsPath sidecar))
            {
                Report(printer, source, "BEC1015", SidecarRules.TooLong);
                return;
            }

            Result<Folder> opened = Open(directory);
            if (!opened.TryGetValue(out Folder? folder))
            {
                Report(printer, source, "BEC1015", opened.Error.Message);
                return;
            }

            // The list first: where letter case doesn't count, the disk would take a sidecar in other letters for this one.
            string? other = folder.Entries.ContainsKey(sidecar.Name) ? null
                : folder.Entries.Where(e => e.Value == VfsEntryKind.File).Select(e => e.Key).Where(e => e.Equals(sidecar.Name, StringComparison.OrdinalIgnoreCase) && SidecarRules.DescribeOrphan(e, folder.Entries) is not null).Min(StringComparer.Ordinal);
            VfsEntryKind existing = other is null ? folder.Files.GetEntryKind(sidecar.RelativePath).GetValueOrDefault(VfsEntryKind.None) : VfsEntryKind.None;
            if (existing == VfsEntryKind.File)
            {
                string settings = options.Settings is null ? string.Empty : ", and the given settings aren't applied";
                Report(printer, sidecar, "BEC1012", $"it exists already and is left as it is{settings}", CookFindings.None);
            }
            else if (existing == VfsEntryKind.Directory)
            {
                Report(printer, sidecar, "BEC1015", SidecarRules.FolderInPlace);
            }
            else if (other is not null)
            {
                Report(printer, SidecarRules.PathIn(_root, other), "BEC1005", SidecarRules.DescribeOrphan(other, folder.Entries)!);
            }
            else if (MakeSidecar(printer, source) is { } meta)
            {
                MetaWriter writer = new(folder.Files, registry, false, printer);
                writer.Create(source, sidecar, meta);
                _findings |= writer.Findings;
            }
        }

        /// <summary>Makes a file's sidecar, or reports why there can't be one.</summary>
        private AssetMeta? MakeSidecar(DiagnosticPrinter printer, VfsPath source)
        {
            if (SidecarRules.IsSidecar(source.Name) || SidecarRules.IsTemporary(source.Name))
            {
                Report(printer, source, "BEC1004", SidecarRules.IsSidecar(source.Name) ? "it is a sidecar itself and can't have one" : "it has the name of a temporary file and can't have a sidecar");
                return null;
            }

            if ((options.Importer is { } id ? registry.FindById(id) : registry.FindForPath(source)) is not { } importer)
            {
                Report(printer, source, "BEC1004", options.Importer is { } unknown ? SidecarRules.DescribeUnknown(registry, unknown) : "no importer claims its extension: name one with --importer");
                return null;
            }

            if (options.Settings is null && !importer.Info.CreatesMetaAutomatically)
            {
                Report(printer, source, "BEC1014", $"the importer '{importer.Info.Id}' makes no sidecar by itself: give its settings with --settings");
                return null;
            }

            var meta = AssetMeta.CreateNew(importer.Info);
            return options.Settings is { } settings ? ApplySettings(printer, source, importer, meta, Encoding.UTF8.GetBytes(settings)) : meta;
        }

        /// <summary>Gives the sidecar with the settings as the importer writes them, or reports why it can't.</summary>
        private AssetMeta? ApplySettings(DiagnosticPrinter printer, VfsPath source, RegisteredImporter importer, AssetMeta meta, byte[] given)
        {
            int version = importer.Info.SettingsVersion;
            if (FindFault(meta, version, given, out _) is { } mistake)
            {
                Report(printer, source, "BEC1008", $"a sidecar can't have these settings: {mistake}");
                return null;
            }

            Result<ReadOnlyMemory<byte>> normalized;
            ReadOnlyMemory<byte> canonical;
            try
            {
                using var document = JsonDocument.Parse(given);
                normalized = importer.Importer.NormalizeSettings(document.RootElement, version);

                // The memory is the importer's own, so reading it can throw too.
                canonical = normalized.TryGetValue(out ReadOnlyMemory<byte> memory) ? memory.ToArray() : default;
            }
#pragma warning disable CA1031 // Whatever an importer throws is a bug in it, and must not keep the other files from their sidecars.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                Report(printer, source, "BEC0002", $"the importer '{importer.Info.Id}' threw {TextOf(exception)}");
                return null;
            }

            if (normalized.TryGetError(out EngineError refusal))
            {
                Report(printer, source, refusal == default ? "BEC0004" : "BEC1008", refusal.Message.Length == 0 ? "it failed without a message" : refusal.Message);
                return null;
            }

            if (FindFault(meta, version, canonical, out AssetMeta? applied) is { } fault)
            {
                Report(printer, source, "BEC0004", $"the importer '{importer.Info.Id}' gave settings that a sidecar can't have: {fault}");
            }

            return applied;
        }

        /// <summary>Puts settings into a sidecar, and tries whether it can be written.</summary>
        /// <returns>Why it can't hold them; or null, and then the sidecar isn't.</returns>
        private static string? FindFault(AssetMeta meta, int version, ReadOnlyMemory<byte> settings, out AssetMeta? applied)
        {
            applied = null;
            try
            {
                AssetMeta changed = meta.WithSettings(version, settings);

                // Indented and escaped, they can be longer than a sidecar allows.
                _ = changed.ToJson();
                applied = changed;
                return null;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                // The runtime adds the name of WithSettings' parameter at the end of the message.
                string end = $" (Parameter '{(exception as ArgumentException)?.ParamName}')";
                return exception.Message.EndsWith(end, StringComparison.Ordinal) ? exception.Message[..^end.Length] : exception.Message;
            }
        }

        /// <summary>Gives an exception's type and message. The message is the importer's own code, and can throw too.</summary>
        private static string TextOf(Exception exception)
        {
            try
            {
                return exception.Message is { Length: > 0 } message ? $"{exception.GetType()}: {message}" : exception.GetType().ToString();
            }
#pragma warning disable CA1031 // As above, and the type still says what was thrown.
            catch (Exception)
#pragma warning restore CA1031
            {
                return exception.GetType().ToString();
            }
        }

        /// <summary>Opens and lists a folder, once in a run.</summary>
        /// <param name="directory">Its full path.</param>
        /// <returns>The folder, or a failure whose message is the text to print.</returns>
        private Result<Folder> Open(string directory)
        {
            if (!_folders.TryGetValue(directory, out Result<Folder> folder))
            {
                Result<IReadOnlyList<VfsEntry>> listed = default;
                folder = !AssetsFolder.OpenForWriting(directory).TryGetValue(out IFileSystem? files) ? new EngineError(ErrorKind.NotFound, SourceScan.NotFound)
                    : (listed = files.List(string.Empty)).TryGetValue(out IReadOnlyList<VfsEntry>? found) ? new Folder(files, found.ToDictionary(e => e.Name, e => e.Kind, StringComparer.Ordinal))
                    : new EngineError(listed.Error.Kind, $"its folder can't be listed: {listed.Error.Message}");
                _folders.Add(directory, folder);
            }

            return folder;
        }

        private DiagnosticPrinter PrinterFor(string folder) =>
            DiagnosticPrinter.Create(new DiagnosticPrinterOptions(DiagnosticsFormat.Text, folder, WarningsAsErrors: false, Infos: true, Details: false), stdout, stderr);

        /// <summary>Prints a line: an error, or an info when there is no finding.</summary>
        private void Report(DiagnosticPrinter printer, VfsPath? file, string code, string message, CookFindings finding = CookFindings.AssetErrors)
        {
            DiagnosticSeverity severity = finding == CookFindings.None ? DiagnosticSeverity.Info : DiagnosticSeverity.Error;
            printer.Print(new CookDiagnostic(new ImportDiagnostic { Severity = severity, Code = code, Message = message, File = file }, null, default, null));
            _findings |= finding;
        }

        /// <summary>A folder, and its entries when it was opened. What this run creates isn't among them.</summary>
        private sealed record Folder(IFileSystem Files, Dictionary<string, VfsEntryKind> Entries);
    }
}
