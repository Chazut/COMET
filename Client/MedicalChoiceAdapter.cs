using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Comet.Core;
using EFT;
using EFT.Ballistics;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using HarmonyLib;
using Newtonsoft.Json;
using SAIN;
using SAIN.Components;
using SAIN.Preset.Shared.Enums;
using SAIN.SAINComponent.Classes.Decision;
using SAIN.SAINComponent.SubComponents.CoverFinder;
using UnityEngine;

namespace Comet.Client;

internal sealed class MedicalRuntime
{
    internal readonly MedicalChoice Policy = new();
    internal readonly SurgeryInterruption Interruption = new();
    internal readonly SourceSurgery SourceSurgery = new();
    internal float InterruptionAt,
        InterruptionLogAt;
    internal string InterruptionKey = "";
    internal readonly List<Meds> Items = new();
    internal readonly Dictionary<string, (Meds item, EBodyPart part)> Chosen = new();
    internal readonly Dictionary<string, MedicalOption> Best = new();
    internal readonly (double health, double missingHp, bool heavy, bool light, bool destroyed)[] Parts = new (
        double,
        double,
        bool,
        bool,
        bool
    )[7];
    internal WeakReference<Meds>? Item;
    internal CoverPoint? PendingCover;
    internal EBodyPart Part;
    internal int Token;
    internal float Next,
        SampleAt,
        LogAt;
    internal double BeforeHealth,
        BeforeResource;
    internal bool BeforeDestroyed,
        Callback,
        Fault,
        SurgeryOwned;
    internal bool ExternalSurgery;
    internal EBodyPart? ExternalSurgeryPart;
    internal string ExternalSurgeryItem = "";
    internal string Key = "";
}

public sealed partial class Plugin
{
    private static PropertyInfo surgeryBot = null!;
    private static readonly EBodyPart[] medicalParts =
    {
        EBodyPart.Head,
        EBodyPart.Chest,
        EBodyPart.Stomach,
        EBodyPart.LeftArm,
        EBodyPart.RightArm,
        EBodyPart.LeftLeg,
        EBodyPart.RightLeg,
    };
    private static readonly string[] medicalActions = { "FirstAid", "Stims", "Surgery" };
    private static readonly Func<double> medicalRoll = () => UnityEngine.Random.value;

