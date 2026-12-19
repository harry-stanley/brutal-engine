using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Options;

public sealed class RuntimePropsTests
{
    private const string ProjectName = "BrutalEngine.Runtime";
    private const string SwitchName = "BrutalEngine.Runtime.DevelopmentBuild";
    private static TimeSpan PackTimeout { get; } = TimeSpan.FromMinutes(4);

    [Fact]
    public void PropsFile_SetsSwitchOnlyForRelease()
    {
        string path = PropsPath();
        Assert.True(File.Exists(path), "The props file is missing: " + path);
        var props = XDocument.Load(path);

        XElement[] options = [.. props.Descendants().Where(e => e.Name.LocalName == "RuntimeHostConfigurationOption")];
        XElement option = Assert.Single(options);
        Assert.Equal(SwitchName, (string?)option.Attribute("Include"));
        Assert.Equal("false", (string?)option.Attribute("Value"));
        Assert.Equal("true", (string?)option.Attribute("Trim"));

        // The only condition on the item, its group and the project: Release. MSBuild compares condition strings
        // case-insensitively, so a Release build in any casing turns the switch off.
        string[] conditions =
        [
            .. option.AncestorsAndSelf()
                .Select(e => (string?)e.Attribute("Condition"))
                .Where(c => c is not null)
                .Select(c => string.Join(' ', c!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))),
        ];
        Assert.Equal(["'$(Configuration)' == 'Release'"], conditions);

        // Nothing else that could change other builds: the PublishDocumentationFiles default, set before the SDK sets
        // its own (docs/design/publishing.md section 4), and the import of the version file the package carries.
        Assert.Equal(["PropertyGroup", "ItemGroup", "Import"], props.Root!.Elements().Select(e => e.Name.LocalName));
        XElement property = Assert.Single(props.Root!.Element("PropertyGroup")!.Elements());
        Assert.Equal("PublishDocumentationFiles", property.Name.LocalName);
        Assert.Equal("false", property.Value);
        Assert.Equal("'$(PublishDocumentationFiles)' == ''", (string?)property.Attribute("Condition"));
        Assert.Null(props.Root!.Element("PropertyGroup")!.Attribute("Condition"));
        XElement import = props.Root!.Element("Import")!;
        Assert.Equal("$(MSBuildThisFileDirectory)BrutalEngine.Runtime.Version.props", (string?)import.Attribute("Project"));
        Assert.Equal("Exists('$(MSBuildThisFileDirectory)BrutalEngine.Runtime.Version.props')", (string?)import.Attribute("Condition"));
    }

    [Fact]
    public async Task Package_ContainsBuildTransitiveProps()
    {
        // Packs the already built project into a fresh temporary directory (CI packs only after the tests run), then
        // reads the package. --no-build packs this test run's configuration, and the package and the nuspec go to the
        // temporary directory. Package validation is off: it isn't what this test checks, it costs tens of seconds on the
        // instrumented coverage run, and it would write a semaphore file under the project's obj directory. Without it
        // the pack writes nothing under the repository.
        string root = RepositoryRoot();
        string configuration = typeof(RuntimePropsTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        string output = Path.Combine(Path.GetTempPath(), "BrutalEngine.Runtime.Tests", "pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        try
        {
            ProcessStartInfo start = new("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = root,
            };
            foreach (string argument in (string[])
                [
                    "pack", Path.Combine(root, "src", ProjectName, ProjectName + ".csproj"), "-c", configuration, "--no-build",
                    "--no-restore", "-o", output, "-p:NuspecOutputPath=" + Path.Combine(output, "nuspec") + Path.DirectorySeparatorChar,
                    "-p:EnablePackageValidation=false", "-nologo",
                ])
            {
                start.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(start)!;
            Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            if (!process.WaitForExit(PackTimeout))
            {
                // Wait for the killed tree to exit, so its files are closed before the cleanup below deletes them: a
                // sharing violation there (Windows) would otherwise hide this message.
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                Assert.Fail($"dotnet pack didn't finish in {PackTimeout}.");
            }

            string log = await stdout + await stderr;
            Assert.True(process.ExitCode == 0, $"dotnet pack exited with {process.ExitCode}:\n{log}");

            string package = Assert.Single(Directory.GetFiles(output, ProjectName + ".*.nupkg"));
            using ZipArchive archive = ZipFile.OpenRead(package);
            ZipArchiveEntry? entry = archive.GetEntry("buildTransitive/" + ProjectName + ".props");
            Assert.True(entry is not null, "No buildTransitive/" + ProjectName + ".props in " + Path.GetFileName(package));

            using Stream stream = entry.Open();
            using MemoryStream packed = new();
            await stream.CopyToAsync(packed, TestContext.Current.CancellationToken);
            Assert.Equal(await File.ReadAllBytesAsync(PropsPath(), TestContext.Current.CancellationToken), packed.ToArray());
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    private static string PropsPath() => Path.Combine(RepositoryRoot(), "src", ProjectName, "build", ProjectName + ".props");

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BrutalEngine.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("BrutalEngine.slnx not found above " + AppContext.BaseDirectory);
    }
}
