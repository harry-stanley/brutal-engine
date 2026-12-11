using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Runtime.Splash;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Splash;

/// <summary>The splash sequence's creation on a real <see cref="GraphicsDevice"/> over the fake backend.</summary>
public sealed class SplashSequenceTests
{
    [Fact]
    public void Create_LaterLogoFails_DisposesEarlierOnes()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        FakeGraphicsBackend backend = new(new FakeBackendScript());
        using GraphicsDevice device = GraphicsDevice.Create(backend, new GraphicsDeviceOptions { Logger = logger }).Value;
        EngineError error = new(ErrorKind.OutOfMemory, "No memory for the first game logo.");
        int created = 0;

        // The BRUTAL logo's renderer is made; the first game logo's texture fails, so the second is never tried.
        Result<SplashSequence> sequence = SplashSequence.Create(
            device,
            TextureFormat.Bgra8UnormSrgb,
            new SplashOptions { GameLogos = [SplashRig.Logo(4, 2), SplashRig.Logo(2, 4)] },
            null,
            (d, logo, format) =>
            {
                if (++created == 2)
                {
                    backend.Script.FailNext(FakeBackendOperation.CreateTexture, error);
                }

                return SplashRenderer.Create(d, logo, format);
            });

        Assert.Equal(error.Message, sequence.Error.Message);
        Assert.Equal(2, created);

        // Nothing is left on the device: the BRUTAL logo's renderer was disposed and unregistered.
        device.ThrowIfLeaks();
        Assert.Equal(0, device.Statistics.LiveObjects);
    }
}
