using System;

namespace Comet.Core;

public sealed class WeaponRangeConfig
{
    internal WeaponRangeConfig CopyForReplay() => (WeaponRangeConfig)MemberwiseClone();

    public bool Enabled { get; set; } = true;
    public double LongDistance { get; set; } = 80;
    public double CloseDistance { get; set; } = 45;
    public double VisualMemory { get; set; } = 2;
    public double StableSeconds { get; set; } = 1;
    public double SinceShot { get; set; } = 1;
    public double LostContactSeconds { get; set; } = 20;

    public void Validate()
    {
        CometConfig.Range(LongDistance, 30, 250, nameof(LongDistance));
        CometConfig.Range(CloseDistance, 5, 100, nameof(CloseDistance));
        CometConfig.Range(VisualMemory, .5, 5, nameof(VisualMemory));
        CometConfig.Range(StableSeconds, .5, 5, nameof(StableSeconds));
        CometConfig.Range(SinceShot, .5, 5, nameof(SinceShot));
        CometConfig.Range(LostContactSeconds, 5, 60, nameof(LostContactSeconds));
        if (CloseDistance >= LongDistance)
            throw new ArgumentException("Close distance must be below long distance.");
        if (VisualMemory > LostContactSeconds)
            throw new ArgumentException("Visual memory must not exceed lost contact time.");
    }
}

public sealed class WeaponRangeGun
{
    internal WeaponRangeGun CopyForReplay() => (WeaponRangeGun)MemberwiseClone();

    public string Id = "",
        Slot = "",
        Name = "",
        Class = "",
        Optic = "unknown",
        Fingerprint = "";
    public string OpticEvidence = "";
    public int Loaded,
        Reserve;
    public bool Known,
        Usable,
        Automatic,
        Bolt,
        IndoorSupply;
    public double CloseScore,
        LongScore;
}

public sealed class WeaponRangeContact
{
    public string Id = "",
        Source = "personal-vision";
    public double Age,
        Distance;
}

public sealed class WeaponRangeFrame
{
    public double Now,
        SinceShot;
    public string Current = "",
        Block = "",
        Main = "",
        Goal = "";
    public bool Ready,
        Busy,
        Reloading,
        Incoming,
        Protected,
        Truncated,
        Indoors;
    public WeaponRangeGun[] Weapons = Array.Empty<WeaponRangeGun>();
    public WeaponRangeContact[] Contacts = Array.Empty<WeaponRangeContact>();
}

public sealed class WeaponRangeTrace
{
    internal WeaponRangeTrace CopyForReplay()
    {
        var copy = (WeaponRangeTrace)MemberwiseClone();
        if (Alternatives.Length != 0)
            copy.Alternatives = (string[])Alternatives.Clone();
        if (Weapons.Length != 0)
            copy.Weapons = Array.ConvertAll(Weapons, static entry => entry.CopyForReplay());
        return copy;
    }

    public string State = "choice",
        Choice = "Keep",
        Reason = "",
        SelectionReason = "",
        Mode = "Keep",
        Action = "",
        From = "",
        To = "",
        Target = "",
        Source = "personal-memory",
        Arbitration = "";
    public int Episode;
    public double Distance,
        ContactAge = 999,
        SinceShot,
        StableFor,
        Elapsed,
        ValidFor = .5;
    public bool Incoming,
        Protected,
        Requested,
        Accepted,
        InHands,
        Ready;
    public WeaponRangeGun[] Weapons = Array.Empty<WeaponRangeGun>();
    public string[] Alternatives = Array.Empty<string>();
}

internal interface IWeaponRangeContacts
{
    WeaponRangeContact? FindGoal(string id);
    bool HasRecentDistant(WeaponRangeConfig config);
}

internal readonly struct RecordedRangeContacts : IWeaponRangeContacts
{
    private readonly WeaponRangeContact[] contacts;
    internal RecordedRangeContacts(WeaponRangeContact[] contacts) => this.contacts = contacts;

    public WeaponRangeContact? FindGoal(string id)
    {
        foreach (var contact in contacts)
            if (contact.Id == id)
                return contact;
        return null;
    }

    public bool HasRecentDistant(WeaponRangeConfig config)
    {
        foreach (var contact in contacts)
            if (contact.Age <= config.LostContactSeconds && contact.Distance >= config.CloseDistance)
                return true;
        return false;
    }
}

// A conservative comparison, not a ballistic or accuracy simulation. Only own equipment is scored.
public static class WeaponRangeModel
{
    public static void Classify(WeaponRangeGun g)
    {
        g.Known = true;
        g.LongScore = g.Class is "sniperRifle" or "marksmanRifle" ? 100 : 0;
        g.CloseScore = 100 - g.LongScore;
    }
}

public sealed class WeaponRangePolicy
{
    public const int IndoorRifleRounds = 10;
    public WeaponRangeTrace? Trace { get; private set; }
    public bool Pending => Trace?.State is "requested" or "drawing";
    public bool ProtectCurrent { get; private set; }
    internal bool ProtectIndoor => indoorChoice.Length > 0;
    private string longChoice = "",
        indoorChoice = "",
        candidateMode = "";
    private double nextLong;
    private int episode;

