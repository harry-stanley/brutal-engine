using BrutalEngine.Core;

namespace BrutalEngine.Input;

/// <summary>
/// One "press the new key" of a settings menu, started by <see cref="InputService.StartRebind"/>. Read <see cref="State"/>
/// after each <see cref="InputService.BeginFrame"/>.
/// </summary>
/// <remarks>
/// <para>
/// Nothing completes an operation yet: it stays <see cref="RebindState.Listening"/> until it is cancelled, and the actions
/// read as they do without it.
/// </para>
/// <para>
/// A service has one operation at a time. <see cref="InputService.SetMap"/> cancels it, and so does the next
/// <see cref="InputService.StartRebind"/> once it is <see cref="RebindState.Completed"/>.
/// </para>
/// <para>
/// Threading: it belongs to the service's owner thread. Every member throws <see cref="WrongThreadException"/> when called from
/// another one. No member allocates, except when it throws.
/// </para>
/// </remarks>
public sealed class RebindOperation
{
    private readonly InputService _service;
    private readonly RebindRequest _request;
    private RebindState _state;
    private InputControl _control;

    /// <summary>Creates an operation that listens. Doesn't check the thread.</summary>
    /// <param name="service">The service it belongs to.</param>
    /// <param name="request">The request, checked, with lists of its own.</param>
    internal RebindOperation(InputService service, RebindRequest request)
    {
        _service = service;
        _request = request;
    }

    /// <summary>
    /// What was asked for: a copy of the request given to <see cref="InputService.StartRebind"/>, with copies of its lists.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public RebindRequest Request
    {
        get
        {
            _service.ThrowIfNotOwnerThread("RebindOperation.Request");
            return _request;
        }
    }

    /// <summary>How far the operation is.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public RebindState State
    {
        get
        {
            _service.ThrowIfNotOwnerThread("RebindOperation.State");
            return _state;
        }
    }

    /// <summary>
    /// The control that the player pressed while the operation is <see cref="RebindState.Completed"/>, and
    /// <c>default(InputControl)</c> in every other state.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public InputControl Control
    {
        get
        {
            _service.ThrowIfNotOwnerThread("RebindOperation.Control");
            return _control;
        }
    }

    /// <summary>
    /// Ends the operation: a listening one stops listening, and a completed one forgets its control. Does nothing when it is
    /// cancelled already.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public void Cancel()
    {
        _service.ThrowIfNotOwnerThread("RebindOperation.Cancel");
        _state = RebindState.Cancelled;
        _control = default;
    }

    /// <summary>Ends a listening operation with a control. Doesn't check the thread.</summary>
    /// <param name="control">The control that the player pressed.</param>
    internal void Complete(InputControl control)
    {
        _state = RebindState.Completed;
        _control = control;
    }
}
