namespace BrutalEngine.Audio.Streaming;

/// <summary>How far the writer of a <see cref="StreamRing"/> has come.</summary>
internal enum StreamState
{
    /// <summary>The stream hasn't started, so its format isn't known.</summary>
    Waiting = 0,

    /// <summary>More frames can come.</summary>
    Running,

    /// <summary>The stream is over behind the frames in the ring.</summary>
    Ended,

    /// <summary>The stream has failed, and no more frames come. Those in the ring are good.</summary>
    Failed,
}
