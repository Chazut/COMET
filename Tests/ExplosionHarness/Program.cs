using Comet.Client;
using EFT;
using SAIN.Components;
using SAIN.Preset;
using SAIN.SAINComponent.Classes.EnemyClasses;
using UnityEngine;

int n = 0;
void C(bool ok, string why)
{
    n++;
    if (!ok)
        throw new Exception(why);
}
(Plugin, BotComponent, Player) Setup()
{
    BotTypeDefinitions.BotTypes.Clear();
    return (new(), new(), new());
}
var (p, b, enemy) = Setup();
C(p.Blast(b, enemy, new(24.99f, 0, 0)) != null, "unknown owner registered inside 25m");
C(p.ContextClear, "call context restored");
(p, b, enemy) = Setup();
C(p.Blast(b, enemy, new(25, 0, 0)) == null, "source strict radius");
b.EnemyController.Enemies[enemy.ProfileId] = new();
C(p.Blast(b, enemy, new(100, 0, 0)) != null, "known contact outside radius remains native");
(p, b, enemy) = Setup();
b.EnemyController.RequireGroup = true;
C(
    p.Blast(b, enemy, new()) != null && b.BotOwner.BotsGroup.Enemies.ContainsKey(enemy),
    "hostile group fallback"
);
(p, b, enemy) = Setup();
b.Squad.Members[enemy.ProfileId] = 1;
C(p.Blast(b, enemy, new()) == null, "squad owner not registered");
foreach (
    string scope in new[]
    {
        "replica",
        "ghost",
        "disabled",
        "inactive",
        "dead",
        "ending",
        "unsupported",
    }
)
{
    (p, b, enemy) = Setup();
    if (scope == "replica")
        p.Authority = false;
    if (scope == "ghost")
        p.ghosts.Add(b.ProfileId);
    if (scope == "disabled")
        p.config!.Enabled = false;
    if (scope == "inactive")
        b.BotActive = false;
    if (scope == "dead")
        b.IsDead = true;
    if (scope == "ending")
        b.GameEnding = true;
    if (scope == "unsupported")
        b.Supported = false;
    C(p.Blast(b, enemy, new()) == null, "explosion scope " + scope);
}
(p, b, enemy) = Setup();
p.Heard(b, enemy, new(1, 0, 0), new(66, 0, 7));
C(
    p.diagnostics!.Lines.Single().Contains("zzap-owner-position-with-dispersion"),
    "actual native dispersed report logged"
);
C(p.ContextClear, "observer context cleaned");
foreach (int role in new[] { 1, 2, 3 })
{
    (p, b, enemy) = Setup();
    b.Info.Profile.WildSpawnType = role;
    BotTypeDefinitions.BotTypes[role] = new();
    p.Hit(b, enemy);
    C(b.EnemyController.Enemies.Count == 0 && b.Memory.UnderFire == 0, "ordinary role no reveal");
}
foreach (bool brainList in new[] { false, true })
{
    (p, b, enemy) = Setup();
    b.Supported = false;
    b.Info.Profile.WildSpawnType = 777;
    BotTypeDefinitions.BotTypes[777] = brainList
        ? new() { BrainsToApply = new() { "Custom" } }
        : new() { BaseBrain = "Custom" };
    p.Hit(b, enemy);
    var contact = b.EnemyController.Enemies[enemy.ProfileId];
    C(
        contact.KnownPlaces.Reports.Count == 1 && b.Memory.UnderFire == 1,
        "narrow modded role exception"
    );
    var r = contact.KnownPlaces.Reports[0];
    C(
        r.position.x == 70 && r.placeType == EEnemyPlaceType.Injury && !r.shallReportToSquad,
        "source injury exact position, no squad report"
    );
    contact.EnemyKnown = true;
    enemy.Position = new(100, 0, 0);
    p.Hit(b, enemy);
    C(
        contact.KnownPlaces.Reports.Last().position.x == 100,
        "every impact updates source position, logging throttle not gameplay throttle"
    );
    C(!NativeAdapter.IsSupportedAi(b), "custom roles still excluded from other tactics");
}
foreach (
    string scope in new[]
    {
        "replica",
        "ghost",
        "disabled",
        "inactive",
        "dead",
        "ending",
        "ally",
        "dead-shooter",
        "not-hostile",
    }
)
{
    (p, b, enemy) = Setup();
    BotTypeDefinitions.BotTypes[1] = new() { BaseBrain = "Custom" };
    if (scope == "replica")
        p.Authority = false;
    if (scope == "ghost")
        p.ghosts.Add(b.ProfileId);
    if (scope == "disabled")
        p.config!.Enabled = false;
    if (scope == "inactive")
        b.BotActive = false;
    if (scope == "dead")
        b.IsDead = true;
    if (scope == "ending")
        b.GameEnding = true;
    if (scope == "ally")
        b.BotOwner.BotsGroup.Ally = true;
    if (scope == "dead-shooter")
        enemy.HealthController.IsAlive = false;
    if (scope == "not-hostile")
        b.BotOwner.BotsGroup.Hostile = false;
    p.Hit(b, enemy);
    C(b.EnemyController.Enemies.Count == 0, "injury scope " + scope);
}
(p, b, enemy) = Setup();
BotTypeDefinitions.BotTypes[1] = new() { BaseBrain = "Custom" };
b.EnemyController.RequireGroup = true;
p.Hit(b, enemy);
C(b.Memory.UnderFire == 1, "injury group fallback");
p.End();
C(p.ContextClear, "raid cleanup");
var original = HarmonyLib.AccessTools.Method(
    typeof(SAINEnemyController),
    "GetEnemy",
    new[] { typeof(string), typeof(bool) }
);
C(
    Plugin
        .Rewrite(
            new[]
            {
                new HarmonyLib.CodeInstruction(System.Reflection.Emit.OpCodes.Callvirt, original),
            }
        )
        .Single()
        .opcode == System.Reflection.Emit.OpCodes.Call,
    "production native call rewrite"
);
try
{
    Plugin.Rewrite(Array.Empty<HarmonyLib.CodeInstruction>()).ToList();
    throw new Exception("missing hook accepted");
}
catch (InvalidOperationException)
{
    n++;
}
int before = n;
(p, b, enemy) = Setup();
b.Player.Profile.Info.Settings.Role = WildSpawnType.pmcBEAR;
enemy.Position = new(80, 0, 0);
p.Hit(b, enemy);
var hostile = b.EnemyController.Enemies[enemy.ProfileId];
var bearing = hostile.KnownPlaces.Reports.Single();
C(Math.Abs(bearing.position.x - 30) < .001 && Math.Abs(bearing.position.z) < .001
    && !bearing.shallReportToSquad && b.Memory.UnderFire == 0, "only a rough personal bearing on first hit");
