using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;

namespace BrutalEngine.Publish.Tests.Harness;

/// <summary>
/// The Runtime package, packed from the already built project into a fresh temporary folder, which
/// <see cref="Dispose"/> deletes.
/// </summary>
internal sealed class RuntimePackage : IDisposable
{
    private static readonly TimeSpan _timeout = TimeSpan.FromMinutes(4);

    private RuntimePackage(string directory, string path, string version)
    {
        Directory = directory;
        Path = path;
        Version = version;
    }

    /// <summary>The temporary folder holding the package and its nuspec.</summary>
    public string Directory { get; }

    /// <summary>The .nupkg file.</summary>
    public string Path { get; }

    /// <summary>The version in the package's nuspec.</summary>
    public string Version { get; }

    /// <summary>
    /// Packs Runtime with <c>--no-build</c> in this test run's configuration. The package, the nuspec and the version
    /// file go to the temporary folder (NuspecOutputPath), so the pack writes nothing under the repository. Package
    /// validation is off: it isn't what these rows check, and it would write a semaphore file under the project's obj
    /// folder.
    /// </summary>
    public static async Task<RuntimePackage> PackAsync()
    {
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BrutalEngine.Publish.Tests", "pack-" + Guid.NewGuid().ToString("N"));
        _ = System.IO.Directory.CreateDirectory(directory);
        try
        {
            ProcessResult result = await DotnetProcess.RunAsync(
                [
                    "pack", Repository.RuntimeProject, "-c", Repository.Configuration, "--no-build", "--no-restore", "-o", directory,
                    "-p:NuspecOutputPath=" + System.IO.Path.Combine(directory, "nuspec") + System.IO.Path.DirectorySeparatorChar,
                    "-p:EnablePackageValidation=false", "-nologo", "-nodeReuse:false",
                ],
                _timeout);
            Assert.True(result.ExitCode == 0, $"dotnet pack exited with {result.ExitCode}:\n{result.Output}");

            string package = Assert.Single(System.IO.Directory.GetFiles(directory, Repository.RuntimeName + ".*.nupkg"));
            using ZipArchive archive = ZipFile.OpenRead(package);
            ZipArchiveEntry nuspec = archive.GetEntry(Repository.RuntimeName + ".nuspec")!;
            using Stream stream = nuspec.Open();
            string version = XDocument.Load(stream).Descendants().Single(e => e.Name.LocalName == "version").Value;
            return new RuntimePackage(directory, package, version);
        }
        catch
        {
            // Nothing owns the folder yet, so a failed pack or a missing package deletes it here.
            System.IO.Directory.Delete(directory, recursive: true);
            throw;
        }
    }

    /// <summary>Returns the bytes of the package entry at <paramref name="entryPath"/>, or null when there is none.</summary>
    public byte[]? ReadEntry(string entryPath)
    {
        using ZipArchive archive = ZipFile.OpenRead(Path);
        ZipArchiveEntry? entry = archive.GetEntry(entryPath);
        if (entry is null)
        {
            return null;
        }

        using Stream stream = entry.Open();
        using MemoryStream bytes = new();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    /// <summary>Extracts the package's buildTransitive folder into a new folder under <see cref="Directory"/>.</summary>
    public string ExtractBuildTransitive()
    {
        string target = System.IO.Path.Combine(Directory, "package", "buildTransitive");
        _ = System.IO.Directory.CreateDirectory(target);
        using ZipArchive archive = ZipFile.OpenRead(Path);
        foreach (ZipArchiveEntry entry in archive.Entries.Where(e => e.FullName.StartsWith("buildTransitive/", StringComparison.Ordinal)))
        {
            entry.ExtractToFile(System.IO.Path.Combine(target, entry.Name));
        }

        return target;
    }

    /// <inheritdoc/>
    public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
}
