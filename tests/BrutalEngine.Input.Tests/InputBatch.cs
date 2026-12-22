using BrutalEngine.Platform;

namespace BrutalEngine.Input.Tests;

/// <summary>
/// Builds an event batch with short calls: <c>new InputBatch().Down(Scancode.W).Motion(3, 4).Events</c>. Events are for
/// no window until <see cref="In"/> names one.
/// </summary>
internal sealed class InputBatch
{
    private readonly PlatformEventBuffer _buffer;
    private WindowId _window;

    public InputBatch(int capacity = 1024) => _buffer = new(capacity, 2048);

    public PlatformEventBatch Events => _buffer.AsBatch();

    /// <summary>The window of the events added from here on.</summary>
    public InputBatch In(WindowId window)
    {
        _window = window;
        return this;
    }

    public InputBatch Down(Scancode key, uint keycode = 0, bool isRepeat = false) =>
        Add(PlatformEvent.CreateKey(Header(PlatformEventKind.KeyDown), new(key, new(keycode), KeyModifiers.None, isRepeat)));

    public InputBatch Up(Scancode key, uint keycode = 0) =>
        Add(PlatformEvent.CreateKey(Header(PlatformEventKind.KeyUp), new(key, new(keycode), KeyModifiers.None, false)));

    public InputBatch Down(MouseButton button, float x = 0, float y = 0) =>
        Add(PlatformEvent.CreateMouseButton(Header(PlatformEventKind.MouseButtonDown), new(button, 1, x, y)));

    public InputBatch Up(MouseButton button, float x = 0, float y = 0) =>
        Add(PlatformEvent.CreateMouseButton(Header(PlatformEventKind.MouseButtonUp), new(button, 1, x, y)));

    public InputBatch Motion(float deltaX, float deltaY, float x = 0, float y = 0) =>
        Add(PlatformEvent.CreateMouseMotion(Header(PlatformEventKind.MouseMotion), new(x, y, deltaX, deltaY, MouseButtons.None)));

    public InputBatch Wheel(float x, float y, float mouseX = 0, float mouseY = 0) =>
        Add(PlatformEvent.CreateMouseWheel(Header(PlatformEventKind.MouseWheel), new(x, y, mouseX, mouseY)));

    /// <summary>An event without a payload, such as <see cref="PlatformEventKind.WindowMouseEntered"/>.</summary>
    public InputBatch Add(PlatformEventKind kind) => Add(PlatformEvent.Create(Header(kind)));

    public InputBatch Add(PlatformEvent platformEvent)
    {
        _buffer.Add(platformEvent);
        return this;
    }

    public InputBatch Text(string text)
    {
        _buffer.AddText(_window, 0, System.Text.Encoding.UTF8.GetBytes(text));
        return this;
    }

    private PlatformEventHeader Header(PlatformEventKind kind) => new(kind, _window, 0);
}
