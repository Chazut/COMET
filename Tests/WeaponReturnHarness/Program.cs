using Comet.Client;
using Comet.Core;
using EFT;
using EFT.InventoryLogic;
using System.Diagnostics;
using SAIN.Components;

int checks = 0;
void Check(bool ok, string why)
{
    checks++;
    if (!ok)
        throw new Exception(why);
}
WeaponReturnGun Gun(string id, string slot, int loaded, int reserve = 0) =>
    new()
    {
        Id = id,
        Slot = slot,
        Loaded = loaded,
        Chamber = loaded > 0 ? 1 : 0,
        Magazine = Math.Max(0, loaded - 1),
        Capacity = 31,
        Reserve = reserve,
        Resource = reserve > 0 ? "magazine" : "none",
        Usable = true,
    };
if (args.Contains("--bench"))
{
    var benchBot = new BotComponent();
    SAIN.SAINEnableClass.Bot = benchBot;
    var native = new BotWeaponSelector { _owner = benchBot.BotOwner };
    var plugin = new Plugin { Frame = new() { Main = Gun("main", "FirstPrimaryWeapon", 0) } };
    const int iterations = 1_000_000;
    foreach (var mix in new[] { 0, 10, 1 }) // main in hand always, 90% or never
    {
        int Run(int count)
        {
            int accepted = 0;
            for (int i = 0; i < count; i++)
            {
                native.EquipmentSlot = mix != 0 && i % mix == 0
                    ? EquipmentSlot.Holster : native._mainWeapon;
                if (plugin.ManualUpdate(native)) accepted++;
            }
            return accepted;
        }
        Run(100_000);
        SAIN.SAINEnableClass.Lookups = plugin.GunReads = 0;
        var watch = Stopwatch.StartNew();
        int results = Run(iterations);
        watch.Stop();
        Console.WriteLine(FormattableString.Invariant($"mix={mix} ms={watch.Elapsed.TotalMilliseconds:F3} allowed={results} lookups={SAIN.SAINEnableClass.Lookups} gunReads={plugin.GunReads}"));
    }
    return;
}

var b = new BotComponent();
SAIN.SAINEnableClass.Bot = b;
var selector = new BotWeaponSelector { _owner = b.BotOwner };
b.BotOwner!.WeaponManager!.Selector = selector;

