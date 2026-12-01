using System;
using Comet.Core;
using HarmonyLib;
using EFT;
using Newtonsoft.Json;
using SAIN.Components.BotComponentSpace.Classes.EnemyClasses;
using SAIN.Models.Enums;
using UnityEngine.AI;
using SAIN.Preset.Shared.Enums;
using SAIN.SAINComponent.Classes.EnemyClasses;
using UnityEngine;

namespace Comet.Client;

public sealed partial class Plugin
{
    private static readonly AccessTools.FieldRef<EnemyKnownChecker, Enemy> abandonmentEnemy =
        AccessTools.FieldRefAccess<EnemyKnownChecker, Enemy>("Enemy");

    private bool knownContactHookInstalled;
    private bool searchContactRuleReady;

    private void PatchKnownContactRules(Harmony h)
    {
        if (knownContactHookInstalled)
            return;
        h.Patch(
            AccessTools.Method(typeof(EnemyKnownChecker), "ShallKnowEnemy"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(ApplyKnownContactRules))
        );
        knownContactHookInstalled = true;
    }

    private static void ApplyKnownContactRules(EnemyKnownChecker __instance, float currentTime, ref bool __result)
    {
        var p = Instance;
        if (!__result || p == null)
            return;
        if (p.searchContactRuleReady)
            CheckSearchedPlace(__instance, currentTime, ref __result);
        if (__result && p.avoidanceReady)
            LeaveAvoidedContact(__instance, ref __result);
    }

