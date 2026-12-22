namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>The size of a view's whole target in pixels, as <see cref="Camera2D.ComputeView"/> takes it.</summary>
/// <param name="Width">The width, at least 1 for a view that can be planned.</param>
/// <param name="Height">The height, at least 1 for a view that can be planned.</param>
internal readonly record struct TargetSize(int Width, int Height);
