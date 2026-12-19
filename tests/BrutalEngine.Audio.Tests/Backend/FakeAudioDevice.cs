using System;
using System.Threading;
using BrutalEngine.Audio.Backend;

namespace BrutalEngine.Audio.Tests.Backend;

/// <summary>A device whose audio thread calls the renderer with one period of whole frames at a time.</summary>
internal sealed class FakeAudioDevice(string name, AudioFormat format, int bufferFrames, IAudioRenderer renderer)
    : IAudioDevice
{
    private readonly float[] _period = new float[bufferFrames * format.Channels];
    private Thread? _thread;
    private volatile bool _stopping;
    private bool _disposed;

    public AudioFormat Format => format;

    public int BufferFrames => bufferFrames;

    public string Name => name;

    /// <summary>How many times <see cref="Dispose"/> released the device: 1 at most, however often it is called.</summary>
    public int Releases { get; private set; }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_thread is not null)
        {
            throw new InvalidOperationException("The device has already started.");
        }

        _thread = new Thread(Run) { IsBackground = true, Name = "Fake audio device" };
        _thread.Start();
    }

    public AudioDevicePoll Poll()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return AudioDevicePoll.Unchanged;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stopping = true;
        Releases++;

        // The contract: Dispose returns after the last Render call. Bounded, so a broken fake fails instead of hanging.
        if (_thread is not null && !_thread.Join(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("The fake audio thread didn't stop.");
        }
    }

    private void Run()
    {
        while (!_stopping)
        {
            renderer.Render(_period);
        }
    }
}
