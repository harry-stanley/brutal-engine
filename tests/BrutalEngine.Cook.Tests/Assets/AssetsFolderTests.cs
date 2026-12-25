using System;
using System.IO;
using BrutalEngine.Cook.Assets;
using BrutalEngine.Cook.Tests.Shaders;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

/// <summary><see cref="AssetsFolder"/> over real folders.</summary>
public sealed class AssetsFolderTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public AssetsFolderTests()
    {
        Write("assets/hero.png");
        Write("assets/ui/button.png");
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>The folder's path below the scratch folder, and what the refusal says about it, or null when it is mounted.</summary>
    [Theory]
    [InlineData("assets", false, null)]
    [InlineData("assets/", false, null)]
    [InlineData("assets", true, null)]
    [InlineData("missing", false, "the folder '*' wasn't found")]
    [InlineData("missing/", true, "the folder '*' wasn't found")]
    [InlineData("assets/hero.png/below", false, "the folder '*' wasn't found")]
    [InlineData("assets/hero.png", false, "'*' is a file, not a folder")]
    [InlineData("assets/hero.png/", true, "'*' is a file, not a folder")]
    public void Mount(string directory, bool isRelative, string? refusal)
    {
        string given = _temp.Combine(directory);
        given = isRelative ? Path.GetRelativePath(Directory.GetCurrentDirectory(), given) : given;

        Result<VirtualFileSystem> mounted = AssetsFolder.Mount(given, verifyCase: false);

        if (refusal is null)
        {
            Assert.Equal([1], mounted.Value.ReadAllBytes(VfsPath.Parse("res://ui/button.png")).Value);
        }
        else
        {
            Assert.Equal(new EngineError(ErrorKind.NotFound, refusal.Replace("*", given, StringComparison.Ordinal)), mounted.Error);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Mounted_IsReadOnlyAndChecksLetterCaseWhenAsked(bool verifyCase)
    {
        VirtualFileSystem files = AssetsFolder.Mount(_temp.Combine("assets"), verifyCase).Value;
        var hero = VfsPath.Parse("res://hero.png");

        Assert.Equal(VfsEntryKind.File, files.GetEntryKind(hero).Value);
        using (Stream stream = files.OpenRead(hero).Value)
        {
            Assert.Equal(1, stream.ReadByte());
        }

        Assert.Equal(
            [new VfsEntry("button.png", VfsEntryKind.File, 1)],
            files.List(VfsPath.Parse("res://ui")).Value);
        EngineError[] refused = [files.WriteAllBytes(hero, [2]).Error, files.Delete(hero).Error, files.CreateDirectory(VfsPath.Parse("res://hero.png/new")).Error];
        Assert.All(refused, e => Assert.Equal(ErrorKind.Unsupported, e.Kind));
        Assert.All(refused, e => Assert.Contains("'hero.png", e.Message, StringComparison.Ordinal));
        Assert.Contains("'hero.png/new'", refused[2].Message, StringComparison.Ordinal);
        if (verifyCase || !OperatingSystem.IsWindows())
        {
            EngineError wrongCase = files.ReadAllBytes(VfsPath.Parse("res://Hero.png")).Error;
            Assert.Equal(verifyCase, wrongCase.Message.Contains("letter case", StringComparison.Ordinal));
        }
    }

    /// <summary>Creates a file with one byte, and its folders.</summary>
    private void Write(string path)
    {
        string full = _temp.Combine(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, [1]);
    }
}
