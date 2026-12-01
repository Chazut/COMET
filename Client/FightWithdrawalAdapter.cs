using System;
using System.Collections.Generic;
using Comet.Core;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using SAIN.Components;
using SAIN.Models.Enums;
using SAIN.Preset.Shared.Enums;
using SAIN.SAINComponent.Classes.EnemyClasses;
using SAIN.SAINComponent.Classes.Mover;
using SAIN.SAINComponent.SubComponents.CoverFinder;
using UnityEngine;
using UnityEngine.AI;
using Squad = SAIN.BotController.Classes.Squad;

namespace Comet.Client;

internal sealed class FightWithdrawalRuntime
{
    internal readonly FightWithdrawal Memory = new();
    internal CoverPoint? Destination, Rejected;
    internal float NextMove;
    internal bool Arrived, LowAmmo, Untreated;
    internal void Begin(float now, string reason, float duration)
    {
        Memory.Begin(now, reason, duration);
        Destination = Rejected = null;
        NextMove = now;
        Arrived = false;
    }
}

public sealed partial class Plugin
{
    private readonly List<Meds> withdrawalMeds = new();
    private bool WithdrawalEnabled => config?.Enabled == true && config.ConflictAvoidance.Enabled
        && config.ConflictAvoidance.WithdrawDuringCombat && config.ConflictAvoidance.ChanceScale > 0;
    private bool WithdrawalDeathsEnabled => WithdrawalEnabled && config!.ConflictAvoidance.WithdrawOnLoss;

    private void ObserveWithdrawalDeath(Squad squad, Player dead, IPlayer? attacker)
    {
        int survivors = 0;
        foreach (var mate in squad.Members.Values)
            if (mate != null && mate.ProfileId != dead.ProfileId && !mate.IsDead) survivors++;
        foreach (var b in squad.Members.Values)
        {
            if (b == null || b.ProfileId == dead.ProfileId || !NativeAdapter.IsSupportedAi(b)
                || !b.BotActive || b.GameEnding || Ghost(b.ProfileId)) continue;
            var eye = b.Transform.EyePosition;
            var to = dead.Position + Vector3.up * .9f - eye;
            if (to.sqrMagnitude > 80 * 80 || Vector3.Dot(b.Player.LookDirection, to.normalized) < .45f
                || Physics.Linecast(eye, eye + to, LayersMaskController.HighPolyWithTerrainMask)) continue;
            if (!states.TryGetValue(b, out var s))
            {
                if (states.Count >= 512) continue;
                states.Add(b, s = new BotState(b, config!, session));
            }
            var runtime = s.Withdrawal ??= new();
            string killer = attacker?.ProfileId ?? "";
            if (killer.Length > 0 && (!b.EnemyController.Enemies.TryGetValue(killer, out var seen) || !seen.IsVisible))
                killer = "";
            runtime.Memory.Death(Time.time, TradeGroup(b), dead.ProfileId, Math.Max(0, survivors - 1), killer);
        }
    }

    private static bool Outnumbered(BotComponent b)
    {
        int enemies = 0;
        foreach (var enemy in b.EnemyController.KnownEnemies)
            if (enemy != null && enemy.EnemyKnown && enemy.EnemyPlayer?.HealthController?.IsAlive == true
                && enemy.KnownPlaces.LastKnownPosition is Vector3 position
                && (enemy.IsVisible || enemy.TimeSinceLastKnownUpdated <= 12)
                && (position - b.Position).sqrMagnitude <= 120 * 120 && ContactSafety.Allows(b, enemy)) enemies++;
        if (enemies < 2) return false;
        int available = 1;
        if (b.Squad?.Members != null)
            foreach (var mate in b.Squad.Members.Values)
                if (mate != null && mate != b && !mate.IsDead && mate.BotActive
                    && (mate.Position - b.Position).sqrMagnitude <= 35 * 35) available++;
        return enemies > available;
    }

    private static readonly EquipmentSlot[] FightingSlots = { EquipmentSlot.FirstPrimaryWeapon,
        EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster };

    private bool LowUsableAmmunition(BotComponent b, BotState s, int threshold)
    {
        if (b.Player.InventoryController == null || b.Player.Inventory?.Equipment == null) return false;
        using var resources = s.ReloadTiming.ReturnInventory.Begin();
        foreach (var slot in FightingSlots)
            if (SlotGun(b, slot) is Weapon gun && IndoorRifleSupply.Enough(gun, b.Player.InventoryController,
                    resources, threshold + 1, includePacking: true)) return false;
        return true;
    }

