using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Xunit;

namespace BrutalEngine.Text.Tests.Unicode;

/// <summary>
/// The line-break data made from the Unicode files (docs/design/text.md, section 6, "The UAX #14 subset").
/// </summary>
public sealed class LineBreakTableTests
{
    private const string Notice = "LICENSES/UNICODE-THIRD-PARTY-NOTICES.txt";

    // Of https://www.unicode.org/license.txt as downloaded on 2026-12-24 (1,995 bytes, LF line ends).
    private const string LicenceSha256 = "e7a93b009565cfce55919a381437ac4db883e9da2126fa28b91d12732bc53d96";

    // NOTICE.txt is BRUTAL's own: a game ships it as BRUTAL's notice, so the Unicode licence has a file of its own.
    [Fact]
    public async Task Notice_IsPackedAndUnchanged()
    {
        // Packs the already built project into a fresh temporary directory, as RuntimePropsTests does: nothing is built
        // or written under the repository.
        string root = RepositoryRoot();
        string output = Path.Combine(Path.GetTempPath(), "BrutalEngine.Text.Tests", "pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        try
        {
            await PackTextAsync(root, output);
            using ZipArchive package = ZipFile.OpenRead(Assert.Single(Directory.GetFiles(output, "BrutalEngine.Text.*.nupkg")));

            byte[] notice = ReadEntry(package, Notice);
            int licence = Array.IndexOf(notice, (byte)'\n') + 1;
            Assert.StartsWith("LineBreak.bin, ", System.Text.Encoding.UTF8.GetString(notice, 0, licence), StringComparison.Ordinal);
            Assert.Equal(LicenceSha256, Convert.ToHexStringLower(SHA256.HashData(notice.AsSpan(licence))));

            byte[] brutalNotice = ReadEntry(package, "NOTICE.txt");
            Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(root, "NOTICE.txt"), TestContext.Current.CancellationToken), brutalNotice);
            Assert.DoesNotContain("Unicode", System.Text.Encoding.UTF8.GetString(brutalNotice), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }

        // What the notice's first line says of the file.
        Assert.NotNull(typeof(TextSystem).Assembly.GetManifestResourceInfo("BrutalEngine.Text.Unicode.LineBreak.bin"));
    }

    private static byte[] ReadEntry(ZipArchive package, string name)
    {
        ZipArchiveEntry? entry = package.GetEntry(name);
        Assert.True(entry is not null, $"The package has no {name}.");
        using Stream stream = entry.Open();
        using MemoryStream content = new();
        stream.CopyTo(content);
        return content.ToArray();
    }

    private static async Task PackTextAsync(string root, string output)
    {
        string configuration = typeof(LineBreakTableTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        ProcessStartInfo start = new("dotnet")
        {
            ArgumentList =
            {
                "pack", Path.Combine(root, "src", "BrutalEngine.Text", "BrutalEngine.Text.csproj"), "-c", configuration, "--no-build",
                "--no-restore", "-o", output, "-p:NuspecOutputPath=" + Path.Combine(output, "nuspec") + Path.DirectorySeparatorChar,
                "-p:EnablePackageValidation=false", "-nologo",
            },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = root,
        };

        using Process process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!process.WaitForExit(TimeSpan.FromMinutes(4)))
        {
            // Wait for the killed tree to exit, so its files are closed before the caller deletes them.
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            Assert.Fail("dotnet pack didn't finish in 4 minutes.");
        }

        string log = await stdout + await stderr;
        Assert.True(process.ExitCode == 0, $"dotnet pack exited with {process.ExitCode}:\n{log}");
    }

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
