using System;
using Comet.Client.AdvancedMovement;
using Comet.Core;
using SAIN.SAINComponent.SubComponents;
using Comt = Comet.Client.AdvancedMovement.BotAdvancedMoves;
using Comfort.Common;
using EFT;
using HarmonyLib;
using SAIN.Components;
using SAIN.SAINComponent.Classes;
using SAIN.SAINComponent.Classes.EnemyClasses;
using SAIN.SAINComponent.Classes.Mover;
using UnityEngine;

namespace Comet.Client;

// Optional bot slides and dives with Sage's Advanced Movement installed
// (Client/AdvancedMovement, Shared/AdvancedMovement.cs). Every callback below is a
// dictionary count check while no bot slides, and no bot ever does without the mod
// or with AdvancedMovement.Enabled off (the default).
public sealed partial class Plugin
{
    private static GameWorld? advMoveWorld;
    private static float nextSprintSlideTry;

    private static bool AdvMoveOn =>
        Instance?.config is { Enabled: true } c && c.AdvancedMovement.Enabled;

    private static void PatchAdvancedMovement(Harmony h)
    {
        AdvMoveLog.Source = Instance?.Logger;
        var player = typeof(Player);
        h.Patch(
            AccessTools.Method(player, nameof(Player.VisualPass)),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AdvMoveBodyBefore)),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(AdvMoveBodyAfter))
        );
        h.Patch(
            AccessTools.Method(player, nameof(Player.Move), new[] { typeof(Vector2) }),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AdvMoveInput))
        );
        h.Patch(
            AccessTools.Method(player, nameof(Player.EnableSprint)),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AdvMoveSprint))
        );
        h.Patch(
            AccessTools.Method(typeof(BotMover), nameof(BotMover.ManualFixedUpdate)),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AdvMoveBotMover))
        );
        h.Patch(
            AccessTools.Method(typeof(BotMover), nameof(BotMover.SetPose), new[] { typeof(float) }),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AdvMoveBotPose))
        );
        h.Patch(
            AccessTools.Method(
                typeof(Player.FirearmController),
                nameof(Player.FirearmController.InitiateShot)
            ),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AdvMoveShot))
        );
        var sain = typeof(BotComponent).Assembly;
        h.Patch(
            AccessTools.Method(
                sain.GetType("SAIN.Layers.Combat.Solo.Cover.SeekCoverAction", true),
                "Update"
            ),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AdvMoveSeekCover))
        );
        h.Patch(
            AccessTools.Method(
                sain.GetType("SAIN.Layers.Combat.Solo.RushEnemyAction", true),
                "enemyInSight"
            ) ?? throw new MissingMethodException("RushEnemyAction.enemyInSight"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AdvMoveRushInSight))
        );
        h.Patch(
            AccessTools.Method(
                sain.GetType("SAIN.Layers.Combat.Solo.AvoidGrenadeAction", true),
                "Update"
            ),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AdvMoveGrenadeAction))
            {
                priority = Priority.First + 1,
            }
        );
        h.Patch(
            AccessTools.Method(typeof(SAINSteeringClass), "TickPlayerSteering"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AdvMoveSteering))
        );
        h.Patch(
            AccessTools.Method(
                sain.GetType("SAIN.SAINComponent.Classes.WeaponFunction.AimDownSightsController", true),
                "ManualUpdate"
            ),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AdvMoveAds))
        );
        h.Patch(
            AccessTools.Method(
                sain.GetType("SAIN.SAINComponent.Classes.BotHitByEnemyClass", true),
                "GetHit"
            ),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AdvMoveHit))
        );
        h.Patch(
            AccessTools.Method(
                sain.GetType("SAIN.SAINComponent.Classes.Mover.ProneClass", true),
                "SetProne"
            ),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AdvMoveProne))
        );
    }

    // Plugin.Update: raid start/end bookkeeping and the per-frame push of moving bots.
    private static void TickAdvancedMovement()
    {
        var current = Singleton<GameWorld>.Instance;
        if (current == null)
            current = null; // Normalize destroyed Unity objects.
        if (!ReferenceEquals(advMoveWorld, current))
        {
            AdvMoveCounters.Flush();
            Comt.Reset();
            advMoveWorld = current;
            if (current != null)
            {
                AdvancedMovementInterop.Refresh();
                if (AdvMoveOn)
                    AdvMoveLog.Info("[AdvMove] " + AdvancedMovementInterop.Describe());
            }
        }
        if (current != null)
            Comt.Tick();
    }

    private static void AdvMoveBodyBefore(Player __instance)
    {
        if (Comt.AnyBody && Comt.HasBody(__instance))
            AdvancedMovementInterop.ApplyBody(__instance);
    }

    // A far bot's animator is switched to CullUpdateTransforms at the end of VisualPass;
    // while its clip runs it keeps animating (a stale pose flipped the body otherwise).
    private static void AdvMoveBodyAfter(Player __instance)
    {
        if (Comt.AnyBody && Comt.HasBody(__instance))
            Comt.KeepAnimating(__instance);
    }

    // While COMET pushes a bot through a slide/dive its own walk input is ignored...
    private static void AdvMoveInput(Player __instance, ref Vector2 direction)
    {
        if (Comt.AnyBusy && Comt.IsBusy(__instance))
            direction = Vector2.zero;
    }

    // ...and it doesn't start sprinting again mid-slide.
    private static void AdvMoveSprint(Player __instance, ref bool enable)
    {
        if (enable && Comt.AnyBusy && Comt.IsBusy(__instance))
            enable = false;
    }

    // EFT's BotMover pulls a bot that left its path back (and re-links an off-navmesh one)
    // every physics frame - mid-dive that yanked it back. The move re-links it at the end.
    private static bool AdvMoveBotMover(BotMover __instance) =>
        !Comt.AnyMoving || !Comt.IsMoving(__instance._owner?.GetPlayer);

    // SAIN keeps the target pose standing; under a slide clip the body stays crouched.
    private static void AdvMoveBotPose(BotMover __instance, ref float targetPose)
    {
        if (Comt.AnyMoving && Comt.IsMoving(__instance._owner?.GetPlayer))
            targetPose = 0f;
    }

    private const float AdvMoveShotSpread = 1.0f;
    private const float AdvMoveShotMaxCorrection = 12f;

    // A clip lays the torso back, so the muzzle sits 0.3-0.5 m off the aim line and a
    // shot flies parallel to it, past the target. Only while a bot's clip plays: send it
    // from the muzzle to the point the bot aimed at (its own aim error kept), with a small
    // 1 deg moving-shot spread. Not touched when the aim point is > 12 deg off the look.
    private static void AdvMoveShot(
        Player.FirearmController __instance,
        Vector3 shotPosition,
        ref Vector3 shotDirection
    )
    {
        if (!Comt.AnyBody || Instance?.config?.AdvancedMovement.MovingShotFix != true)
            return;
        var player = __instance._player;
        if (player == null || !player.IsAI || !Comt.HasBody(player))
            return;
        if (player.AIData?.BotOwner?.AimingManager?.CurrentAiming is not BotAimingData aim)
            return;
        var look = player.LookDirection;
        var to = aim.EndTargetPoint - shotPosition;
        if (to.sqrMagnitude < 1f || Vector3.Angle(look, to) > AdvMoveShotMaxCorrection)
            return;
        var dir = Quaternion.FromToRotation(look, shotDirection) * to.normalized;
        var perp = Vector3.Cross(dir, Vector3.up);
        if (perp.sqrMagnitude < 0.0001f)
            perp = Vector3.right;
        perp = Quaternion.AngleAxis(UnityEngine.Random.Range(0f, 360f), dir) * perp.normalized;
        shotDirection = (
            Quaternion.AngleAxis(AdvMoveShotSpread * Mathf.Sqrt(UnityEngine.Random.value), perp)
            * dir
        ).normalized;
        AdvMoveCounters.Count("advmove.shot.move");
    }

    private const float CoverSlideSeenRange = 50f;
    private const float CoverSlideFaceOffRange = 20f;

    // Official SeekCoverAction.Update: a sprint to cover under fire (or with the enemy in
    // sight) may end in a slide; running away under fire, a zig-zag slide or a desperate dive.
    private static bool AdvMoveSeekCover(object __instance)
    {
        if (!AdvMoveOn || !AdvancedMovementInterop.BotMotionReady)
            return true;
        var b = (__instance as SAIN.Layers.BotAction)?.Bot;
        if (b?.Player == null || !BotEligibility.Supports(b.Player, Instance!.config))
            return true;
        if (Comt.IsMoving(b.Player))
            return false;
        if (!b.Player.IsSprintEnabled)
            return true;
        var enemy = b.GoalEnemy;
        var memory = b.BotOwner.Memory;
        float now = Time.time;
        bool fire = memory != null && memory.UnderFireTime > 0f && now - memory.UnderFireTime < 3f;
        bool seen = enemy != null && (enemy.IsVisible || (enemy.Seen && enemy.TimeSinceSeen < 3f));
        var point = b.Cover.CoverPoint_MovingTo;
        if (point != null && !point.BotInThisCover && (fire || seen))
        {
            bool far =
                !fire
                && enemy != null
                && (enemy.EnemyPosition - b.Position).sqrMagnitude
                    > CoverSlideSeenRange * CoverSlideSeenRange;
            bool faceOff =
                enemy != null
                && enemy.IsVisible
                && (enemy.EnemyPosition - b.Position).sqrMagnitude
                    <= CoverSlideFaceOffRange * CoverSlideFaceOffRange;
            string why = (fire ? (seen ? "fire+seen" : "fire") : "seen") + (faceOff ? " face-off" : "");
            if (!far && Comt.TryCoverSlide(b, point, point.Position, why, faceOff))
                return false;
        }
        bool fire2 = memory != null && memory.UnderFireTime > 0f && now - memory.UnderFireTime < 2f;
        if (enemy == null || (!fire2 && !enemy.IsVisible))
            return true;
        var threat = enemy.KnownPlaces.LastKnownPosition ?? enemy.EnemyPosition;
        float coverDistance = point != null ? (point.Position - b.Position).magnitude : 99f;
        string evasiveWhy = fire2 ? (enemy.IsVisible ? "fire+seen" : "fire") : "seen";
        return !Comt.TryEvasiveMove(b, threat, coverDistance, evasiveWhy);
    }

    // Official RushEnemyAction.enemyInSight: a rushing Chad/GigaChad/Wreckless that just got
    // eyes on its enemy may slide at it (aiming and firing from the hip) instead of dropping the sprint.
    private static bool AdvMoveRushInSight(object __instance)
    {
        if (!AdvMoveOn || !AdvancedMovementInterop.BotMotionReady)
            return true;
        var b = (__instance as SAIN.Layers.BotAction)?.Bot;
        if (b?.Player == null || !BotEligibility.Supports(b.Player, Instance!.config))
            return true;
        if (Comt.IsMoving(b.Player))
            return false;
        return !Comt.TryRushSlide(b, b.GoalEnemy);
    }

    // NativeRushJump (M12): at a rush jump moment the bot may sprint-slide instead of the
    // jump, aiming at its enemy. Tried at most every 3 s per bot (bunny hops call every frame).
    private static bool TryAdvMoveRushJump(BotComponent b)
    {
        if (!AdvMoveOn || !AdvancedMovementInterop.BotMotionReady || b?.Player == null)
            return false;
        if (Comt.IsMoving(b.Player))
            return true;
        var enemy = b.GoalEnemy;
        if (enemy == null || !BotEligibility.Supports(b.Player, Instance!.config))
            return false;
        var s = Instance!.states.TryGetValue(b, out var st) ? st : null;
        if (s == null || Time.time < s.AdvMoveNextRushTry)
            return false;
        s.AdvMoveNextRushTry = Time.time + 3f;
        if (enemy.InLineOfSight)
            return Comt.TrySprintSlideShot(b, enemy, true);
        var corners = enemy.Path.PathCorners;
        int count = enemy.Path.PathCornerCount;
        Vector3? line =
            corners != null && count > 2 ? corners[count - 1] - corners[count - 2] : null;
        return Comt.TrySprintSlideShot(b, enemy, false, line);
    }

    // Official AvoidGrenadeAction.Update: nothing to decide while the bot is mid-dive.
    private static bool AdvMoveGrenadeAction(object __instance)
    {
        if (!Comt.AnyMoving)
            return true;
        var b = (__instance as SAIN.Layers.BotAction)?.Bot;
        return b?.Player == null || !Comt.IsMoving(b.Player);
    }

    // G05 escape, at the moment the bot would drop prone because it can't outrun the
    // blast: dive away first (own grenade: never - it read as the thrower flopping down).
    private static bool TryAdvMoveGrenadeDive(BotComponent b, Vector3 away, GrenadeTrackerClass? tracker)
    {
        if (!AdvMoveOn || !AdvancedMovementInterop.BotMotionReady || b?.Player == null)
            return false;
        if (!BotEligibility.Supports(b.Player, Instance!.config))
            return false;
        var grenade = tracker?.Grenade;
        if (grenade != null && grenade.ProfileId == b.ProfileId)
        {
            AdvMoveCounters.Count("advmove.dive.ownGrenade");
            grenade = null;
        }
        return Comt.TryGrenadeDive(b, away, grenade != null ? grenade.transform.position : null);
    }

    // While sliding or diving the look stays where the body faced at the start (the clip
    // was picked against it); an upper body swung to the enemy mid-slide looked clumsy.
    private static bool AdvMoveSteering(SAINSteeringClass __instance)
    {
        if (!Comt.AnyMoving)
            return true;
        var b = __instance.Bot;
        if (b?.Player == null || !Comt.TryGetMoveLook(b.Player, out var look))
            return true;
        b.PlayerComponent.CharacterController.SetTargetLookDirection(look, b.BotOwner, b);
        return false;
    }

    // Sliding or diving fires from the hip, like sprinting.
    private static void AdvMoveAds(object __instance)
    {
        if (!Comt.AnyMoving)
            return;
        var ads = Traverse.Create(__instance);
        var b = ads.Property("Bot").GetValue<BotComponent>();
        if (b?.Player != null && Comt.IsMoving(b.Player))
            ads.Property("AimingDownSights").SetValue(false);
    }

    // Hits in the last 2 s make a run to cover desperate (desperate dive).
    private static void AdvMoveHit(object __instance)
    {
        if (!AdvMoveOn)
            return;
        var b = Traverse.Create(__instance).Property("Bot").GetValue<BotComponent>();
        Comt.NoteHit(b?.Player);
    }

    // Right after a dive: no lie/get-up flip-flop (the body shook at ~9 Hz otherwise).
    private static bool AdvMoveProne(object __instance, bool value)
    {
        if (!Comt.AnyBody)
            return true;
        var b = Traverse.Create(__instance).Property("Bot").GetValue<BotComponent>();
        return Comt.ProneToggleAllowed(b, value);
    }
}
