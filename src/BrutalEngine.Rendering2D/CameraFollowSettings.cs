using System;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace BrutalEngine.Rendering2D;

/// <summary>
/// How a camera follows a target: smoothly, at the same speed whatever the frame rate, and only once the target
/// leaves a dead zone around the camera (docs/design/rendering2d.md, section 2, "Follow"). A helper a game calls to
/// move <see cref="Camera2D.Position"/>; the renderer keeps no follow state.
/// </summary>
/// <param name="HalfLife">
/// The time in seconds in which the distance left to move halves, finite and greater than 0. Smaller follows faster.
/// </param>
/// <param name="DeadZone">
/// The half-extents, in world units, of the box around the position in which the target moves freely, each finite and
/// at least 0. Zero always follows.
/// </param>
/// <remarks>
/// <para>
/// The values are stored as given and <see cref="Follow"/> checks them. <c>default(CameraFollowSettings)</c> has a
/// <see cref="HalfLife"/> of 0, for which <see cref="Follow"/> throws.
/// </para>
/// <para>
/// An immutable value: every member is safe to call from any thread. No member allocates, except the
/// compiler-generated <c>ToString</c> and <see cref="Follow"/> for the exception when it throws.
/// </para>
/// </remarks>
public readonly record struct CameraFollowSettings(float HalfLife, Vector2 DeadZone)
{
    /// <summary>Moves a position towards a target for one time step.</summary>
    /// <param name="position">The current position in world units: the point the dead zone is centred on.</param>
    /// <param name="target">The point to follow, in world units.</param>
    /// <param name="deltaSeconds">The time step in seconds, finite and at least 0.</param>
    /// <returns>
    /// <para>
    /// The new position, <c>t' + (position - t') * 2^(-deltaSeconds / HalfLife)</c>, where <c>t'</c> is the position
    /// nearest to the current one that has the target on the dead zone's edge. Each axis is separate: one on which the
    /// target is inside the dead zone, or on its edge, doesn't move. With finite points, a
    /// <paramref name="deltaSeconds"/> of 0 returns the position unchanged.
    /// </para>
    /// <para>
    /// Two steps give what one step of their total time gives, up to <see cref="float"/> rounding, so the motion
    /// doesn't depend on the frame rate while the target stands still.
    /// </para>
    /// </returns>
    /// <remarks>
    /// Pure, and allocates nothing except the exception when it throws. <paramref name="position"/> and
    /// <paramref name="target"/> aren't checked: a NaN or infinite component in either gives a NaN or infinite result
    /// on that axis.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="HalfLife"/> isn't finite and greater than 0, a component of <see cref="DeadZone"/> isn't finite and
    /// at least 0, or <paramref name="deltaSeconds"/> isn't finite and at least 0. The exception names the first of
    /// them, in that order.
    /// </exception>
    [SuppressMessage(
        "Usage",
        "CA2208:Instantiate argument exceptions correctly",
        Justification = "The settings are the instance Follow runs on, not parameters: each exception names the invalid one as its ParamName, as Camera2D.ComputeView's do.")]
    public Vector2 Follow(Vector2 position, Vector2 target, float deltaSeconds)
    {
        // Each test is written so that NaN fails it.
        if (!(HalfLife > 0f && float.IsFinite(HalfLife)))
        {
            throw new ArgumentOutOfRangeException(
                nameof(HalfLife), HalfLife, "CameraFollowSettings.HalfLife must be finite and greater than 0 seconds.");
        }

        if (!(DeadZone.X >= 0f && DeadZone.Y >= 0f && float.IsFinite(DeadZone.X) && float.IsFinite(DeadZone.Y)))
        {
            throw new ArgumentOutOfRangeException(
                nameof(DeadZone), DeadZone, "Both components of CameraFollowSettings.DeadZone must be finite and at least 0.");
        }

        if (!(deltaSeconds >= 0f && float.IsFinite(deltaSeconds)))
        {
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds), deltaSeconds, "The time step must be finite and at least 0 seconds.");
        }

        // The part of the way to t' that this step covers.
        double step = 1.0 - Math.Pow(2.0, -deltaSeconds / (double)HalfLife);
        return new Vector2(
            Axis(position.X, target.X, DeadZone.X, step), Axis(position.Y, target.Y, DeadZone.Y, step));

        static float Axis(double position, double target, double deadZone, double step)
        {
            // A NaN distance fails the test, so it reaches the result.
            double distance = target - position;
            if (Math.Abs(distance) <= deadZone)
            {
                return (float)position;
            }

            // The formula written from the position instead of from t', so that a step of 0 returns the position exactly.
            double rest = target - Math.CopySign(deadZone, distance);
            return (float)(position + ((rest - position) * step));
        }
    }
}
