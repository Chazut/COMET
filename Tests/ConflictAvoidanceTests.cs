using Comet.Core;

internal static class ConflictAvoidanceTests
{
    internal static int Run()
    {
        int checks = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new Exception("Conflict avoidance: " + label);
            checks++;
        }
        var c = new ConflictAvoidanceConfig();
        Check(c.Enabled && c.ValuableLoot == 250000 && c.ChanceScale == 1, "defaults");
        foreach (var (personality, threshold) in new[]
        {
            ("Timmy", 250_000), ("Coward", 500_000), ("Rat", 500_000),
            ("SnappingTurtle", 500_000), ("Normal", 750_000), ("Unknown", 750_000),
            ("Chad", 1_250_000), ("Wreckless", 1_250_000), ("GigaChad", 2_000_000)
        })
            Check(c.CargoThreshold(personality) == threshold, personality + " cargo threshold");
        var saved = System.Text.Json.JsonSerializer.Deserialize<ConflictAvoidanceConfig>(
            """{"ValuableLoot":400000,"Enabled":true,"ChanceScale":0.5}""")!;
        saved.Validate();
        Check(saved.CargoThreshold("Rat") == 800_000 && saved.CargoThreshold("Chad") == 2_000_000
            && saved.ChanceScale == .5, "custom base in an existing preset");
        c.ValuableLoot = 10_000_000;
        Check(c.CargoThreshold("GigaChad") == 80_000_000, "maximum configured base");
        var imported = Comet.Server.PresetLibrary.PreviewImport("""
            {"Format":"COMET preset","Version":1,"Name":"Old Woods","Settings":{"Schema":1,
            "DifficultyPreset":"Hard","ConflictAvoidance":{"ValuableLoot":400000,"ChadCargo":600000}}}
            """).Config;
        var editor = new Comet.Server.Editing.ConfigEditor(imported);
        Check(imported.ConflictAvoidance.CargoThreshold("Rat") == 800000
            && imported.ConflictAvoidance.ChadCargo == 600000, "partial legacy import");
        foreach (string name in new[] {"Timmy", "Rat", "Coward", "SnappingTurtle", "Normal", "Chad", "Wreckless", "GigaChad"})
        {
            string key = "ConflictAvoidance." + (name == "Timmy" ? "ValuableLoot" : name + "Cargo");
            var field = editor.Catalog.Fields[key];
            int before = editor.Snapshot().ConflictAvoidance.CargoThreshold(name);
            Check(editor.Visible(true, "", false).Contains(field) && field.Integer && editor.Set(field, (before + 1).ToString()), name + " editor control");
            Check(editor.Snapshot().ConflictAvoidance.CargoThreshold(name) == before + 1, name + " saved threshold");
        }
        var edited = editor.Snapshot().ConflictAvoidance;
        Check(edited.RatCargo == 800001 && edited.ChadCargo == 600001
            && edited.CargoThreshold("Unknown") == 1200001, "editing one threshold leaves the others independent");
        var onClient = Newtonsoft.Json.JsonConvert.DeserializeObject<CometConfig>(
            System.Text.Json.JsonSerializer.Serialize(editor.Snapshot()))!.ConflictAvoidance;
        Check(onClient.RatCargo == edited.RatCargo && onClient.ValuableLoot == edited.ValuableLoot
            && onClient.GigaChadCargo == edited.GigaChadCargo, "server snapshot reaches client");
        double Chance(string p, bool cargo=false, bool extract=false, bool hurt=false, bool scav=false, double scale=1) =>
            ConflictEncounter.Chance(p,cargo,extract,hurt,scav,scale);
        Check(Chance("Normal") == 0 && Chance("Rat") == 0, "no motive");
        Check(Chance("Coward",scav:true) > Chance("Rat",scav:true) && Chance("Rat",scav:true) > 0, "unaware scav");
        Check(Chance("Rat",cargo:true) > Chance("Normal",cargo:true)
            && Chance("Normal",cargo:true) > Chance("Chad",cargo:true), "personality");
        Check(Chance("Normal",extract:true) > 0 && Chance("Normal",hurt:true) > 0, "other motives alone");
        Check(Chance("Rat",true,true) > Chance("Rat",true), "cargo and extraction combine");
        Check(Chance("Coward",true,true,true,true,2) == .9 && Chance("Rat",true,scale:0) == 0, "chance bounds");
        var episode = new ConflictEncounter();
        Check(episode.FirstDecision(10), "new encounter");
        episode.Start(10,.9,.95,false,true,true);
        Check(episode.Action == AvoidanceAction.None && !episode.FirstDecision(11), "even a loaded coward can fight, no reroll");
        Check(!episode.FirstDecision(25) && episode.FirstDecision(100), "short occlusion and separate encounter");
        episode.Start(100,.5,.1,false,false,true);
        Check(episode.Continue(101,false,false,true) && episode.Action == AvoidanceAction.LetPass, "wait quietly");
        Check(!episode.CanLeaveContact(true,3,3) && !episode.CanLeaveContact(false,1,3)
            && !episode.CanLeaveContact(false,3,1) && episode.CanLeaveContact(false,3,3), "sight and fresh evidence protect contact");
        Check(!episode.Continue(102,false,true,true), "enemy turns toward waiting bot");
        Check(episode.FirstDecision(200), "new encounter after the interrupted wait");
        episode.Start(200,.6,.5,false,true,true);
        Check(episode.Action == AvoidanceAction.BreakContact && episode.Continue(201,false,true,true), "move to cover when leaving");
        Check(!episode.Continue(202,true,false,true) && !episode.FirstDecision(203), "incoming fire releases immediately without rerolling");
        episode.Start(250,.5,.1,true,true,false);
        Check(episode.Action == AvoidanceAction.None, "no defenseless freeze facing an enemy without cover");
        episode.Start(300,.5,.1,false,false,false);
        Check(!episode.Continue(312,false,false,false), "wait is bounded");
        episode.Start(400,.5,.1,true,true,true);
        Check(!episode.Continue(401,false,true,false), "lost cover restores SAIN");
        return checks;
    }
}