    public bool Holds(string id) => id.Length > 0 && (longChoice == id || indoorChoice == id);

    public string Evaluate(WeaponRangeFrame f, WeaponRangeConfig c) =>
        Evaluate(f, c, new RecordedRangeContacts(f.Contacts));

    internal string Evaluate<TContacts>(WeaponRangeFrame f, WeaponRangeConfig c, TContacts contacts)
        where TContacts : struct, IWeaponRangeContacts
    {
        Trace = new()
        {
            Episode = ++episode,
            From = f.Current,
            Weapons = f.Weapons,
        };
        ProtectCurrent = false;
        string No(string why)
        {
            Trace.Reason = why;
            return "";
        }
        indoorChoice = "";
        if (!c.Enabled)
            return No("range-disabled");
        if (!f.Ready || f.Reloading)
            return No("range-native-not-ready");
        WeaponRangeGun? first = null, second = null, main = null;
        foreach (var gun in f.Weapons)
        {
            if (first == null && gun.Slot == "FirstPrimaryWeapon") first = gun;
            if (second == null && gun.Slot == "SecondPrimaryWeapon") second = gun;
            if (main == null && gun.Id == f.Main) main = gun;
        }
        if (main == null)
            return No("range-no-main-weapon");
        var goal = contacts.FindGoal(f.Goal);
        if (goal != null)
        {
            Trace.Target = goal.Id;
            Trace.Distance = goal.Distance;
            Trace.ContactAge = goal.Age;
        }
        string Pick(string id, string mode, string reason)
        {
            Trace.To = id;
            Trace.Mode = mode;
            candidateMode = mode;
            Trace.Choice = "Switch";
            Trace.Reason = Trace.SelectionReason = reason;
            return id;
        }
        if (f.Indoors && first != null && second != null && (first.Bolt || second.Bolt))
        {
            var rifle = first.Bolt ? second : first;
            var bolt = first.Bolt ? first : second;
            if (!rifle.Bolt && rifle.Class == "assaultRifle" && (f.Current == rifle.Id || f.Current == bolt.Id))
            {
                if (rifle.IndoorSupply)
                {
                    if (f.Current != rifle.Id)
                        return Pick(rifle.Id, "Indoor", "range-indoor-rifle-supplied");
                    indoorChoice = rifle.Id;
                    longChoice = "";
                    ProtectCurrent = true;
                    return No("range-retain-indoor-rifle");
                }
                if (f.Current == bolt.Id && bolt.Loaded + bolt.Reserve > 0)
                    return No("range-indoor-rifle-low-ammo");
            }
        }
        if (longChoice == f.Current && second != null && f.Current == second.Id)
        {
            bool close = goal != null && goal.Distance < c.CloseDistance;
            bool gone = goal == null || goal.Age > c.LostContactSeconds;
            if (
                gone
                && !close
                && contacts.HasRecentDistant(c)
            )
                gone = false;
            if (close || gone || second.Loaded + second.Reserve <= 0)
                return Pick(
                    main.Id,
                    "Close",
                    close ? "range-close-threat"
                        : gone ? "range-contacts-lost"
                        : "range-out-of-ammo"
                );
            ProtectCurrent = true;
            return No("range-retain-long-choice");
        }
        if (f.Current != main.Id || f.Now < nextLong || goal == null)
            return No("range-no-long-opportunity");
        nextLong = f.Now + 1;
        if (goal.Age >= c.VisualMemory || goal.Distance < c.LongDistance)
            return No("range-no-long-opportunity");
        if (
            second == null
            || first == null
            || second.LongScore == 0
            || first.LongScore > 0
            || second.Loaded + second.Reserve <= 0
        )
            return No("range-no-long-weapon");
        return Pick(second.Id, "Long", "range-better-long-weapon");
    }

    public void Arbitration(WeaponReturnTrace? w, double now)
    {
        if (Trace == null || w == null || w.To != Trace.To)
            return;
        Trace.Requested = w.Requested;
        Trace.Accepted = w.Accepted;
        Trace.InHands = w.InHands;
        Trace.Ready = w.Ready;
        Trace.State = w.State;
        Trace.Reason = w.Reason;
        if (w.Accepted)
        {
            longChoice = candidateMode == "Long" ? w.To : "";
            indoorChoice = candidateMode == "Indoor" ? w.To : "";
            ProtectCurrent = Holds(w.To);
        }
    }

    public void Decline(string reason)
    {
        if (Trace != null)
        {
            Trace.State = "ended";
            Trace.Reason = reason;
        }
    }

    public void Defer(string reason) => Decline(reason);

    public void Clear(string reason)
    {
        longChoice = "";
        indoorChoice = "";
        ProtectCurrent = false;
        nextLong = 0;
        Decline(reason);
    }
}
