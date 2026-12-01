using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Comet.Core;
using Comfort.Common;
using EFT;
using EFT.HandBook;
using EFT.InventoryLogic;
using HarmonyLib;
using SAIN.Components;
using SAIN.Components.BotComponentSpace.Classes.EnemyClasses;
using SAIN.Preset.Shared.Enums;
using SAIN.SAINComponent.Classes;
using SAIN.SAINComponent.Classes.EnemyClasses;
using SAIN.SAINComponent.Classes.Memory;
using SAIN.SAINComponent.Classes.WeaponFunction;
using UnityEngine;

namespace Comet.Client;

public sealed partial class Plugin
{
    private readonly ConditionalWeakTable<Enemy, ConflictEncounter> conflictEncounters = new();
    private readonly List<Item> avoidanceCargo = new(48);
    private static readonly EquipmentSlot[] CargoSlots = { EquipmentSlot.Backpack, EquipmentSlot.Pockets, EquipmentSlot.TacticalVest };
    private bool avoidanceReady;

    private void PatchConflictAvoidance(Harmony h)
    {
        h.Patch(AccessTools.Method(typeof(SAINShootData), "ShootWhenAimComplete"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AvoidanceAimedFire)));
        h.Patch(AccessTools.Method(typeof(ManualShootClass), nameof(ManualShootClass.TryShoot)),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(AvoidanceManualFire)));
        PatchKnownContactRules(h);
        avoidanceReady = true;
    }

    private bool CarriesValuableLoot(BotComponent bot, BotState s, int threshold, float now)
    {
        if (now < s.CargoSampleUntil && s.CargoSampleThreshold == threshold) return s.ValuableCargo;
        var handbook = Singleton<Handbook>.Instance;
        var equipment = bot.Player.Inventory?.Equipment;
        if (handbook == null || equipment == null) return false;
        double total = 0;
        try
        {
            foreach (var slot in CargoSlots)
            {
                if (equipment.GetSlot(slot)?.ContainedItem is not CompoundItem container) continue;
                foreach (var grid in container.Grids)
                    foreach (var item in grid.Items)
                        item.GetAllItemsNonAlloc(avoidanceCargo);
            }
            foreach (var item in avoidanceCargo)
            {
                total += (double)handbook.GetBasePrice(item.TemplateId) * Math.Max(0, item.StackObjectsCount);
                if (total >= threshold) break;
            }
        }
        finally { avoidanceCargo.Clear(); }
        s.CargoSampleUntil = now + 5;
        s.CargoSampleThreshold = threshold;
        return s.ValuableCargo = total >= threshold;
    }

    private static bool AvoidanceExtraction(BotComponent b)
    {
        var native = b.Memory.Extract;
        if (b.Info.ForceExtract || native.ExfilPosition.HasValue && native.ExtractReason != EExtractReason.None)
            return true;
        if (orbitExtractReason == null || restOrbitObjective?.Invoke(b.ProfileId) is not { } objective) return false;
        return orbitExtractReason.GetValue(objective) is string { Length: > 0 };
    }

    private static bool ImmediateThreat(BotComponent b, Enemy e) =>
        b.BotOwner.Memory.IsUnderFire || b.Suppression.IsSuppressed || b.EnemyController.VisibleEnemies.Count > 1
        || b.Medical.TimeLastShot > 0 && b.Medical.TimeSinceShot < 3
        || e.Status.ShotAtMeRecently || e.Status.ShotMeRecently || e.IsVisible && e.RealDistance < 12
        || b.Decision.DogFightDecision.DogFightActive || b.Grenade.GrenadeDangerPoint != null;

    private static bool WithdrawalPossible(BotComponent b) =>
        b.Cover.CoverInUse != null || b.Cover.CoverPoints is { Count: > 0 };

    private bool ChooseConflictAvoidance(BotComponent b, BotState s, Enemy e, Situation situation,
        ref ECombatDecision decision, ref bool accepted)
    {
        var c = config!.ConflictAvoidance;
        if (!avoidanceReady || c.ChanceScale <= 0 || e.IsZombie || s.ArbitratingSquad
            || !ReferenceEquals(b.GoalEnemy, e)) return false;

        float now = Time.time;
        if (!conflictEncounters.TryGetValue(e, out var choice))
        {
            if (!e.IsVisible) return false;
            conflictEncounters.Add(e, choice = new());
        }
        bool first = choice.FirstDecision(now);
        if (!first && choice.Action == AvoidanceAction.None) return false;
        bool danger = ImmediateThreat(b, e) || b.BotOwner.ShootData.Shooting;
        bool looking = e.IsVisible && e.EnemyLookingAtMe;
        bool cover = WithdrawalPossible(b);
        string reason = "";
        if (first && e.IsVisible && !danger && (e.EnemyInfo.PersonalLastShootTime < 0
            || now - e.EnemyInfo.PersonalLastShootTime > 60))
        {
            bool leaving = AvoidanceExtraction(b);
            int threshold = c.CargoThreshold(situation.Personality);
            bool valuable = CarriesValuableLoot(b, s, threshold, now);
            bool scav = !looking && situation.RecognizedEnemy.Role == ContactRole.Scav;
            double chance = ConflictEncounter.Chance(situation.Personality, valuable, leaving, situation.Hurt, scav, c.ChanceScale);
            if (chance > 0)
                choice.Start(now, chance, UnityEngine.Random.value, looking,
                    (leaving || situation.Hurt) && b.Cover.CoverInUse?.BotInThisCover != true, cover);
            if (!config.QuietLogging)
                Logger.LogDebug($"A14 {b.ProfileId} vs {e.EnemyProfileId} personality={situation.Personality} cargoThreshold={threshold} valuable={valuable} chance={chance:F2} action={choice.Action}");
            reason = leaving ? "extracting" : valuable ? "valuable-cargo" : situation.Hurt ? "wounded" : "unaware-scav";
        }
        if (!choice.Continue(now, danger, looking, cover))
        {
            if (ReferenceEquals(s.AvoidedEnemy, e)) s.AvoidedEnemy = null;
            return false;
        }
        if (choice.Action == AvoidanceAction.BreakContact && WithdrawalEnabled && reason.Length > 0)
        {
            var retreat = s.Withdrawal ??= new();
            retreat.Memory.Contact(now, b.Squad?.Members == null ? 0 : TradeGroup(b));
            retreat.Begin(now, reason, (float)c.WithdrawalTime);
            if (RequestWithdrawal(b,s,e,situation,ref decision,ref accepted))
            {
                choice.Stop();
                return true;
            }
        }
        if (!ReferenceEquals(s.AvoidedEnemy, e) || s.Feature != "A14" || s.Decision.Length == 0)
        {
            if (ReferenceEquals(s.AvoidedEnemy, e)) s.AvoidedEnemy = null;
            Release(s, "conflict-avoidance");
            s.Situation = situation;
            s.Feature = "A14";
            s.Decision = choice.Action == AvoidanceAction.LetPass ? "LetEnemyPass" : "BreakContact";
            s.AvoidedEnemy = e;
            Emit(s, "selected", reason.Length > 0 ? reason : "avoiding-contact");
        }
        s.Expected = decision = choice.Action == AvoidanceAction.LetPass ? ECombatDecision.Freeze : ECombatDecision.SeekCover;
        s.RequestedFrame = Time.frameCount;
        accepted = true;
        return true;
    }

    // Only the accepted, personal avoidance action can hold fire or stop pursuit.
    // A change of target, native safety action or incoming shot takes effect between decision ticks.
    private bool IsAvoiding(BotComponent b, Enemy enemy, out ConflictEncounter? choice)
    {
        choice = null;
        if (enemy == null || !states.TryGetValue(b, out var s) || !ReferenceEquals(enemy, s.AvoidedEnemy)
            || s.Feature != "A14" || s.ActiveLabel.Length == 0 || s.Retired
            || config?.Enabled != true || !config.ConflictAvoidance.Enabled || !Authority
            || !NativeAdapter.IsSupportedAi(b) || !b.BotActive || b.GameEnding || Ghost(b.ProfileId)
            || !ReferenceEquals(b.GoalEnemy, enemy) || !conflictEncounters.TryGetValue(enemy, out choice))
            return false;
        bool danger = ImmediateThreat(b, enemy) || b.Decision.CurrentCombatDecision != s.Expected
            || b.Decision.CurrentSelfDecision != ESelfActionType.None || b.Decision.CurrentSquadDecision != ESquadDecision.None;
        return choice.Continue(Time.time, danger, enemy.IsVisible && enemy.EnemyLookingAtMe, WithdrawalPossible(b));
    }

    private static bool MayAvoid(Enemy? enemy) => enemy != null && Instance is { } p
        && p.conflictEncounters.TryGetValue(enemy, out var choice) && choice.Action != AvoidanceAction.None;

    private static bool WithholdWithdrawalShot(BotComponent bot, Enemy enemy)
    {
        if (!Api.Decisions.HasWithdrawals || Instance is not { } p || !p.WithdrawalEnabled
            || !p.states.TryGetValue(bot, out var s) || s.ActiveLabel != "COMET:BreakContact"
            || s.Withdrawal?.Memory.Active(Time.time) != true || enemy == null
            || !ReferenceEquals(enemy,bot.GoalEnemy) || s.Expected != bot.Decision.CurrentCombatDecision
            || bot.Decision.CurrentSelfDecision != ESelfActionType.None || bot.Decision.CurrentSquadDecision != ESquadDecision.None
            || !bot.BotActive || !p.Authority || p.Ghost(s.ProfileId))
            return false;
        // A retreating bot can still answer incoming fire or a threat facing it.
        return !ImmediateThreat(bot,enemy) && !(enemy.IsVisible && enemy.EnemyLookingAtMe);
    }

    private static bool AvoidanceAimedFire(BotComponent bot, Enemy Enemy)
    {
        if (WithholdWithdrawalShot(bot, Enemy)) return false;
        if (!MayAvoid(Enemy)) return true;
        return Instance?.IsAvoiding(bot, Enemy, out _) != true;
    }

    private static bool AvoidanceManualFire(ManualShootClass __instance, Enemy Enemy, ref bool __result)
    {
        if (!WithholdWithdrawalShot(__instance.Bot, Enemy)
            && (!MayAvoid(Enemy) || Instance?.IsAvoiding(__instance.Bot, Enemy, out _) != true)) return true;
        __result = false;
        return false;
    }

    private static void LeaveAvoidedContact(EnemyKnownChecker __instance, ref bool __result)
    {
        if (!__result) return;
        var e = abandonmentEnemy(__instance);
        if (e == null) return;
        var plugin = Instance;
        if (plugin != null && plugin.WithdrawalEnabled && plugin.states.TryGetValue(e.Bot, out var state)
            && state.Withdrawal is { } retreat && retreat.Memory.Announced && retreat.Memory.Active(Time.time)
            && ReferenceEquals(e.Bot.GoalEnemy, e) && !e.IsVisible && e.TimeSinceSeen >= 1.5f
            && e.TimeSinceLastKnownUpdated >= 1.5f && plugin.Authority && e.Bot.BotActive
            && !plugin.Ghost(state.ProfileId) && NativeAdapter.IsSupportedAi(e.Bot)
            && (retreat.Arrived || NativeCoverProtects(e.Bot)) && !ImmediateThreat(e.Bot,e))
        { __result = false; return; }
        if (!MayAvoid(e)) return;
        if (!e.IsVisible && Instance is { } p && p.IsAvoiding(e.Bot, e, out var choice)
            && choice!.CanLeaveContact(false, e.TimeSinceSeen, e.TimeSinceLastKnownUpdated))
        {
            choice.Stop();
            __result = false;
        }
    }
}