    private bool LacksTreatment(BotComponent b)
    {
        if (b.Player.InventoryController == null || b.Player.HealthController == null) return false;
        var health = b.Player.HealthController;
        try
        {
            b.Player.InventoryController.GetAcceptableItemsNonAlloc<Meds>(LoadoutAdapter.Carried, withdrawalMeds);
            foreach (var part in medicalParts)
            {
                bool destroyed = health.IsBodyPartDestroyed(part);
                var hp = health.GetBodyPartHealth(part, false);
                EDamageEffectType? need = health.FindActiveEffect<IHeavyBleeding>(part) != null ? EDamageEffectType.HeavyBleeding
                    : health.FindActiveEffect<ILightBleeding>(part) != null ? EDamageEffectType.LightBleeding
                    : destroyed ? EDamageEffectType.DestroyedPart
                    : health.FindActiveEffect<IFracture>(part) != null ? EDamageEffectType.Fracture : null;
                if (!need.HasValue && !NeedsHp(hp.Normalized, part, b.BotOwner.Settings.FileSettings.Mind.PART_PERCENT_TO_HEAL)) continue;
                bool treatable = false;
                foreach (var item in withdrawalMeds)
                {
                    if (item is Stimulator || !MedicalUsable(b, item, part)) continue;
                    bool secureOnly = need == EDamageEffectType.DestroyedPart
                        ? b.BotOwner.Settings.FileSettings.Mind.SURGE_KIT_ONLY_SAFE_CONTAINER
                        : b.BotOwner.Settings.FileSettings.Mind.MEDS_ONLY_SAFE_CONTAINER;
                    if (secureOnly && LoadoutAdapter.RootSlot(item, b.Player.Inventory.Equipment) != EquipmentSlot.SecuredContainer) continue;
                    if (need.HasValue)
                    {
                        if (!Treats(item, need.Value)) continue;
                        if (need is EDamageEffectType.HeavyBleeding or EDamageEffectType.LightBleeding
                            && !CoversBleedAfterHp(item, need.Value, Math.Max(0, hp.Maximum - hp.Current))) continue;
                    }
                    else if (!CanRestoreHp(item)) continue;
                    treatable = true;
                    break;
                }
                if (!treatable) return true;
            }
            return false;
        }
        finally { withdrawalMeds.Clear(); }
    }

    // One observer and one draw per material change, including declined draws.
    private bool ConsiderWithdrawal(BotComponent b, BotState s, Enemy e)
    {
        if (!WithdrawalEnabled) { s.Withdrawal = null; return false; }
        if (e == null || e.IsZombie || !ReferenceEquals(e, b.GoalEnemy)
            || !ContactSafety.Allows(b,e)) return false;
        var c = config!.ConflictAvoidance;
        var r = s.Withdrawal ??= new();
        var m = r.Memory;
        float now = Time.time;
        if (!e.IsVisible && (!e.EnemyKnown || e.TimeSinceLastKnownUpdated > 20)) return m.Active(now);
        m.Contact(now, b.Squad?.Members == null ? 0 : TradeGroup(b));
        if (now < m.NextSample) return m.Active(now);
        m.NextSample = now + 1;
        bool checkSupplies = c.WithdrawOnSupplies && now - m.Since >= c.SupplyFightTime;
        if (checkSupplies && now >= m.NextSupplies)
        {
            m.NextSupplies = now + 3;
            r.LowAmmo = LowUsableAmmunition(b, s, c.WithdrawalAmmo);
            r.Untreated = b.Memory.Health.HealthStatus is ETagStatus.BadlyInjured or ETagStatus.Dying && LacksTreatment(b);
        }
        var cause = m.NewCause(now, c.WithdrawOutnumbered && Outnumbered(b),
            checkSupplies && r.LowAmmo, checkSupplies && r.Untreated, c.WithdrawOnLoss);
        if (cause == WithdrawalCause.None) return m.Active(now);
        string personality = b.Info.Personality.ToString();
        bool valuable = CarriesValuableLoot(b,s,c.CargoThreshold(personality),now);
        bool exposedKiller = m.Attacker == e.EnemyProfileId && e.IsVisible
            && e.Status.VulnerableAction is EEnemyAction.Reloading or EEnemyAction.Healing or EEnemyAction.UsingSurgery;
        double chance = FightWithdrawal.Chance(c, personality, cause, valuable, AvoidanceExtraction(b), exposedKiller);
        float roll = UnityEngine.Random.value;
        if (!config.QuietLogging) Logger.LogDebug($"A14 {b.ProfileId} setback={cause} chance={chance:F2} roll={roll:F2}");
        if (roll >= chance) return false;
        r.Begin(now, FightWithdrawal.Label(cause), (float)c.WithdrawalTime);
        return true;
    }

