namespace Comet.Client;

// The isolated gameplay fixtures using this double have no Essential replay subscriber.
public sealed partial class Plugin
{
    private static bool RecordingGestures => false;

    private void PublishGesture(BotState bot, string feature, string decision) =>
        throw new InvalidOperationException("Published a replay gesture without a subscriber");

    private void ReplayActivity(BotState bot, string feature, ref string? active, string? next) =>
        throw new InvalidOperationException("Updated a replay activity without a subscriber");
}
