using System;
using BrutalEngine.Core;
using BrutalEngine.Input.Recording;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>
/// Records what an <see cref="InputService"/> is given, frame by frame, from <see cref="InputService.StartRecording"/> until
/// <see cref="Stop"/>, and hands it out as an <see cref="InputRecording"/>.
/// </summary>
/// <remarks>
/// <para>
/// It records every key and all text, passwords and chat included, also in frames in which no action reads them: tell players
/// so before they send a recording in.
/// </para>
/// <para>
/// A recording also ends by itself, with the last whole frame, and <see cref="IsTruncated"/> says so: when the next frame
/// doesn't fit into <see cref="InputRecorderOptions.CapacityBytes"/>, when a frame has more than 65,535 fixed steps, which
/// leaves that frame out, or when <see cref="InputService.SetMap"/> sets a map with other content. The game goes on, and
/// nothing is logged.
/// </para>
/// <para>
/// The buffer lives as long as the recorder. Once the recording has ended, the service doesn't keep the recorder any more.
/// </para>
/// <para>
/// Threading: it belongs to the service's owner thread. Every member throws <see cref="WrongThreadException"/> when called from
/// another one. No member allocates, except <see cref="ToRecording"/>, and when it throws.
/// </para>
/// </remarks>
public sealed class InputRecorder
{
    private readonly InputService _service;
    private readonly RecordingWriter _writer;
    private bool _isTruncated;

    // Of the last frame, so far.
    private int _fixedSteps;

    /// <summary>Creates a recorder without a frame. Doesn't check the thread.</summary>
    /// <param name="service">The service it belongs to.</param>
    /// <param name="writer">Its writer, with the start state. The recorder's own from now on.</param>
    internal InputRecorder(InputService service, RecordingWriter writer)
    {
        _service = service;
        _writer = writer;
    }

    /// <summary>
    /// Whether the next <see cref="InputService.BeginFrame"/> is recorded: until <see cref="Stop"/>, or until the recording ends
    /// by itself.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public bool IsRecording
    {
        get
        {
            _service.ThrowIfNotOwnerThread("InputRecorder.IsRecording");
            return _service.IsRecordedBy(this);
        }
    }

    /// <summary>
    /// Whether the recording ended by itself, so that the frames after its last one are missing. <see cref="Stop"/> doesn't
    /// change it.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public bool IsTruncated
    {
        get
        {
            _service.ThrowIfNotOwnerThread("InputRecorder.IsTruncated");
            return _isTruncated;
        }
    }

    /// <summary>
    /// The number of frames in the recording: one for each <see cref="InputService.BeginFrame"/> since the start that didn't
    /// throw, until the recording ended.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public long FrameCount
    {
        get
        {
            _service.ThrowIfNotOwnerThread("InputRecorder.FrameCount");
            return _writer.FrameCount;
        }
    }

    /// <summary>
    /// Ends the recording. Its last frame has the fixed steps made so far, and the service can start another one. Does nothing
    /// when it has ended already.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public void Stop()
    {
        _service.ThrowIfNotOwnerThread("InputRecorder.Stop");
        _service.EndRecording(this);
    }

    /// <summary>
    /// Copies what has been recorded so far, at any time: while it records, its last frame has the fixed steps made so far, and
    /// the recorder goes on. A recording that was handed out never changes. Allocates.
    /// </summary>
    /// <returns>The recording, which can have no frame yet.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public InputRecording ToRecording()
    {
        _service.ThrowIfNotOwnerThread("InputRecorder.ToRecording");
        return _writer.ToRecording();
    }

    /// <summary>Records a frame, before the service applies its batch. Doesn't check the thread, like the others below.</summary>
    /// <param name="batch">The frame's batch. Read here and not kept.</param>
    /// <param name="frameDelta">The frame's time.</param>
    /// <param name="window">The service's input window, or default when every window is one.</param>
    /// <param name="batchesSkipped">Whether batches were skipped before this one.</param>
    /// <returns><see langword="false"/> when it doesn't fit: the recording has ended with the frame before.</returns>
    /// <exception cref="ArgumentException">An event's text isn't in the batch. Nothing has changed.</exception>
    internal bool TryAddFrame(PlatformEventBatch batch, TimeSpan frameDelta, WindowId window, bool batchesSkipped)
    {
        if (!_writer.TryAddFrame(batch, frameDelta, window, batchesSkipped))
        {
            _isTruncated = true;
            return false;
        }

        _fixedSteps = 0;
        return true;
    }

    /// <summary>Counts a fixed step to the last frame. One before the first frame belongs to a frame that isn't recorded.</summary>
    /// <returns><see langword="false"/> when the frame can't have so many: it is gone, and the recording has ended.</returns>
    internal bool TryAddFixedStep()
    {
        if (_writer.FrameCount == 0)
        {
            return true;
        }

        if (_writer.TrySetFixedSteps(_fixedSteps + 1))
        {
            _fixedSteps++;
            return true;
        }

        _writer.RemoveLastFrame();
        _isTruncated = true;
        return false;
    }

    /// <summary>Notes that frames after the last one are missing. The service ends the recording.</summary>
    internal void Truncate() => _isTruncated = true;
}