    private bool WithdrawalPreemptsSquad(BotComponent b, BotState s)
    {
        if (!WithdrawalEnabled || s.Withdrawal == null || !NativeAdapter.IsSupportedAi(b)
            || !b.BotActive || b.GameEnding || !Authority || Ghost(b.ProfileId)) return false;
        var enemy = b.GoalEnemy;
        if (enemy == null || MustDefendWithdrawal(b, enemy)) return false;
        if (!s.Withdrawal.Memory.Active(Time.time) && !ConsiderWithdrawal(b,s,enemy)) return false;
        return s.Withdrawal.Destination != null || NativeCoverProtects(b) || WithdrawalPossible(b);
    }

    private static bool MustDefendWithdrawal(BotComponent b, Enemy e) =>
        b.Decision.DogFightDecision.DogFightActive || b.Grenade.GrenadeDangerPoint != null
        || e.IsVisible && e.RealDistance < 12f;

    private static CoverPoint? WithdrawalDestination(BotComponent b, Enemy e, FightWithdrawalRuntime r)
    {
        if (e.KnownPlaces.LastKnownPosition is not Vector3 threat) return null;
        var origin = b.Position;
        var away = (origin - threat).normalized;
        Vector3? ally = null;
        float nearest = 120f * 120f;
        if (b.Squad?.Members != null)
            foreach (var mate in b.Squad.Members.Values)
                if (mate != null && mate != b && !mate.IsDead && mate.BotActive)
                {
                    float d = (mate.Position - origin).sqrMagnitude;
                    if (d < nearest) { nearest = d; ally = mate.Position; }
                }
        CoverPoint? best = null;
        float bestScore = float.NegativeInfinity;
        foreach (var point in b.Cover.CoverPoints)
        {
            if (!UsableImpactCover(point) || point == r.Rejected || !SeasonalCoverUsable(b, point)
                || point.PathData.Path?.status != NavMeshPathStatus.PathComplete) continue;
            var delta = point.Position - origin;
            float progress = Vector3.Dot(delta, away);
            if (progress <= 1f || delta.sqrMagnitude < 4f) continue;
            float regroup = ally.HasValue ? Mathf.Sqrt(nearest) - Vector3.Distance(ally.Value, point.Position) : 0;
            float score = progress - delta.magnitude * .25f + Mathf.Clamp(regroup,-8f,8f) * .5f;
            if (score > bestScore) { bestScore = score; best = point; }
        }
        return best;
    }

    private bool ChooseFightWithdrawal(BotComponent b, BotState s, Enemy e, Situation situation,
        ref ECombatDecision result, ref bool accepted)
    {
        if (!ConsiderWithdrawal(b,s,e)) return false;
        return RequestWithdrawal(b,s,e,situation,ref result,ref accepted);
    }

    private bool RequestWithdrawal(BotComponent b, BotState s, Enemy e, Situation situation,
        ref ECombatDecision result, ref bool accepted)
    {
        if (MustDefendWithdrawal(b,e)) return false;
        var r = s.Withdrawal!;
        if (r.Destination != null && (!UsableImpactCover(r.Destination) || !b.Cover.CoverPoints.Contains(r.Destination)))
        { r.Destination = null; r.Arrived = false; }
        if (r.Destination != null)
            r.Arrived = r.Destination.BotInThisCover || (r.Destination.Position - b.Position).sqrMagnitude <= 1.5f * 1.5f;
        else if (Time.time >= r.NextMove)
        {
            r.Destination = WithdrawalDestination(b,e,r);
            if (r.Destination == null)
            {
                r.Rejected = null;
                r.NextMove = Time.time + 1;
            }
        }
        if (r.Destination == null && !NativeCoverProtects(b)) return false;
        if (r.Arrived || r.Destination == null)
            r.Memory.ReachedCover(Time.time, (float)config!.ConflictAvoidance.WithdrawalTime);
        if (s.Feature != "A14" || s.Decision != "BreakContact" || s.AvoidedEnemy != null)
        {
            Release(s, "fight-withdrawal");
            s.Situation = situation;
            s.Feature = "A14";
            s.Decision = "BreakContact";
            Emit(s, "selected", r.Memory.Announced ? "withdrawal-resumed" : r.Memory.Reason);
        }
        s.Expected = result = r.Arrived || r.Destination == null ? ECombatDecision.Freeze : ECombatDecision.SeekCover;
        s.RequestedFrame = Time.frameCount;
        accepted = true;
        return true;
    }

    private void FollowWithdrawal(BotComponent b, BotState s)
    {
        var r = s.Withdrawal;
        if (r?.Destination is not { } point || r.Arrived || !r.Memory.Active(Time.time)
            || ReferenceEquals(point,b.Cover.CoverPoint_MovingTo) || Time.time < r.NextMove) return;
        r.NextMove = Time.time + 1;
        if (b.Mover.GoToCoverPoint(point, true, ESprintUrgency.High))
            SourceCoverAccess.FollowWithdrawal(b.Cover, point);
        else { r.Rejected = point; r.Destination = null; }
    }
}