var tester = new Plugin();
SAIN.SAINEnableClass.Lookups = 0;
Check(tester.ManualUpdate(selector) && tester.ManualUpdate(null!), "already-main and missing selectors pass through");
Check(SAIN.SAINEnableClass.Lookups == 0 && tester.states.Count == 0, "idle selector does not look up or initialize a bot");
selector.EquipmentSlot = EquipmentSlot.Holster;
tester.Frame = new() { Main = Gun("empty", "FirstPrimaryWeapon", 0) };
Check(!tester.ManualUpdate(selector) && tester.states.ContainsKey(b), "first off-main update initializes and rejects an empty main");
tester.Frame.Main.Loaded = 1;
Check(tester.ManualUpdate(selector), "freshly loaded main is eligible on the very next update");
foreach (var mainSlot in new[] { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon })
foreach (var heldSlot in Enum.GetValues<EquipmentSlot>())
foreach (var mainGun in new[] { Gun("", "", 0), Gun("main", "main", 0), Gun("main", "main", 1), Gun("main", "main", 0, 30) })
{
    selector._mainWeapon = mainSlot;
    selector.EquipmentSlot = heldSlot;
    tester.Frame = new() { Main = mainGun };
    int oldReads = tester.GunReads;
    bool available = mainGun.Id.Length == 0 || mainGun.Loaded > 0 || mainGun.Reloadable;
    Check(tester.ManualUpdate(selector) == (heldSlot == mainSlot || available), "same native update decision");
    Check(tester.GunReads - oldReads == (heldSlot == mainSlot ? 0 : 1), "inspect inventory only when off-main");
}
var p = new Plugin();
// Raid regression: loaded Tavor in hand, preferred vz.58 empty with no reserve.
var frame = new WeaponReturnFrame
{
    Now = 327.65,
    Current = Gun("tavor", "SecondPrimaryWeapon", 17),
    Main = Gun("vz58", "FirstPrimaryWeapon", 0),
    Ready = true,
    ContactAge = 999,
};
frame.Other = frame.Current;
p.Frame = frame;
for (int i = 0; i < 1178; i++)
{
    frame.Now = 327.65 + i * .66;
    Check(
        !p.Request(selector, out var result) && !result,
        "empty-main return stays rejected before slot request"
    );
}
Check(
    selector.Requests == 0 && p.Errors == 0,
    "no native requests or exceptions during repeated empty-main return"
);
Check(
    p.states[b].WeaponReturn.Policy.Trace!.Reason == "weapon-target-unusable",
    "reason remains visible"
);
frame.Main = Gun("vz58", "FirstPrimaryWeapon", 10);
frame.Now += 1;
Check(
    p.Request(selector, out _) && selector.Requests == 0,
    "usable main passes through to native selector"
);
var indoor = p.states[b].WeaponRange.Policy;
var rangeFrame = new WeaponRangeFrame
{
    Current = frame.Current.Id, Main = frame.Main.Id, Indoors = true, Ready = true,
    Weapons = new[] {
        new WeaponRangeGun { Id = frame.Current.Id, Slot = frame.Current.Slot, Class = "assaultRifle", IndoorSupply = true },
        new WeaponRangeGun { Id = frame.Main.Id, Slot = frame.Main.Slot, Bolt = true }
    }
};
indoor.Evaluate(rangeFrame, p.config!.WeaponRange);
p.config.WeaponReturn.Enabled = false;
Check(!p.Request(selector, out _), "indoor rifle remains held when stable weapon selection is disabled");
rangeFrame.Indoors = false;
indoor.Evaluate(rangeFrame, p.config.WeaponRange);
Check(p.Request(selector, out _), "native return is available again outside");
p.config.WeaponReturn.Enabled = true;
foreach (
    var mode in new[]
    {
        "disabled",
        "non-pmc",
        "replica",
        "ghost",
        "inactive",
        "ending",
        "no-sain-layer",
        "medicine",
        "grenade",
        "melee",
        "empty-hands",
    }
)
{
    var current = new Plugin { Frame = frame };
    SAIN.SAINEnableClass.Bot = b;
    b.Player.HandsController = new Player.FirearmController();
    b.Pmc = b.BotActive = b.SAINLayersActive = true;
    b.GameEnding = false;
    if (mode == "disabled")
        current.config!.WeaponReturn.Enabled = false;
    if (mode == "non-pmc")
        b.Pmc = false;
    if (mode == "replica")
        current.Authority = false;
    if (mode == "ghost")
        current.IsGhost = true;
    if (mode == "inactive")
        b.BotActive = false;
    if (mode == "ending")
        b.GameEnding = true;
    if (mode == "no-sain-layer")
        b.SAINLayersActive = false;
    if (mode is "medicine" or "grenade" or "melee")
        b.Player.HandsController = new object();
    if (mode == "empty-hands")
        b.Player.HandsController = null;
    int requests = selector.Requests;
    Check(
        current.Request(selector, out _) && selector.Requests == requests,
        "native behavior retained: " + mode
    );
}
var ready = new Plugin();
b.GameEnding = b.IsDead = false;
var hands = new Player.FirearmController();
Check(ready.Ready(b, hands), "healthy hands ready");
hands.Reload = true;
Check(ready.Ready(b, hands), "native selector readiness authoritative");
hands.Reload = false;
b.GameEnding = true;
Check(!ready.Ready(b, hands), "raid teardown not ready");
b.GameEnding = false;
selector.IsChanging = true;
Check(ready.Ready(b, hands), "no duplicate changing veto");
selector.IsChanging = false;
b.BotOwner!.WeaponManager!.Selector = null;
Check(!ready.Ready(b, hands), "disposed selector not ready");
b.BotOwner.WeaponManager = null;
Check(!ready.Ready(b, hands), "disposed manager not ready");
b.BotOwner = null;
Check(!ready.Ready(b, hands), "disposed owner not ready");
Console.WriteLine(
    $"W03 production request/readiness methods: {checks} checks. Native calls doubled; no Unity raid."
);
