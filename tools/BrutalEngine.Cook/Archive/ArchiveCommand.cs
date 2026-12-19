using System;
using System.Collections.Generic;
using System.IO;

namespace BrutalEngine.Cook.Archive;

/// <summary>
/// The <c>archive</c> verb: writes a deterministic zip or tar.gz of a folder (docs/design/publishing.md, "Archives").
/// </summary>
internal static class ArchiveCommand
{
    /// <summary>The verb's usage text, printed for <c>--help</c> and after a usage error.</summary>
    public const string Usage = """
        Usage: brutal-cook archive --format <zip|tar.gz> --root <name> -o <file> [--executable <relative path>]...
                                   [--mtime <unix seconds>] <dir>

        Writes every file and directory under <dir> to <file>, under one top-level folder <name>/, sorted by path.
        Directories and each --executable ('/'-separated, relative to <dir>) get mode 0755, other files 0644, with
        owner and group 0. Every entry's time is --mtime, else SOURCE_DATE_EPOCH, else 1980-01-01T00:00:00Z.
        The archive is written to <file>.tmp and renamed, so a failure leaves no partial archive.
        Exit codes: 0 success, 3 folder missing, unreadable or holding a link, 4 archive not writable or a path
        too long for ustar, 64 bad command line.
        """;

    /// <summary>Runs the verb, reading <c>SOURCE_DATE_EPOCH</c> from the process environment.</summary>
    /// <param name="args">The arguments after <c>archive</c>.</param>
    /// <param name="stdout">Receives help and the archive's path once written.</param>
    /// <param name="stderr">Receives errors, and usage after a usage error.</param>
    /// <returns>The exit code (see the other overload).</returns>
    public static CookExitCode Run(ReadOnlySpan<string> args, TextWriter stdout, TextWriter stderr) =>
        Run(args, stdout, stderr, Environment.GetEnvironmentVariable);

    /// <summary>Runs the verb with the given environment (the tests' seam).</summary>
    /// <param name="args">The arguments after <c>archive</c>.</param>
    /// <param name="stdout">Receives help and the archive's path once written.</param>
    /// <param name="stderr">Receives errors, and usage after a usage error.</param>
    /// <param name="environment">Reads <c>SOURCE_DATE_EPOCH</c>, only when <c>--mtime</c> isn't given.</param>
    /// <returns>
    /// <see cref="CookExitCode.Success"/> after <c>--help</c> (anywhere but as an option's value) or once the archive is
    /// written;
    /// <see cref="CookExitCode.Usage"/> for a bad command line, an invalid <c>SOURCE_DATE_EPOCH</c> or an executable
    /// that names no file; <see cref="CookExitCode.InputNotFound"/> when the folder is missing, holds a symbolic link,
    /// or a file in it can't be read; <see cref="CookExitCode.OutputFailed"/> when a tar.gz path doesn't fit ustar or
    /// the archive can't be written. On every failure no archive is written and no <c>.tmp</c> file is left; an
    /// existing archive is replaced only on success.
    /// </returns>
    public static CookExitCode Run(ReadOnlySpan<string> args, TextWriter stdout, TextWriter stderr, Func<string, string?> environment)
    {
        if (ArchiveCommandLine.AsksForHelp(args))
        {
            stdout.WriteLine(Usage);
            return CookExitCode.Success;
        }

        if (!ArchiveCommandLine.TryParse(args, out ArchiveOptions? options, out string? error)
            || !ArchiveTime.TryResolve(options.Mtime, environment, out long seconds, out error))
        {
            return UsageError(error, stderr);
        }

        CookExitCode collected = ArchiveEntries.Collect(options, out List<ArchiveEntry> entries, out error);
        if (collected != CookExitCode.Success)
        {
            return collected == CookExitCode.Usage ? UsageError(error!, stderr) : Fail(collected, error!, stderr);
        }

        if (options.Format == ArchiveFormat.TarGz)
        {
            string? tooLong = entries.ConvertAll(entry => entry.Name(options.Root)).Find(name => !ArchiveTarWriter.Fits(name));
            if (tooLong is not null)
            {
                return Fail(
                    CookExitCode.OutputFailed,
                    $"'{tooLong}' doesn't fit a ustar header as TarWriter splits it, into a prefix of at most 155 bytes and a name of at most 100.",
                    stderr);
            }
        }

        return Write(options, entries, DateTimeOffset.FromUnixTimeSeconds(seconds), stdout, stderr);
    }

    private static CookExitCode Write(ArchiveOptions options, List<ArchiveEntry> entries, DateTimeOffset time, TextWriter stdout, TextWriter stderr)
    {
        string temporary = options.Output + ".tmp";
        FileStream stream;
        try
        {
            stream = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Fail(CookExitCode.OutputFailed, $"can't write '{temporary}': {e.Message}", stderr);
        }

        try
        {
            using (stream)
            {
                if (options.Format == ArchiveFormat.Zip)
                {
                    ArchiveZipWriter.Write(stream, entries, options.Root, time);
                }
                else
                {
                    ArchiveTarWriter.Write(stream, entries, options.Root, time);
                }
            }

            File.Move(temporary, options.Output, overwrite: true);
            stdout.WriteLine(options.Output);
            return CookExitCode.Success;
        }
        catch (ArchiveInputException e)
        {
            DeleteTemporary(temporary, stderr);
            return Fail(CookExitCode.InputNotFound, e.Message, stderr);
        }
        // InvalidDataException: the zip fix-up found a record where ZipArchive's offsets say none is. ArgumentException:
        // TarWriter refused a name that Fits accepted, though Fits asks TarWriter itself. Either means a bug, not bad
        // input, but the .tmp file still goes.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            DeleteTemporary(temporary, stderr);
            return Fail(CookExitCode.OutputFailed, $"can't write '{options.Output}': {e.Message}", stderr);
        }
    }

    private static void DeleteTemporary(string temporary, TextWriter stderr)
    {
        try
        {
            File.Delete(temporary);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine($"brutal-cook archive: can't delete '{temporary}': {e.Message}");
        }
    }

    private static CookExitCode Fail(CookExitCode code, string error, TextWriter stderr)
    {
        stderr.WriteLine($"brutal-cook archive: {error}");
        return code;
    }

    private static CookExitCode UsageError(string error, TextWriter stderr)
    {
        stderr.WriteLine($"brutal-cook archive: {error}");
        stderr.WriteLine(Usage);
        return CookExitCode.Usage;
    }
}