    private static void PatchMedicalChoice(Harmony h)
    {
        h.Patch(
            AccessTools.Method(typeof(SelfActionDecisionClass), "StartBotHeal"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(ChooseMedical))
        );
        h.Patch(
            AccessTools.Method(typeof(SelfActionDecisionClass), "CheckContinueSelfAction"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(ContinueMedical))
        );
        foreach (var name in new[] { "DoFirstAid", "DoStims", "DoSurgery" })
            h.Patch(
                AccessTools.Method(typeof(SAINSelfActionClass), name),
                prefix: new HarmonyMethod(typeof(Plugin), nameof(ExecuteMedical))
            );
        var surgery = typeof(SAINSelfActionClass).Assembly.GetType(
            "SAIN.Layers.Combat.Solo.Cover.DoSurgeryAction",
            true
        )!;
        surgeryBot = AccessTools.Property(surgery, "Bot")
            ?? throw new MissingMemberException("H01 surgery bot");
        h.Patch(
            AccessTools.Method(surgery, "checkDoSurgery"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(ExecuteSurgery))
        );
        h.Patch(
            AccessTools.Method(typeof(Player.MedsController.MedsInHandsOperation), "HaveToContinue"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(CheckFirstAidRepeat))
        );
        h.Patch(
            AccessTools.Method(typeof(SAINSelfActionClass), "DoFirstAid"),
            transpiler: new HarmonyMethod(typeof(Plugin), nameof(RouteNativeFirstAidCheck))
        );
        // Original Stop restores destroyed limbs for free. Suppress only for our native kit operations.
        h.Patch(
            AccessTools.Method(surgery, "Stop"),
            transpiler: new HarmonyMethod(typeof(Plugin), nameof(SurgeryStopTranspiler)),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(SurgeryStopped))
        );
    }

    private static IEnumerable<CodeInstruction> SurgeryStopTranspiler(
        IEnumerable<CodeInstruction> codes
    )
    {
        int count = 0;
        foreach (var code in codes)
        {
            if (
                code.operand is MethodInfo m
                && m.Name == "RestoreBodyPart"
                && m.DeclaringType == typeof(ActiveHealthController)
            )
            {
                count++;
                var load = new CodeInstruction(code) { opcode = OpCodes.Ldarg_0, operand = null };
                yield return load;
                yield return new CodeInstruction(
                    OpCodes.Call,
                    typeof(Plugin).GetMethod(
                        nameof(NativeRestoreAfterSurgery),
                        BindingFlags.Static | BindingFlags.NonPublic
                    )!
                );
            }
            else
                yield return code;
        }
        if (count != 1)
            throw new InvalidOperationException("H01 native surgery Stop changed");
    }

    private static bool NativeRestoreAfterSurgery(
        ActiveHealthController health,
        EBodyPart part,
        float penalty,
        object action
    )
    {
        var b = (BotComponent)surgeryBot.GetValue(action)!;
        var p = Instance;
        if (p != null && p.states.TryGetValue(b, out var s) && s.Medical.SurgeryOwned)
            return false;
        return health.RestoreBodyPart(part, penalty); // Preserve the bool consumed by SAIN's original IL.
    }

    private static void SurgeryStopped(object __instance)
    {
        var p = Instance;
        var b = (BotComponent)surgeryBot.GetValue(__instance)!;
        if (p != null && p.states.TryGetValue(b, out var s))
            s.Medical.SurgeryOwned = false;
    }

    private bool MedicalActorScope(BotComponent b) =>
        config?.Enabled == true
        && config.MedicalChoice.Enabled
        && world != null
        && Authority
        && b != null
        && NativeAdapter.IsSupportedAi(b)
        && b.BotActive
        && !b.IsDead
        && !b.GameEnding
        && !Ghost(b.ProfileId);

    private bool MedicalScope(BotComponent b) =>
        MedicalActorScope(b) && (b.SAINLayersActive || PostCombatMedicalScope(b));

    private static ESelfActionType MedicalAction(string choice) =>
        choice == "FirstAid" ? ESelfActionType.FirstAid
        : choice == "Surgery" ? ESelfActionType.Surgery
        : choice == "Stims" ? ESelfActionType.Stims
        : ESelfActionType.None;

    private string MedicalPriority(BotComponent b, BotState s)
    {
        if (!b.BotOwner.Settings.FileSettings.Mind.CAN_USE_MEDS)
            return "medical-disabled-by-sain";
        if (
            b.BotOwner.Medecine == null
            || b.BotOwner.Medecine.Using
            || b.Player.HandsController is IMedsController
        )
            return "medical-already-in-use";
        return "";
    }

    private static bool ChooseMedical(
        SelfActionDecisionClass __instance,
        ref ESelfActionType Decision,
        ref bool __result
    ) => SelectMedical(__instance.Bot, ref Decision, ref __result);

    private static bool SelectMedical(BotComponent b, ref ESelfActionType Decision, ref bool __result)
    {
        var p = Instance;
        if (p == null || !p.MedicalScope(b))
            return true;
        BotState? s = null;
        try
        {
            if (!p.states.TryGetValue(b, out s))
            {
                if (p.states.Count >= 512)
                    return true;
                s = new BotState(b, p.config!, p.session);
                p.states.Add(b, s);
            }
            var r = s.Medical;
            if (r.Fault)
                return true;
            Decision = ESelfActionType.None;
            __result = false;
            if (r.Policy.Active)
            {
                Decision = MedicalAction(r.Policy.Trace!.Choice);
                __result = true;
                return false;
            }
            if (Time.time < r.Next)
                return false;
            r.Next = Time.time + (float)p.config!.MedicalChoice.Interval;
            p.doorClock.Restart();
            try
            {
                var f = p.MedicalFrame(b, s);
                var items = r.Chosen;
                if (f.Priority.Length == 0)
                    p.MedicalSupplies(b, s, f, items);
                var t = r.Policy.Evaluate(f, p.config.MedicalChoice, p.config.TacticalMistakes, medicalRoll);
                if (t.Choice != "Wait" && items.TryGetValue(t.Choice, out var chosen))
                {
                    r.Item = new(chosen.item);
                    r.Part = chosen.part;
                    var cover = b.Cover.CoverInUse;
                    r.PendingCover = cover?.BotInThisCover == true ? cover : null;
                    r.Callback = false;
                    r.Token++;
                    Decision = MedicalAction(t.Choice);
                    __result = true;
                }
                p.RecordMedical(s, false);
            }
            finally
            {
                p.doorClock.Stop();
                p.doorBudget.Charge(p.doorClock.Elapsed.TotalMilliseconds);
                r.Items.Clear();
                r.Chosen.Clear();
                r.Best.Clear();
            }
            return false;
        }
        catch (Exception ex)
        {
            if (s != null)
                p.MedicalError(s, ex);
            return true;
        }
    }

    private static bool VitalInjury(BotComponent b) =>
        b.Player.HealthController.GetBodyPartHealth(EBodyPart.Head, false).Normalized <= .25
        || b.Player.HealthController.GetBodyPartHealth(EBodyPart.Chest, false).Normalized <= .25;

    private static double MedicalHealth(BotComponent b) => b.Memory.Health.HealthStatus switch
    {
        ETagStatus.Injured => .7,
        ETagStatus.BadlyInjured => .35,
        ETagStatus.Dying => .1,
        _ => 1,
    };

    private MedicalFrame MedicalFrame(BotComponent b, BotState s, CoverPoint? retainedCover = null)
    {
        var health = b.Player.HealthController;
        var f = new MedicalFrame
        {
            Now = Time.time,
            Health = MedicalHealth(b),
            Vital = VitalInjury(b),
            HasKnownEnemy = b.EnemyController.KnownEnemies.Count > 0,
            Personality = b.Info.Personality.ToString(),
            SinceHit = Math.Max(0, b.Medical.TimeSinceShot),
            HeavyBleed = health.FindActiveEffect<IHeavyBleeding>() != null,
            LightBleed = health.FindActiveEffect<ILightBleeding>() != null,
            Priority = MedicalPriority(b, s),
            Moving = b.Player.Velocity.magnitude > .35f || b.Player.IsSprintEnabled,
        };
        if (config!.Aggression.TryGetValue(f.Personality, out var aggression))
            f.Aggression = aggression;
        bool postCover = PostReachedCover(b, s);
        f.ReachedCover = b.Cover.CoverInUse?.BotInThisCover == true || postCover || retainedCover != null;
        f.ProtectiveCover = NativeCoverProtects(b) || postCover
            || retainedCover != null && !FoliageCoverCollider(retainedCover.Collider);
        f.RunningToCover =
            !f.ReachedCover
            && b.Player.Velocity.magnitude > .5f
            && b.Decision.CurrentCombatDecision
                is ECombatDecision.SeekCover
                    or ECombatDecision.Retreat
                    or ECombatDecision.RunAway;
        f.LegsHold = !b.Player.MovementContext.CanSprint;
        Vector3? nearest = null,
            fresh = null;
        double freshDistance = double.MaxValue,
            freshAge = 999;
        foreach (var e in b.EnemyController.KnownEnemies)
        {
            if (
                e?.KnownPlaces.LastKnownPosition is not Vector3 pos
                || e.TimeSinceLastKnownUpdated > 120
            )
                continue;
            double age = e.TimeSinceLastKnownUpdated;
            double distance = Math.Min(e.Path.PathLength, Vector3.Distance(b.Position, pos) * 1.3);
            if (!f.Footsteps && e.Hearing != null
                && contactSounds.TryGetValue(e.Hearing, out var sound)
                && sound.IsNearbyStep(Time.time, b.Position,
                    config.MedicalChoice.FootstepAge, config.MedicalChoice.FootstepDistance))
            {
                f.Footsteps = true;
                f.FootstepContact = e.EnemyProfileId;
            }
            f.Contacts++;
            f.Visible |= e.IsVisible || e.InLineOfSight;
            if (distance < f.Nearest)
            {
                f.Nearest = distance;
                f.Quiet = age;
                f.Contact = e.EnemyProfileId;
                nearest = pos;
            }
            if (age < 30 && distance < 40 && distance < freshDistance)
            {
                freshDistance = distance;
                freshAge = age;
                fresh = pos;
            }
        }
        if (f.Quiet >= 30 && fresh.HasValue)
        {
            nearest = fresh;
            f.Nearest = freshDistance;
            f.Quiet = freshAge;
        }
        if (nearest is Vector3 point)
        {
            f.X = point.x;
            f.Y = point.y;
            f.Z = point.z;
            f.InHisView =
                f.Quiet < 30
                && !Physics.Linecast(
                    point + Vector3.up * 1.5f,
                    b.Position + Vector3.up * 1.3f,
                    LayersMaskController.HighPolyWithTerrainMask
                );
            var cover = b.Cover.CoverInUse;
            f.CoverTowardHim =
                !f.ReachedCover
                && cover != null
                && f.Quiet < 30
                && Vector3.Distance(cover.Position, point)
                    < Vector3.Distance(b.Position, point) - 1.5f;
        }
        if (!MedicalChoice.Finite(f.Health) || !MedicalChoice.Finite(f.SinceHit))
            f.Priority = "medical-invalid-state";
        return f;
    }

    private static bool MedicalUsable(BotComponent b, Meds item, EBodyPart part)
    {
        double resource = item.MedKitComponent?.HpResource ?? 1;
        return resource > 0
            && MedicalChoice.Finite(resource)
            && LoadoutAdapter.RootSlot(item, b.Player.Inventory.Equipment) != null
            && b.Player.HealthController.CanApplyItem(item, part);
    }

    private static bool Treats(Meds item, EDamageEffectType effect) =>
        item.HealthEffectsComponent.DamageEffects.TryGetValue(effect, out var spec)
        && (item.MedKitComponent == null || item.MedKitComponent.HpResource >= spec.Cost);

    // Match treatment to the limb, not the bot's overall health. CanApplyItem also
    // accepts incidental HP loss or other item effects that did not prompt first aid.
    private static bool CanRestoreHp(Meds item) => item.MedKitComponent?.HpResourceRate > 0;

    // EFT spends the kit on HP during the animation, then pays the bleed cost at the end.
    // Prefer a kit that can do both. The only available kit can still be used.
    private static bool CoversBleedAfterHp(Meds item, EDamageEffectType effect, double missingHp)
    {
        var kit = item.MedKitComponent;
        return kit == null || kit.HpResource - Math.Min(missingHp, Math.Max(0, kit.HpResourceRate))
            >= item.HealthEffectsComponent.DamageEffects[effect].Cost;
    }

    private static bool NeedsHp(double fraction, EBodyPart part, double threshold) =>
        fraction < 1 && (fraction < threshold
            || (part == EBodyPart.Head || part == EBodyPart.Chest) && fraction <= .25);

    private static bool FirstAidStillUseful(BotComponent b, Meds item, EBodyPart part)
    {
        var health = b.Player.HealthController;
        if (CanRestoreHp(item) && !health.IsBodyPartDestroyed(part)
            && NeedsHp(health.GetBodyPartHealth(part, false).Normalized, part,
                b.BotOwner.Settings.FileSettings.Mind.PART_PERCENT_TO_HEAL))
            return true;
        return Treats(item, EDamageEffectType.HeavyBleeding) && health.FindActiveEffect<IHeavyBleeding>(part) != null
            || Treats(item, EDamageEffectType.LightBleeding) && health.FindActiveEffect<ILightBleeding>(part) != null
            || Treats(item, EDamageEffectType.Fracture) && health.FindActiveEffect<IFracture>(part) != null;
    }

    // EFT calls this after a complete application, immediately before another
    // GoNextBodyPart or the normal Finish (including its callbacks).
    private static void CheckFirstAidRepeat(Player.MedsController.MedsInHandsOperation __instance, ref bool __result)
    {
        if (!__result || __instance._bodyPartQueue.Count != 1) return;
        var controller = __instance._controller;
        var player = controller._player;
        var p = Instance;
        if (p == null || player == null || !player.IsAI || player.HandsController != controller
            || controller.Item is not Meds item || item is Stimulator
            || !SAINEnableClass.GetSAIN(player.ProfileId, out var bot) || bot == null || !p.MedicalActorScope(bot)
            || bot.BotOwner.Medecine.FirstAid.Using != true)
            return;
        var part = __instance._bodyPartQueue.Peek();
        if (part == EBodyPart.Common || FirstAidStillUseful(bot, item, part)) return;
        __result = false;
        if (p.states.TryGetValue(bot, out var state) && state.Medical.Policy.Active
            && state.Medical.Policy.Trace is { Choice: "FirstAid" } trace && state.Medical.Part == part
            && state.Medical.Item?.TryGetTarget(out var selected) == true && ReferenceEquals(selected, item))
            trace.UnneededRepeatStopped = true;
    }

    // EFT's bleeding readiness checks the template, not the kit's remaining
    // charge. Its subsequent TryApply bypasses CanApplyItem when IsBleeding.
    private static IEnumerable<CodeInstruction> RouteNativeFirstAidCheck(IEnumerable<CodeInstruction> instructions)
    {
        var original = AccessTools.Method(typeof(BotFirstAid), nameof(BotFirstAid.ShallStartUse));
        var replacement = AccessTools.Method(typeof(Plugin), nameof(NativeFirstAidReady));
        int matches = 0;
        foreach (var i in instructions)
        {
            if (i.Calls(original))
            {
                matches++;
                yield return new CodeInstruction(i) { opcode = OpCodes.Call, operand = replacement };
            }
            else yield return i;
        }
        if (matches != 1) throw new InvalidOperationException("H01 expected one SAIN first-aid readiness check");
    }

    private static bool NativeFirstAidReady(BotFirstAid first)
    {
        if (!first.ShallStartUse()) return false;
        if (!first.IsBleeding || first._bodyPartToHeal is not EBodyPart part || first.CurUsingMeds is not Meds item)
            return true;
        var p = Instance;
        if (p == null || !SAINEnableClass.GetSAIN(first._owner.ProfileId, out var bot)
            || bot == null || !p.MedicalActorScope(bot))
            return true;
        try { return p.CheckNativeBleedKit(bot, first, item, part); }
        catch (Exception ex)
        {
            if (p.states.TryGetValue(bot, out var state)) p.MedicalError(state, ex);
            return true;
        }
    }

    private bool CheckNativeBleedKit(BotComponent bot, BotFirstAid first, Meds item, EBodyPart part)
    {
        var health = bot.Player.HealthController;
        bool heavy = health.FindActiveEffect<IHeavyBleeding>(part) != null;
        bool light = health.FindActiveEffect<ILightBleeding>(part) != null;
        var effect = heavy ? EDamageEffectType.HeavyBleeding : EDamageEffectType.LightBleeding;
        if ((heavy || light) && Treats(item, effect) && MedicalUsable(bot, item, part))
        {
            var hp = health.GetBodyPartHealth(part, false);
            if (CoversBleedAfterHp(item, effect, health.IsBodyPartDestroyed(part) ? 0 : hp.Maximum - hp.Current))
                return true;
        }
        // A different kit, another wounded limb, or a fracture may still need first aid.
        if (!states.TryGetValue(bot, out var s))
        {
            if (states.Count >= 512) return true;
            states.Add(bot, s = new BotState(bot, config!, session));
        }
        if (s.Medical.Fault) return true;
        var r = s.Medical;
        try
        {
            MedicalSupplies(bot, s, new MedicalFrame(), r.Chosen, firstAidOnly: true);
            if (!r.Chosen.TryGetValue("FirstAid", out var choice)) return false;
            first.CurUsingMeds = choice.item;
            first._bodyPartToHeal = choice.part;
            return true;
        }
        finally
        {
            r.Items.Clear();
            r.Chosen.Clear();
            r.Best.Clear();
        }
    }

    private static bool UsefulStim(Meds item, bool bleeding)
    {
        double regen = 0;
        bool stops = false;
        foreach (var buff in item.HealthEffectsComponent.BuffSettings)
        {
            if (buff.Chance < .5 || buff.Duration <= 0)
                continue;
            if (buff.BuffType == EStimulatorBuffType.HealthRate)
                regen += buff.Value * buff.Duration;
            if (buff.BuffType == EStimulatorBuffType.RemoveAllBloodLosses && buff.Delay <= 5)
                stops = true;
        }
        return regen > 0 || bleeding && stops;
    }

    private void MedicalSupplies(
        BotComponent b,
        BotState s,
        MedicalFrame f,
        Dictionary<string, (Meds item, EBodyPart part)> chosen,
        bool firstAidOnly = false
    )
    {
        var med = b.BotOwner.Medecine;
        var r = s.Medical;
        b.Player.InventoryController.GetAcceptableItemsNonAlloc<Meds>(
            LoadoutAdapter.Carried,
            r.Items
        );
        var best = r.Best;
        best.Clear();
        chosen.Clear();
        f.Meds = r.Items.Count;
        bool bestBleedFunded = false;
        bool? surgeryAllowed = null;
        int? fracturedParts = null;
        // All candidates in this synchronous evaluation use the same body state.
        // Read it once, without caching health between decisions or changing ranks.
        for (int i = 0; r.Items.Count > 0 && i < medicalParts.Length; i++)
        {
            var part = medicalParts[i];
            var health = b.Player.HealthController;
            var hp = health.GetBodyPartHealth(part, false);
            r.Parts[i] = (
                hp.Normalized, hp.Maximum - hp.Current,
                health.FindActiveEffect<IHeavyBleeding>(part) != null,
                health.FindActiveEffect<ILightBleeding>(part) != null,
                health.IsBodyPartDestroyed(part)
            );
        }
        foreach (var item in r.Items)
        {
            var slot = LoadoutAdapter.RootSlot(item, b.Player.Inventory.Equipment);
            if (slot == null || firstAidOnly && item is Stimulator)
                continue;
            bool splints = item is not Stimulator && Treats(item, EDamageEffectType.Fracture);
            if (splints && !fracturedParts.HasValue)
            {
                int mask = 0;
                foreach (var injury in b.Player.HealthController.FindActiveEffects<IFracture>())
                {
                    int index = Array.IndexOf(medicalParts, injury.BodyPart);
                    if (index >= 0) mask |= 1 << index;
                }
                fracturedParts = mask;
            }
            bool healsHp = CanRestoreHp(item);
            for (int i = 0; i < medicalParts.Length; i++)
            {
                var part = medicalParts[i];
                var body = r.Parts[i];
                bool heavy = body.heavy,
                    light = body.light,
                    destroyed = body.destroyed;
                string action = "",
                    need = "";
                int rank = 0;
                if (item is Stimulator)
                {
                    if (
                        part != EBodyPart.Chest
                        || !med.Stimulators.CanUseNow()
                        || Time.time - med.Stimulators.LastEndUseTime < 3
                        || !UsefulStim(item, f.HeavyBleed || f.LightBleed)
                    )
                        continue;
                    if (
                        b.BotOwner.Settings.FileSettings.Mind.MEDS_ONLY_SAFE_CONTAINER
                        && slot != EquipmentSlot.SecuredContainer
                    )
                        continue;
                    action = "Stims";
                    need = f.Vital ? "vital" : "low-health";
                    rank = 1;
                }
                else
                {
                    // Some kits support both surgery and bleeding treatment.
                    if (!firstAidOnly && destroyed && part != EBodyPart.Head && part != EBodyPart.Chest
                        && Treats(item, EDamageEffectType.DestroyedPart)
                        && Time.time >= med.SurgicalKit._nextPosibleUseTime
                        && (!b.BotOwner.Settings.FileSettings.Mind.SURGE_KIT_ONLY_SAFE_CONTAINER
                            || slot == EquipmentSlot.SecuredContainer)
                        && (surgeryAllowed ??= SourceSurgeryAllowed(b, s)))
                        Consider(item, part, "Surgery", "destroyed-limb", 1);

                    bool fracture = splints && (fracturedParts.GetValueOrDefault() & (1 << i)) != 0;
                    if (destroyed && !heavy && !light && !fracture)
                        continue;
                    if (
                        !med.FirstAid.CanUseByTime()
                        || b.BotOwner.Settings.FileSettings.Mind.MEDS_ONLY_SAFE_CONTAINER
                            && slot != EquipmentSlot.SecuredContainer
                    )
                        continue;
                    if (heavy && Treats(item, EDamageEffectType.HeavyBleeding))
                    {
                        need = "heavy-bleed";
                        rank = 6;
                    }
                    else if (
                        healsHp && !destroyed && (part == EBodyPart.Head || part == EBodyPart.Chest)
                        && body.health <= .25
                    )
                    {
                        need = "vital";
                        rank = 5;
                    }
                    else if (light && Treats(item, EDamageEffectType.LightBleeding))
                    {
                        need = "light-bleed";
                        rank = 4;
                    }
                    else if (fracture)
                    {
                        need = "fracture";
                        rank = 3;
                    }
                    // EFT can stop bleeding on a blacked limb, but only surgery can restore it.
                    else if (
                        healsHp && !destroyed && NeedsHp(body.health, part, b.BotOwner.Settings.FileSettings.Mind.PART_PERCENT_TO_HEAL)
                    )
                    {
                        need = "injury";
                        rank = 2;
                    }
                    else
                        continue;
                    action = "FirstAid";
                }
                Consider(item, part, action, need, rank, destroyed ? 0 : body.missingHp);
            }
        }
        if (surgeryAllowed.HasValue)
            f.SurgeryCheck = r.SourceSurgery.LastCheck;
        foreach (var action in medicalActions)
            f.Options.Add(
                best.TryGetValue(action, out var o) ? o : new MedicalOption { Action = action }
            );

        void Consider(Meds item, EBodyPart part, string action, string need, int rank, double missingHp = 0)
        {
            double resource = item.MedKitComponent?.HpResource ?? 1;
            if (
                !(
                    resource > 0
                    && MedicalChoice.Finite(resource)
                    && b.Player.HealthController.CanApplyItem(item, part)
                )
            )
                return;
            double duration = item.HealthEffectsComponent.UseTimeFor(part);
            bool funded = need == "heavy-bleed" ? CoversBleedAfterHp(item, EDamageEffectType.HeavyBleeding, missingHp)
                : need == "light-bleed" && CoversBleedAfterHp(item, EDamageEffectType.LightBleeding, missingHp);
            if (
                !best.TryGetValue(action, out var old)
                || rank > old.Score
                || rank == old.Score && (action == "FirstAid" && funded != bestBleedFunded
                    ? funded : duration < old.Duration)
            )
            {
                if (action == "FirstAid") bestBleedFunded = funded;
                best[action] = new MedicalOption
                {
                    Action = action,
                    Item = item.Id.ToString(),
                    Part = part.ToString(),
                    Need = need,
                    Usable = true,
                    Duration = duration,
                    Resource = item.MedKitComponent?.HpResource ?? 0,
                    Score = rank,
                };
                chosen[action] = (item, part);
            }
        }
    }

    private static bool ContinueMedical(
        SelfActionDecisionClass __instance,
        ref ESelfActionType Decision,
        ref bool __result
    )
    {
        var p = Instance;
        var b = __instance.Bot;
        if (p == null || !p.MedicalScope(b))
            return true;
        if (!p.states.TryGetValue(b, out var s))
        {
            if (b.BotOwner.Medecine.SurgicalKit.Using != true)
                return true;
            s = new BotState(b, p.config!, p.session);
            p.states.Add(b, s);
        }
        if (s.Medical.Fault)
            return true;
        try
        {
            p.AdoptExternalSurgery(b, s);
            bool external = s.Medical.ExternalSurgery;
            p.SampleMedical(b, s);
            var r = s.Medical;
            if (external)
            {
                __result = r.ExternalSurgery && r.Interruption.Active && !r.Interruption.Cancelling;
                Decision = __result ? ESelfActionType.Surgery : ESelfActionType.None;
                return false;
            }
            if (r.Interruption.Cancelling)
            {
                Decision = ESelfActionType.None;
                __result = false;
                return false;
            }
            if (r.Policy.Active)
            {
                Decision = MedicalAction(r.Policy.Trace!.Choice);
                __result = true;
                return false;
            }
            if (
                r.Policy.Trace?.State == "ended"
                && b.Decision.CurrentSelfDecision == MedicalAction(r.Policy.Trace.Choice)
            )
            {
                Decision = ESelfActionType.None;
                __result = false;
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            p.MedicalError(s, ex);
            return true;
        }
    }

    private static bool ExecuteMedical(
        SAINSelfActionClass __instance,
        MethodBase __originalMethod,
        ref bool __result
    )
    {
        var p = Instance;
        var b = __instance.Bot;
        if (
            p == null
            || !p.MedicalScope(b)
            || !p.states.TryGetValue(b, out var s)
            || s.Medical.Fault
        )
            return true;
        var action =
            __originalMethod.Name == "DoFirstAid" ? "FirstAid"
            : __originalMethod.Name == "DoStims" ? "Stims"
            : "Surgery";
        if (s.Medical.Policy.Trace?.Choice != action)
            return true;
        __result = false;
        try
        {
            p.StartMedical(b, s);
            __result = s.Medical.Policy.Trace?.State is "requested" or "started";
            return false;
        }
        catch (Exception ex)
        {
            p.MedicalError(s, ex);
            return false;
        }
    }

    private static bool ExecuteSurgery(object __instance)
    {
        var p = Instance;
        var b = (BotComponent)surgeryBot.GetValue(__instance)!;
        if (
            p != null
            && p.MedicalScope(b)
            && p.states.TryGetValue(b, out var external)
            && external.Medical.ExternalSurgery
        )
        {
            p.SampleExternalSurgery(b, external);
            if (external.Medical.Interruption.Active && !external.Medical.Interruption.Cancelling)
                b.Mover.Stop();
            return false; // The native/BHF operation already owns the hands. Never start another kit.
        }
        if (
            p == null
            || !p.MedicalScope(b)
            || !p.states.TryGetValue(b, out var s)
            || s.Medical.Policy.Trace?.Choice != "Surgery"
        )
            return true;
        // No native instant full-health / restore-all-parts path, only real kit operations.
        s.Medical.SurgeryOwned = true;
        try
        {
            if (s.Medical.Policy.Active && !s.Medical.Interruption.Cancelling)
            {
                b.Mover.Stop();
                if (Time.time - s.Medical.Policy.SelectedAt >= 1)
                    p.StartMedical(b, s);
            }
            return false;
        }
        catch (Exception ex)
        {
            p.MedicalError(s, ex);
            return false;
        }
    }

    // SeekCoverAction.Stop releases CoverInUse as SAIN switches to surgery.
    // Only bridge that handoff for this selection. Ask SAIN about the actual
    // distance rather than using BotInThisCover, which requires point.IsCurrent.
    private static CoverPoint? RetainedMedicalCover(BotComponent bot, CoverPoint? point)
    {
        if (point == null || bot.Cover.CoverInUse != null || bot.Cover.CoverPoint_MovingTo != null
            || point.Collider == null || point.CoverData.IsBad || point.Spotted)
            return null;
        return point.GetStraightDistanceStatus(point.GetDistance(bot.Position)) == CoverStatus.InCover
            ? point : null;
    }

    private void StartMedical(BotComponent b, BotState s)
    {
        var r = s.Medical;
        var t = r.Policy.Trace;
        if (t?.State != "selected")
            return;
        if (
            r.Item == null
            || !r.Item.TryGetTarget(out var item)
            || item.Id.ToString() != t.Item
            || !MedicalUsable(b, item, r.Part)
            || t.Need == "fracture" && !Treats(item, EDamageEffectType.Fracture)
            || t.Need == "heavy-bleed" && !Treats(item, EDamageEffectType.HeavyBleeding)
            || t.Need == "light-bleed" && !Treats(item, EDamageEffectType.LightBleeding)
        )
        {
            EndMedical(s, "medical-item-no-longer-usable");
            return;
        }
        if (t.Choice == "Surgery" && PostSurgeryTooSoon(b, s))
        {
            EndMedical(s, "medical-post-combat-quiet-time");
            return;
        }

        var health = b.Player.HealthController;
        bool stillNeeded =
            t.Need == "heavy-bleed" ? health.FindActiveEffect<IHeavyBleeding>(r.Part) != null
            : t.Need == "light-bleed" ? health.FindActiveEffect<ILightBleeding>(r.Part) != null
            : t.Need == "fracture" ? health.FindActiveEffect<IFracture>(r.Part) != null
            : t.Choice == "Surgery" ? health.IsBodyPartDestroyed(r.Part)
            : t.Choice == "Stims"
                ? UsefulStim(
                    item,
                    health.FindActiveEffect<IHeavyBleeding>() != null
                        || health.FindActiveEffect<ILightBleeding>() != null
                )
            : CanRestoreHp(item) && !health.IsBodyPartDestroyed(r.Part)
                && NeedsHp(health.GetBodyPartHealth(r.Part, false).Normalized, r.Part,
                    b.BotOwner.Settings.FileSettings.Mind.PART_PERCENT_TO_HEAL);
        if (!stillNeeded)
        {
            EndMedical(s, "medical-need-resolved");
            return;
        }
        string priority = MedicalPriority(b, s);
        if (priority.Length > 0 || r.ExternalSurgery)
        {
            EndMedical(s, priority.Length > 0 ? priority : "medical-external-surgery");
            return;
        }
        if (!t.Urgent && MedicalChoice.IsUrgent(health.FindActiveEffect<IHeavyBleeding>() != null,
            VitalInjury(b), MedicalHealth(b)))
        {
            EndMedical(s, "medical-new-urgent-need");
            r.Next = Time.time;
            return;
        }
        var retainedCover = RetainedMedicalCover(b, r.PendingCover);
        t.StartCover = b.Cover.CoverInUse?.BotInThisCover == true ? "current"
            : retainedCover != null ? "retained" : r.PendingCover != null ? "lost" : "none";
        if (t.Choice == "Surgery")
        {
            bool allowed = SourceSurgeryAllowed(b, s, retainedCover != null);
            t.SurgeryAtStart = r.SourceSurgery.LastCheck;
            if (!allowed)
            {
                EndMedical(s, "medical-surgery-no-longer-allowed");
                return;
            }
        }
        // Outside the ordinary combat verdict, re-score against current supplies and danger.
        if (t.Urgent || !t.HasKnownEnemy)
        {
            var frame = MedicalFrame(b, s, retainedCover);
            r.Items.Clear();
            b.Player.InventoryController.GetAcceptableItemsNonAlloc<Meds>(LoadoutAdapter.Carried, r.Items);
            frame.Meds = r.Items.Count;
            r.Items.Clear();
            frame.Options.Add(new MedicalOption { Action = t.Choice, Need = t.Need, Duration = t.Duration, Usable = true });
            var check = new MedicalChoice().Evaluate(frame, config!.MedicalChoice);
            foreach (var option in check.Alternatives)
                if (option.Action == "Wait")
                    t.StartWaitScore = option.Score;
                else
                    t.StartTreatmentScore = option.Score;
            if (check.Choice != t.Choice)
            {
                EndMedical(s, "medical-start-no-longer-safe");
                return;
            }
        }
        var med = b.BotOwner.Medecine;
        if (
            t.Choice == "FirstAid" && !med.FirstAid.CanUseByTime()
            || t.Choice == "Surgery" && Time.time < med.SurgicalKit._nextPosibleUseTime
            || t.Choice == "Stims" && !med.Stimulators.CanUseNow()
        )
        {
            EndMedical(s, "medical-native-cooldown");
            return;
        }
        r.BeforeHealth = b.Player.HealthController.GetBodyPartHealth(r.Part, false).Current;
        t.TargetHpBefore = r.BeforeHealth;
        r.BeforeDestroyed = b.Player.HealthController.IsBodyPartDestroyed(r.Part);
        t.TargetDestroyedAtStart = r.BeforeDestroyed;
        r.BeforeResource = item.MedKitComponent?.HpResource ?? 0;
        r.PendingCover = null;
        r.Policy.Request(Time.time);
        RecordMedical(s, true);
        var weak = new WeakReference<MedicalRuntime>(r);
        int token = r.Token;
        Action done = () =>
        {
            if (weak.TryGetTarget(out var live) && live.Token == token)
                live.Callback = true;
        };
        if (t.Choice == "FirstAid")
        {
            med.FirstAid.CurUsingMeds = item;
            med.FirstAid._bodyPartToHeal = r.Part;
            med.FirstAid.TryApplyToCurrentPart(callback: done);
        }
        else if (t.Choice == "Surgery")
        {
            r.SurgeryOwned = true;
            if (config!.SurgeryInterruption.Enabled)
                r.Interruption.Begin(Time.time, t.Item, t.Part);
            med.SurgicalKit.CurUsingMeds = item;
            med.SurgicalKit._bodyPartToHeal = r.Part;
            med.SurgicalKit.ApplyToCurrentPart(done);
        }
        else
        {
            med.Stimulators._stimulator = (Stimulator)item;
            med.Stimulators.TryApply(callback: success =>
            {
                if (success)
                    done();
            });
        }
        SampleMedical(b, s, true);
    }

    private void SampleMedical(BotComponent b, BotState s, bool force = false)
    {
        var r = s.Medical;
        if (!MedicalScope(b))
        {
            EndSurgeryInterruption(s, "surgery-out-of-scope");
            EndMedical(s, "medical-out-of-scope");
            return;
        }
        if (r.ExternalSurgery)
        {
            SampleExternalSurgery(b, s);
            return;
        }
        SampleSurgeryInterruption(b, s, force);
        if (!r.Policy.Active)
            return;
        if (!force && Time.time < r.SampleAt)
            return;
        r.SampleAt = Time.time + .1f;
        var t = r.Policy.Trace!;
        if (r.Item == null || !r.Item.TryGetTarget(out var item))
        {
            EndMedical(s, "medical-item-lost");
            return;
        }
        bool hands =
            b.Player.HandsController is IMedsController
            && b.Player.HandsController.Item?.Id.ToString() == t.Item;
        if (t.State == "selected")
        {
            if (Time.time - r.Policy.SelectedAt > 5)
                EndMedical(s, "medical-selection-not-executed");
            return;
        }
        if (t.State == "requested" && hands)
        {
            r.Policy.ObserveStart(Time.time);
            RecordMedical(s, true);
        }
        bool usingMed =
            t.Choice == "FirstAid" ? b.BotOwner.Medecine.FirstAid.Using
            : t.Choice == "Surgery" ? b.BotOwner.Medecine.SurgicalKit.Using
            : b.BotOwner.Medecine.Stimulators.Using;
        if ((r.Callback || !usingMed) && !hands)
        {
            var health = b.Player.HealthController;
            t.TargetBleedCleared = t.Need switch
            {
                "heavy-bleed" => health.FindActiveEffect<IHeavyBleeding>(r.Part) == null,
                "light-bleed" => health.FindActiveEffect<ILightBleeding>(r.Part) == null,
                _ => null,
            };
            t.TargetHpAfter = health.GetBodyPartHealth(r.Part, false).Current;
            bool improved = t.TargetBleedCleared == true
                || t.TargetHpAfter > r.BeforeHealth
                || r.BeforeDestroyed && !health.IsBodyPartDestroyed(r.Part);
            var outcome =
                t.Need == "fracture" ? (health.FindActiveEffect<IFracture>(r.Part) == null ? "fracture-cleared" : "fracture-persists")
                : improved ? "health-improved"
                : item.MedKitComponent?.HpResource < r.BeforeResource ? "resource-consumed"
                : "unconfirmed";
            EndMedical(s, t.Started ? "medical-use-ended" : "medical-start-not-observed", outcome);
            return;
        }
        if (
            t.State == "requested" && Time.time - r.Policy.RequestedAt > 5
            || t.Started && Time.time - r.Policy.StartedAt > Math.Max(30, t.Duration + 20)
        )
        {
            EndMedical(s, "medical-native-operation-stalled");
            Logger.LogWarning(
                "H01: medical observation expired for "
                    + s.ProfileId
                    + "; native recovery retains control."
            );
            return;
        }
        if (t.Started)
        {
            t.Applied = hands;
            t.ValidFor = hands ? 1 : 0;
            RecordMedical(s, false);
        }
    }

    private void EndMedical(BotState s, string reason, string outcome = "unconfirmed")
    {
        var r = s.Medical;
        if (
            reason
            is "medical-raid-ended"
                or "medical-out-of-scope"
                or "medical-adapter-error"
                or "medical-native-operation-stalled"
                or "medical-item-lost"
        )
            EndSurgeryInterruption(s, reason);
        if (!r.Policy.Active)
            return;
        r.Policy.End(Time.time, reason, config?.MedicalChoice ?? new(), outcome);
        RecordMedical(s, true);
        r.Token++;
        r.PendingCover = null;
        r.Item = null;
        r.Items.Clear();
    }

    private void MedicalError(BotState s, Exception ex)
    {
        if (s.Medical.Fault)
            return;
        s.Medical.Fault = true;
        EndMedical(s, "medical-adapter-error");
        Logger.LogWarning("H01 yielded: " + ex.GetBaseException().Message);
    }

    private void RecordMedical(BotState s, bool force)
    {
        var r = s.Medical;
        var t = r.Policy.Trace;
        if (t == null)
            return;
        if (RecordingGestures)
        {
            ReplayActivity(s, "H01", ref s.Gestures.Treatment, ReplayGestures.TreatmentInProgress(t));
            if (s.Gestures.Observe(t) is string result) PublishGesture(s, "H01", result);
        }
        string key = t.State + ":" + t.Choice + ":" + t.Reason + ":" + t.Item + ":" + t.MistakeState;
        if (!force && key == r.Key && Time.time < r.LogAt)
            return;
        r.Key = key;
        r.LogAt = Time.time + (t.Applied ? .5f : 4);
        if (!Comet.Core.ReplayCapture.Detailed)
            return;
        var json = Diagnostics.Serialize(
            new
            {
                schema = 1,
                session,
                sequence = ++sequence,
                feature = "H01",
                stage = "evaluated",
                decision = "MedicalChoice",
                reason = t.Reason,
                realtime = Time.realtimeSinceStartup,
                utc = DateTime.UtcNow.ToString("O"),
                configRevision = config?.Revision ?? 0,
                profileId = s.ProfileId,
                name = s.Name,
                botInstance = s.Id,
                medicalChoice = t,
                medicalChoiceConfig = config?.MedicalChoice,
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
