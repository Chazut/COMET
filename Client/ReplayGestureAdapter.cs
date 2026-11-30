using Comet.Core;
using UnityEngine;

namespace Comet.Client;

public sealed partial class Plugin
{
    private static bool RecordingGestures => ReplayCapture.Essential && Api.Decisions.CaptureSubscribers().Length != 0;

    private void PublishGesture(BotState bot, string feature, string decision)
        => PublishReplayAction(bot, feature, "performed", decision);

    private void ReplayMoment(BotState bot, string feature, string action, object context, double episode = 0)
    {
        if (bot.Gestures.FirstMoment(action, context, episode))
            PublishGesture(bot, feature, action);
    }

    private void ReplayTransition(BotState bot, string feature, string? action, ref string? previous)
    {
        if (previous == action) return;
        previous = action;
        if (action != null) PublishGesture(bot, feature, action);
    }

    private void ReplayActivity(BotState bot, string feature, ref string? active, string? next)
    {
        if (active == next) return;
        var previous = active;
        active = next;
        if (previous != null) PublishReplayAction(bot, feature, "activity-end", previous);
        if (next != null) PublishReplayAction(bot, feature, "activity-start", next);
    }

    private void PublishReplayAction(BotState bot, string feature, string stage, string decision)
    {
        try
        {
            var json = EssentialReplay.ActionEvent(session, ++sequence, feature, stage, decision, Time.realtimeSinceStartup, bot.ProfileId, bot.Name, bot.Id);
            Api.Decisions.Publish(new DiagnosticJson(json), Api.Decisions.CaptureSubscribers(), WarnFaultSink);
        }
        catch (System.Exception error) { WarnFaultSink(error); }
    }
}
