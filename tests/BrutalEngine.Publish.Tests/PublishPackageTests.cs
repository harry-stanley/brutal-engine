using System.IO;
using System.Threading.Tasks;
using BrutalEngine.Publish.Tests.Harness;
using Xunit;

namespace BrutalEngine.Publish.Tests;

/// <summary>The Runtime package carries the publish props and targets where NuGet imports them (section 1, "Delivery").</summary>
[Trait("Category", "Publish")]
public sealed class PublishPackageTests
{
    [Fact]
    public async Task Nupkg_HoldsTargetsAndProps()
    {
        using RuntimePackage package = await RuntimePackage.PackAsync();

        foreach (string extension in (string[])[".targets", ".props"])
        {
            string name = Repository.RuntimeName + extension;
            byte[]? packed = package.ReadEntry("buildTransitive/" + name);
            Assert.True(packed is not null, $"No buildTransitive/{name} in {Path.GetFileName(package.Path)}");
            Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(Repository.RuntimeBuildDirectory, name), TestContext.Current.CancellationToken), packed);
        }
    }
}