    private void PatchSearchAbandonment(Harmony h)
    {
        PatchKnownContactRules(h);
        searchContactRuleReady = true;
        h.Patch(
            AccessTools.Method(typeof(EnemyKnownChecker), nameof(EnemyKnownChecker.TickEnemy)),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(SearchForgetObserved))
        );
    }

    private static bool StalledOnHiddenContact(BotState s, Enemy e, float now, double ambushRadius)
    {
        var watch = s.StalledCover;
        var b = e.Bot;
        var place = e.KnownPlaces;
        bool reachable = e.Path.PathToEnemyStatus == NavMeshPathStatus.PathComplete;
        bool idle = ReferenceEquals(b.GoalEnemy, e) && b.SAINLayersActive
            && BotEligibility.Kind(b.Player) == "pmc" && !e.IsVisible
            && b.Decision.CurrentCombatDecision == ECombatDecision.SeekCover
            && b.Decision.CurrentSelfDecision == ESelfActionType.None
            && b.Decision.CurrentSquadDecision == ESquadDecision.None
            && !b.Mover.Moving && b.Mover.ActivePath == null
            && (!reachable || place.BotDistanceFromLastKnown > ambushRadius
                && b.Cover.CoverInUse?.BotInThisCover != true)
            && b.Search.PathFinder.TargetPlace == null
            && !(b.Cover.CoverInUse?.BotInThisCover == true && place.BotDistanceFromLastKnown <= ambushRadius)
            && !s.HoldAngle.Policy.Active
            && !(s.AngleWatch.Policy.Active && s.AngleWatch.Policy.Trace?.Kind == "corner")
            && b.Aim.AimStatus == AimStatus.NoTarget
            && !b.Suppression.IsSuppressed && b.ManualShoot.Reason == EShootReason.None
            && !b.BotOwner.ShootData.Shooting && !HiddenBeingShot(b, 5f);
        return watch.ShouldRelease(e, now, place.TimeLastKnownUpdated, DP(b.Position), idle, reachable);
    }

    private bool NativeSearchHasNotStarted(BotState s, Enemy e)
    {
        var b = e.Bot;
        var search = b.Search;
        return s.BotKind == "pmc" && b.SAINLayersActive
            && b.Decision.CurrentCombatDecision == ECombatDecision.Search
            && b.Decision.CurrentSelfDecision == ESelfActionType.None
            && b.Decision.CurrentSquadDecision == ESquadDecision.None
            && search.SearchActive && search.CurrentState == ESearchMove.None
            && ReferenceEquals(search.SearchTarget, e)
            && ReferenceEquals(search.PathFinder.TargetPlace, e.KnownPlaces.LastKnownPlace)
            && e.Path.PathToEnemyStatus == NavMeshPathStatus.PathComplete
            && b.Mover.ActivePath?.Status is (null or EBotMoveStatus.None or EBotMoveStatus.Complete)
            && b.CurrentAction?.GetType().Name == "SearchAction"
            && s.ActiveLabel.Length == 0 && !s.HoldAngle.Policy.Active
            && !(s.AngleWatch.Policy.Active && s.AngleWatch.Policy.Trace?.Kind == "corner")
            && !s.Ambush.Policy.Active && s.Door.SessionPlan.Length == 0 && !HasDoorAction(s)
            && b.Aim.AimStatus == AimStatus.NoTarget && !b.Suppression.IsSuppressed
            && b.ManualShoot.Reason == EShootReason.None && !b.BotOwner.ShootData.Shooting
            && !HiddenBeingShot(b, 5f);
    }

    private static bool NeedsAbandonment(EnemyKnownChecker checker, bool pending)
    {
        var p = Instance;
        if (p?.config == null)
            return false;
        var e = abandonmentEnemy(checker);
        return p.states.TryGetValue(e.Bot, out var s)
            && (pending
                ? s.AbandonPending != null && s.AbandonPending == e.EnemyProfileId
                : e.KnownPlaces?.LastKnownPlace != null);
    }

    private static void CheckSearchedPlace(
        EnemyKnownChecker __instance,
        float currentTime,
        ref bool __result
    )
    {
        var p = Instance;
        if (p?.config == null)
            return;
        var e = abandonmentEnemy(__instance);
        var b = e.Bot;
        if (!p.states.TryGetValue(b, out var s))
            return;
        try
        {
            if (
                s.AbandonFault
                || !p.config.Enabled
                || !p.config.SearchAbandonment.Enabled
                || !NativeAdapter.IsSupportedAi(b)
                || !b.BotActive
                || b.IsDead
                || b.GameEnding
                || !p.Authority
                || p.Ghost(b.ProfileId)
            )
                return;
            var place = e.KnownPlaces.LastKnownPlace;
            bool isGoal = ReferenceEquals(b.GoalEnemy, e);
            if (!__result || place == null)
            {
                if (isGoal) s.Abandonment.ResetUnstartedSearch();
                return;
            }
            if (s.StalledCover.IsCurrent(e, currentTime)
                && StalledOnHiddenContact(s, e, currentTime, p.config.AmbushRadius))
            {
                __result = false; // SAIN clears this bot's local knowledge and handles future reacquisition.
                p.ArbitrationEvent(s, e.Path.PathToEnemyStatus == NavMeshPathStatus.PathComplete
                    ? "refused-stale-seek-cover" : "unreachable-stale-seek-cover", "ForgetContact");
                return;
            }
            var point = place.Position;
            var contact = new SearchContactSample
            {
                Silence = (double)currentTime - e.KnownPlaces.TimeLastKnownUpdated,
                Target = e.EnemyProfileId,
                X = point.x,
                Y = point.y,
                Z = point.z,
                Distance = Vector3.Distance(b.Position, point),
                Visible = e.IsVisible,
                Visited = place.HasArrivedPersonal || place.HasArrivedSquad,
            };
            if (isGoal)
            {
                bool unstarted = !contact.Visible && !contact.Visited && p.NativeSearchHasNotStarted(s, e);
                contact.UnstartedSeconds = s.Abandonment.ObserveUnstartedSearch(contact.Target, currentTime,
                    e.KnownPlaces.TimeLastKnownUpdated, DP(b.Position), DP(point), unstarted);
            }
            var counts = PerformanceCapture.Work;
            if (counts != null) counts.SearchEvaluations++;
            bool forget = s.Abandonment.EvaluateContact(contact, p.config.SearchAbandonment, true);
            p.RecordAbandonment(s);
            if (forget)
            {
                s.AbandonPending = contact.Target;
                __result = false;
            }
        }
        catch (Exception ex)
        {
            s.AbandonFault = true;
            p.EndAbandonment(s, "search-check-adapter-error", true);
            p.Logger.LogWarning("COMET P09 yielded: " + ex.Message);
        }
    }

    private static void SearchForgetObserved(EnemyKnownChecker __instance)
    {
        var p = Instance;
        if (p?.config == null)
            return;
        var e = abandonmentEnemy(__instance);
        if (
            !p.states.TryGetValue(e.Bot, out var s)
            || s.AbandonPending is not string target
            || target != e.EnemyProfileId
        )
            return;
        s.AbandonPending = null;
        if (
            s.Abandonment.ObserveForgotten(
                target,
                !e.EnemyKnown && e.KnownPlaces.LastKnownPlace == null
            )
        )
        {
            if (RecordingGestures && s.Abandonment.Current is { PlaceVisited: true, Reason: "search-check-position-empty" })
                p.PublishGesture(s, "P09", "EndedEmptySearch");
            p.RecordAbandonment(s, true);
        }
    }

    private void EndAbandonment(BotState s, string reason, bool clear = false)
    {
        s.Abandonment.ResetUnstartedSearch();
        if (
            s.Abandonment.CurrentState is "reached" or "checking" or "requested"
        )
        {
            s.Abandonment.Interrupt(reason);
            RecordAbandonment(s, true);
        }
        s.AbandonPending = null;
        if (clear)
        {
            s.Abandonment.Clear();
            s.AbandonLogs.Clear();
        }
    }

    private void RecordAbandonment(BotState s, bool force = false)
    {
        var t = s.AbandonLogs.ReportFor(s.Abandonment, Time.time, force);
        if (t == null)
            return;
        var counts = PerformanceCapture.Work;
        if (counts != null) counts.SearchReports++;
        // Read cached native state only when a throttled diagnostic is emitted.
        // These fields do not participate in the source abandonment decision.
        try
        {
            var search = s.Owner.Search;
            t.NativeSearchState = search?.CurrentState.ToString() ?? "unavailable";
            t.NativeSearchTarget = search?.SearchTarget?.EnemyProfileId ?? "";
            t.NativeSearchActive = search?.SearchActive == true;
            t.NativeSearchHasTarget = search?.PathFinder?.TargetPlace != null;
            var goal = s.Owner.GoalEnemy;
            t.EnemyPathStatus =
                goal?.EnemyProfileId == t.Target
                    ? goal.Path?.PathToEnemy?.status.ToString() ?? "none"
                    : "not-current-target";
        }
        catch
        {
            t.NativeSearchState = "unavailable";
        }
        if (!Comet.Core.ReplayCapture.Detailed)
            return;
        var json = Diagnostics.Serialize(
            new
            {
                schema = 1,
                session,
                sequence = ++sequence,
                feature = "P09",
                stage = "evaluated",
                decision = "SearchAbandonment",
                reason = t.Reason,
                realtime = Time.realtimeSinceStartup,
                utc = DateTime.UtcNow.ToString("O"),
                configRevision = config?.Revision ?? 0,
                searchAbandonmentConfig = config?.SearchAbandonment,
                profileId = s.ProfileId,
                name = s.Name,
                botInstance = s.Id,
                searchAbandonment = t,
            }
        );
        diagnostics?.Write(json);
        Api.Decisions.Publish(json, ex =>
        {
            if (!subscriberWarned)
            {
                subscriberWarned = true;
                Logger.LogWarning(ex.Message);
            }
        });
    }
}