C(!p.DecideCover(b, hostile), "no usable cover leaves the normal decision intact");
b.Cover.CoverPoints.Add(new() { Spotted = true });
C(!p.DecideCover(b, hostile), "exposed cover rejected");
b.Cover.CoverPoints[0].Spotted = false;
b.Cover.CoverPoints[0].CoverData.IsBad = true;
C(!p.DecideCover(b, hostile), "invalid cover rejected");
b.Cover.CoverPoints[0].CoverData.IsBad = false;
b.EnemyController.VisibleEnemies.Add(new() { IsVisible = true });
C(!p.DecideCover(b, hostile), "visible second enemy leaves combat available");
b.EnemyController.VisibleEnemies.Clear();
C(p.DecideCover(b, hostile) && p.Selections == 1, "distant hit and newly available cover");
p.Hit(b, enemy);
C(p.DecideCover(b, hostile) && p.Selections == 1 && hostile.KnownPlaces.Reports.Count == 1,
    "a burst extends the same reaction without repeat selection or replacing known evidence");
hostile.IsVisible = true;
C(!p.DecideCover(b, hostile), "personal sight releases cover immediately");
hostile.IsVisible = false;
C(!p.DecideCover(b, hostile), "a later occlusion cannot reactivate a consumed hit");
hostile.KnownPlaces.LastSeenPlace = new();
p.Hit(b, enemy);
C(!p.DecideCover(b, hostile), "previously spotted shooter gets ordinary combat");
hostile.KnownPlaces.LastSeenPlace = null;
hostile.ExistingContact = new(61, 0, 12);
p.Hit(b, enemy);
C(p.DecideCover(b, hostile) && hostile.KnownPlaces.Reports.Count == 1,
    "heard or shared position is retained without counting as personal sight");
var second = new Player { ProfileId = "second", Position = new(125, 0, 0) };
p.Hit(b, second);
var secondContact = b.EnemyController.Enemies[second.ProfileId];
int priorSelections = p.Selections;
C(!p.DecideCover(b, hostile) && p.DecideCover(b, secondContact) && p.Selections == priorSelections + 1,
    "the preference and selection belong to the actual shooter");
b.Cover.CoverInUse = new() { BotInThisCover = true };
C(!p.DecideCover(b, secondContact), "already protected PMC stays free to act");
b.Cover.CoverInUse = null;
C(!p.DecideCover(b, secondContact), "cover arrival consumes that impact");
p.Hit(b, second);
Time.time += 3;
p.TickImpact(b);
C(!p.states[b].Impact.IncomingFire.Pending && !p.DecideCover(b, secondContact), "expires even without a decision tick");
p.Hit(b, second);
p.EndHit(b);
C(!p.DecideCover(b, secondContact), "raid cleanup removes the pending reaction");
foreach (string why in new[] { "below-range", "disabled", "pmc-disabled", "scav", "player-scav", "human", "friendly", "squad", "replica", "ghost", "delayed", "explosion", "already-visible" })
{
    (p, b, enemy) = Setup();
    b.Player.Profile.Info.Settings.Role = why is "scav" or "player-scav" ? WildSpawnType.assault : WildSpawnType.pmcUSEC;
    if (why == "player-scav") b.Player.Profile.Info.MainProfileNickname = "Simulated player";
    b.Player.IsAI = why != "human";
    p.config!.IncomingFireCover.Enabled = why != "disabled";
    p.config.EnablePmcs = why != "pmc-disabled";
    p.Authority = why != "replica";
    if (why == "ghost") p.ghosts.Add(b.ProfileId);
    if (why == "friendly") b.BotOwner.BotsGroup.Ally = true;
    if (why == "squad") b.Squad.Members[enemy.ProfileId] = 1;
    enemy.Position = new(why == "below-range" ? 79.99f : 80f, 0, 0);
    if (why == "already-visible") b.EnemyController.CheckAddEnemy(enemy)!.IsVisible = true;
    p.Hit(b, enemy, why == "explosion" ? EDamageType.Explosion : EDamageType.Bullet, why == "delayed");
    C(!p.states.TryGetValue(b, out var state) || !state.Impact.IncomingFire.Pending, why + " never requests cover");
    C(b.EnemyController.Enemies.Values.All(e => e.KnownPlaces.Reports.Count == 0), why + " never injects a contact cue");
}
Console.WriteLine($"P07/G10/A15 production adapters: {n} checks passed, including {n-before} distant-hit checks (controlled native doubles).");
