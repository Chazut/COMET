namespace Comet.Core;

// Production samples movement for replay only after a subscriber requests gestures.
// ReplayGestureTests exercises the production thresholds separately.
internal static class ReplayGestures
{
    internal static bool MovedAlongRoute(float distanceSquared, float forwardProgress) =>
        throw new InvalidOperationException("Sampled replay movement without a subscriber");

    internal static bool EscapesDiverge(float separationBefore, float separationNow, float headingDot, float goalDistanceSquared) =>
        throw new InvalidOperationException("Compared replay routes without a subscriber");
}
