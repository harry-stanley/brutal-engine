using System;
using System.IO;
using System.Reflection;
using System.Runtime.Versioning;

namespace BrutalEngine.Publish.Tests.Harness;

/// <summary>Paths into the repository and facts about this test run that the scratch projects reuse.</summary>
internal static class Repository
{
    /// <summary>The Runtime project's file name without the extension.</summary>
    public const string RuntimeName = "BrutalEngine.Runtime";

    /// <summary>The repository root: the first directory above the test binaries that holds BrutalEngine.slnx.</summary>
    public static string Root { get; } = FindRoot();

    /// <summary>The Runtime project file.</summary>
    public static string RuntimeProject { get; } = Path.Combine(Root, "src", RuntimeName, RuntimeName + ".csproj");

    /// <summary>The folder holding the Runtime props and targets files, packed as buildTransitive/.</summary>
    public static string RuntimeBuildDirectory { get; } = Path.Combine(Root, "src", RuntimeName, "build");

    /// <summary>The configuration this test assembly was built in; the package rows pack Runtime in the same one.</summary>
    public static string Configuration { get; } =
        typeof(Repository).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;

    /// <summary>This test assembly's target framework as a TFM (net11.0), so a scratch project targets the same one.</summary>
    public static string TargetFramework { get; } = ToTfm(
        typeof(Repository).Assembly.GetCustomAttribute<TargetFrameworkAttribute>()!.FrameworkName);

    private static string ToTfm(string frameworkName)
    {
        // ".NETCoreApp,Version=v11.0" -> "net11.0".
        const string Marker = ",Version=v";
        int index = frameworkName.IndexOf(Marker, StringComparison.Ordinal);
        if (!frameworkName.StartsWith(".NETCoreApp", StringComparison.Ordinal) || index < 0)
        {
            throw new InvalidOperationException("Unexpected target framework: " + frameworkName);
        }

        return "net" + frameworkName[(index + Marker.Length)..];
    }

    private static string FindRoot()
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
