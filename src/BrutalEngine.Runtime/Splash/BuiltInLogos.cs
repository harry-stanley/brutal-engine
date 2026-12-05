using System;
using System.IO;
using BrutalEngine.Core;

namespace BrutalEngine.Runtime.Splash;

/// <summary>
/// The logos embedded in Runtime: BRUTAL's, which BRUTAL LICENSE 2.2 requires before gameplay
/// (docs/design/runtime.md section 5, "Shipping the logo").
/// </summary>
internal static class BuiltInLogos
{
    /// <summary>
    /// The manifest resource name of <c>Splash/LOGO_BRUTAL_WHT.png</c>, byte for byte BRUTAL's
    /// <c>docs/branding/LOGO_BRUTAL_WHT.png</c>. Set as the resource's <c>LogicalName</c> in BrutalEngine.Runtime.csproj.
    /// </summary>
    public const string BrutalResourceName = "BrutalEngine.Runtime.Splash.LOGO_BRUTAL_WHT.png";

    // Readonly, so the reload rule allows it (docs/03-architecture.md 3.21); it holds only engine data.
    private static readonly Lazy<SplashLogo> _brutal = new(LoadBrutal);

    /// <summary>Gets the BRUTAL logo (712 x 168), decoded from the embedded resource on first use and kept after.</summary>
    /// <exception cref="InvalidOperationException">
    /// The resource is missing or doesn't decode (see <see cref="Load"/>): the assembly was built wrongly.
    /// </exception>
    /// <remarks>Thread-safe: the first caller decodes it once while concurrent callers wait.</remarks>
    public static SplashLogo Brutal => _brutal.Value;

    /// <summary>Reads and decodes an embedded logo, disposing <paramref name="resource"/>.</summary>
    /// <param name="resource">The resource's stream, or <see langword="null"/> when the assembly doesn't have it.</param>
    /// <param name="resourceName">The resource's name, for the messages.</param>
    /// <returns>The decoded logo.</returns>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="resource"/> is <see langword="null"/>, or its bytes aren't a PNG that
    /// <see cref="SplashLogo.FromPng"/> accepts (the message holds its error).
    /// </exception>
    internal static SplashLogo Load(Stream? resource, string resourceName)
    {
        if (resource is null)
        {
            throw new InvalidOperationException($"BrutalEngine.Runtime is missing its embedded resource {resourceName}.");
        }

        byte[] png;
        using (resource)
        {
            png = new byte[resource.Length];
            resource.ReadExactly(png);
        }

        Result<SplashLogo> logo = SplashLogo.FromPng(png);
        return logo.TryGetError(out EngineError error)
            ? throw new InvalidOperationException($"BrutalEngine.Runtime's embedded {resourceName} doesn't decode: {error}")
            : logo.Value;
    }

    private static SplashLogo LoadBrutal() =>
        Load(typeof(BuiltInLogos).Assembly.GetManifestResourceStream(BrutalResourceName), BrutalResourceName);
}
