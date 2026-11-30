using Comet.Core;
using EFT;
using EFT.Ballistics;
using SAIN.Components;
using SAIN.Models.Structs;
using SAIN.Preset.Shared.Enums;
using SAIN.SAINComponent.Classes.EnemyClasses;
using SAIN.SAINComponent.SubComponents.CoverFinder;
using UnityEngine;

namespace Comet.Client;

public sealed partial class Plugin
{
    private static bool PersonallySpotted(Enemy enemy) =>
        enemy.IsVisible || enemy.KnownPlaces.LastSeenPlace != null;

    // Runs before SAIN processes the hit. Checking damage range does not pass
    // the shooter's transform to the cover finder, steering or squad.
    private bool TryRememberDistantHit(BotComponent bot, DamageInfo hit)
    {
        if (!config!.EnablePmcs || BotEligibility.Kind(bot.Player) != "pmc") return false;
        var shooter = hit.Player?.iPlayer;
        if (shooter?.HealthController?.IsAlive != true || shooter.ProfileId == bot.ProfileId
            || !IncomingFireCover.Qualifies((shooter.Position - bot.Position).sqrMagnitude,
                config.IncomingFireCover.MinimumDistance, hit.DamageType == EDamageType.Bullet,
                hit.DelayedDamage)) return false;
        var group = bot.BotOwner.BotsGroup;
        if (group == null || group.IsAlly(shooter) || bot.Squad?.Members?.ContainsKey(shooter.ProfileId) == true)
            return false;
        // CheckAddEnemy accepts an existing EFT enemy or group enemy. Do not
        // change faction relations to manufacture a target from friendly fire.
        var enemy = bot.EnemyController.CheckAddEnemy(shooter);
        if (enemy == null || !ContactSafety.Allows(bot, enemy) || PersonallySpotted(enemy)) return false;

        if (!enemy.LastKnownPosition.HasValue)
        {
            // With no visual, hearing or squad contact at all, SAIN's finder has
            // no target. Supply only a coarse incoming sector from the wound.
            var dir = hit.Direction;
            if (ImpactReaction.Sector(dir.x, dir.y, dir.z) is not double sector) return false;
            float yaw = (float)sector * Mathf.Deg2Rad;
            enemy.KnownPlaces.UpdatePersonalHeardPosition(new SAINHearingReport
            {
                position = bot.Position + new Vector3(Mathf.Sin(yaw), 0, Mathf.Cos(yaw)) * 30f,
                placeType = EEnemyPlaceType.Injury, soundType = SAINSoundType.Shot,
                isDanger = true, shallReportToSquad = false,
            }, Time.time);
        }
        GrenadeState(bot).Impact.IncomingFire.Hit(enemy.EnemyProfileId, Time.time);
        return true;
    }

    private static bool UsableImpactCover(CoverPoint? point) =>
        point != null && !point.CoverData.IsBad && !point.Spotted;

    private bool ChooseIncomingFireCover(BotComponent bot, BotState state, Enemy enemy, Situation situation,
        ref ECombatDecision result, ref bool accepted)
    {
        var cover = bot.Cover;
        if (!state.Impact.IncomingFire.WantsCover(enemy.EnemyProfileId, Time.time, PersonallySpotted(enemy),
                cover.CoverInUse?.BotInThisCover == true && UsableImpactCover(cover.CoverInUse))
            || bot.EnemyController.VisibleEnemies.Count > 0) return false;
        if (!UsableImpactCover(cover.CoverPoint_MovingTo) && !UsableImpactCover(cover.CoverInUse)
            && !cover.CoverPoints.Exists(UsableImpactCover)) return false;
        if (!state.Impact.IncomingFire.Selected || state.Feature != "A15" || state.Decision.Length == 0)
        {
            Release(state, "incoming-fire-cover");
            state.Situation = situation;
            state.Feature = "A15";
            state.Decision = "TakeCoverOnHit";
            state.Impact.IncomingFire.Selected = true;
            Emit(state, "selected", "distant-hit-before-visual-contact");
        }
        state.Expected = result = ECombatDecision.SeekCover;
        state.RequestedFrame = Time.frameCount;
        accepted = true;
        return true;
    }
}
