namespace BrutalEngine.Audio.Effects;

/// <summary>The range check every effect setting shares. Allocates nothing. Safe to use from any thread.</summary>
internal static class EffectRange
{
    /// <summary>Whether a setting is inside its range, both edges included.</summary>
    /// <param name="value">The setting. NaN and infinities are never inside; -0 counts as 0.</param>
    /// <param name="min">The lowest value allowed, a finite number.</param>
    /// <param name="max">The highest value allowed, a finite number.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> is inside the range.</returns>
    /// <remarks>Accepts what is inside rather than rejecting what is outside: every comparison with NaN is false.</remarks>
    internal static bool Contains(float value, float min, float max) => value >= min && value <= max;
}
