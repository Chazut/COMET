using System;
using System.Collections.Generic;
using System.Reflection;
using Comet.Core;
using SAIN.Classes.Bot.Search;
using SAIN.Components;
using SAIN.Preset.Shared.Enums;
using SAIN.Preset.Shared.Models.Enums;
using SAIN.SAINComponent.Classes.Decision;
using SAIN.SAINComponent.Classes.EnemyClasses;
using UnityEngine;
using UnityEngine.AI;
using static SAIN.SAINComponent.Classes.Search.SearchReasonsStruct;

using SAIN.Models.Enums;

namespace SAIN.Models.Enums
{
    public enum ESearchMove { None, DirectMove, Wait, Advance }
    public enum EBotMoveStatus { None, ReadyToMove, Moving, Paused, DoorInteraction, Complete }
}
namespace UnityEngine
{
    public static class Time
    {
        public static float time;
        public static int frameCount = 12;
        public static float realtimeSinceStartup => time;
    }

    public struct Vector3
    {
        public float x,
            y,
            z;

        public Vector3(float x, float y, float z)
        {
            this.x = x;
            this.y = y;
            this.z = z;
        }

        public float sqrMagnitude => x * x + y * y + z * z;

        public static Vector3 operator -(Vector3 a, Vector3 b) =>
            new(a.x - b.x, a.y - b.y, a.z - b.z);
    }
}

namespace UnityEngine.AI
{
    public enum NavMeshPathStatus
    {
        PathComplete,
        PathPartial,
        PathInvalid,
    }
}

namespace SAIN.Preset.Shared.Enums
{
    public enum ESelfActionType { None, Heal }
    public enum ESquadDecision { None, Overwatch }
    public enum AimStatus { NoTarget, AimComplete }
    public enum EShootReason { None, Suppress }
    public enum ECombatDecision
    {
        None,
        Freeze,
        ShiftCover,
        Search,
        RushEnemy,
        SeekCover,
        ThrowGrenade,
        ShootDistantEnemy,
        StandAndShoot,
    }
}

namespace SAIN.Preset.Shared.Models.Enums
{
    public enum ESuppressionState { None, Light, Medium, Heavy, Extreme }
}

namespace SAIN.SAINComponent.Classes.EnemyClasses
{
    public class Place
    {
        public bool HasArrivedPersonal,
            HasArrivedSquad;
    }

    public class Places
    {
        public UnityEngine.Vector3? LastKnownPosition = new UnityEngine.Vector3();
        public Place LastKnownPlace = new();
        public float BotDistanceFromLastKnown = 30;
        public float TimeLastKnownUpdated;
        public int Searched;

        public void SetPlaceAsSearched(Place p)
        {
            p.HasArrivedPersonal = true;
            Searched++;
        }
    }

    public class Status
    {
        public bool ShotAtMeRecently,
            ShotMeRecently;
        public int NumberOfSearchesStarted;
    }

    public class Path
    {
        public NavMeshPathStatus PathToEnemyStatus;
        public float PathLength = 30;
        public int PathCornerCount = 2;
        public Vector3[] PathCorners = { new(0, 0, 0), new(10, 0, 0) };
    }

    public class Enemy
    {
        public BotComponent Bot;
        public string EnemyProfileId = "enemy";
        public bool IsVisible,
            Seen,
            Heard = true;
        public float RealDistance = 30,
            TimeSinceLastKnownUpdated = 20;
        public Places KnownPlaces = new();
        public Status Status = new();
        public Path Path = new();
    }
}

namespace SAIN.SAINComponent.Classes.Decision
{
    public class EnemyDecisionClass
    {
        public SAIN.Components.BotComponent Bot;
        public bool Shift,
            Rush;
        public bool FinishingDistantShot;
        public string Refusal = "native";
        public int ShiftCalls,
            RushCalls;
        public bool ShiftCoverComplete;
    }
}

namespace SAIN.SAINComponent.Classes.WeaponFunction
{
    public static class SAINBotSuppressClass
    {
        public static float CalcAmmoRatio(Owner o, out int n)
        {
            n = 10;
            return o.Ammo;
        }
    }
}

namespace SAIN.SAINComponent.Classes.Search
{
    public static class SearchReasonsStruct
    {
        public enum ECantStartReason
        {
            None,
            Suppressed,
        }

        public enum EWantToSearchReason
        {
            None,
            ContinueSearch_EnemyNotHeard,
            NewSearch_EnemyNotHeard,
        }

        public enum ENotWantToSearchReason
        {
            None,
            WontSearchFromAudio,
            CantStart,
            ShallNotSearch,
            Arrived,
        }

        public struct WantSearchReasonsStruct
        {
            public ECantStartReason CantStartReason;
            public EWantToSearchReason WantToSearchReason;
            public ENotWantToSearchReason NotWantToSearchReason;
        }
    }
}

namespace SAIN.Classes.Bot.Search
{
    public class Reasons
    {
        public string PathCalcFailReason = "",
            NotSearchReason = "native";
        public WantSearchReasonsStruct WantSearchReasons;
    }

    public class SearchDecider
    {
        public BotComponent Bot;
        public bool Allowed = true,
            StartAllowed = true,
            WantAllowed = true;
        public int Calls,
            StartCalls,
            WantCalls;
        public Reasons Reasons = new();

        public bool ShallStartSearch(Enemy e, out Reasons r)
        {
            Calls++;
            r = Reasons;
            return Allowed;
        }

        public static void ShallContinueSearch() { }

        public static void shallBeginSearch() { }
    }

    public class SearchPathFinder
    {
        public BotComponent Bot;
        public Place TargetPlace;
        public int Resets;

        public void Reset()
        {
            TargetPlace = null;
            Resets++;
        }

        public bool CheckEnemyPath(Enemy e, out string reason)
        {
            TargetPlace = e.KnownPlaces.LastKnownPlace;
            reason = "";
            return true;
        }
    }

    public class SearchClass
    {
        public ESearchMove CurrentState;
        public bool SearchActive;
        public Enemy SearchTarget;
        public BotComponent Bot;
        public SearchDecider Decider = new();
        public SearchPathFinder PathFinder = new();
    }
}

namespace SAIN.Components
{
    public class MovePath
    {
        public EBotMoveStatus Status = EBotMoveStatus.Moving;
        public Vector3 Destination;
    }

    public class Mover
    {
        public MovePath ActivePath = new();
        public bool Moving;
    }

    public class SearchAction { }
    public class BotComponent
    {
        public object CurrentAction;
        public Suppression Suppression = new();
        public Mover Mover = new();
        public Vector3 Position;
        public bool Supported = true,
            BotActive = true,
            IsDead,
            GameEnding;
        public string ProfileId = "bot";
        public Enemy GoalEnemy = new();
        public Decision Decision = new();
        public Cover Cover = new();
        public Owner BotOwner = new();
        public Medical Medical = new();
        public Enemies EnemyController = new();
        public Info Info = new();
        public SearchClass Search = new();
        public bool SAINLayersActive = true;
        public string Player = "pmc";
        public BotComponent ManualShoot => this;
        public BotComponent Aim => this;
        public AimStatus AimStatus;
        public EShootReason Reason;

        public BotComponent()
        {
            GoalEnemy.Bot = this;
            Decision.EnemyDecisions.Bot = this;
            Search.Bot = this;
            Search.Decider.Bot = this;
            Search.PathFinder.Bot = this;
        }
    }

    public class Suppression
    {
        public bool IsSuppressed;
        public ESuppressionState CurrentState;
    }

    public class Decision
    {
        public ESelfActionType CurrentSelfDecision;
        public ESquadDecision CurrentSquadDecision;
        public ECombatDecision CurrentCombatDecision;
        public EnemyDecisionClass EnemyDecisions = new();
    }

    public class Cover
    {
        public Comet.Client.CoverPoint CoverInUse;
        public List<object> CoverPoints = new() { new() };
    }

    public class Owner
    {
        public Memory Memory = new();
        public Owner ShootData => this;
        public bool Shooting;
        public float Ammo = .35f;
    }

    public class Memory
    {
        public bool IsUnderFire;
    }

    public class Medical
    {
        public float TimeSinceShot = 100;
    }

    public class Enemies
    {
        public List<Enemy> KnownEnemies = new();
    }

    public class Info
    {
        public string Personality = "Normal";
        public Settings PersonalitySettings = new();
        public float TimeBeforeSearch = 20;
    }

    public class Settings
    {
        public SearchSettings Search = new();
    }

    public class SearchSettings
    {
        public bool WillSearchForEnemy = true,
            WillSearchFromAudio;
    }
}

namespace Comet.Client.Api
{
    public static class Decisions
    {
        public static List<string> Sent = new();

        public static void Publish(string json, Action<Exception> failure) => Sent.Add(json);
    }
}

namespace Comet.Client
{
    public static class Diagnostics
    {
        public static string Serialize(object value) =>
            System.Text.Json.JsonSerializer.Serialize(value);
    }

    public class Writer
    {
        public bool Quiet,
            Fail;
        public List<string> Reasons = new(),
            Saved = new();

        public void Write(string json)
        {
            if (Fail)
                throw new Exception("writer offline");
            if (!Quiet)
                Saved.Add(json);
            Reasons.Add(
                System
                    .Text.Json.JsonDocument.Parse(json)
                    .RootElement.GetProperty("reason")
                    .GetString()
            );
        }
    }

    public class CoverPoint
    {
        public string StraightDistanceStatus = "Far";
        public bool BotInThisCover;
    }

    class FlankRuntime
    {
        public CoverPoint Point = new();
    }

    class TestDoor
    {
        public DoorClearPlan ClearPlan;
        public bool NativeFallback, NativeSelected, Fault, Entered, FromSearch;
        public string SessionPlan = "", SessionDoor = "", SessionEnemy = "", Feint = "";
        public float SessionAt;
        public DoorSessionCooldowns Cooldowns = new();
    }
    class TestHandoff
    {
        public bool Cleared;
        public void Clear() => Cleared = true;
    }
    class TestLog
    {
        public void LogDebug(string message) { }
        public void LogWarning(string message) => throw new Exception(message);
    }
    class TestAmbush { public TestAmbush Policy => this; public bool Active; public TestAmbush Trace => this; public string Kind; }
    static class BotEligibility { public static string Kind(string player) => player; }
    class BotState
    {
        public BotComponent Owner;
        public TestAmbush Ambush = new(), HoldAngle = new(), AngleWatch = new();
        public StalledCoverContact StalledCover = new();
        public string BotKind = "pmc", ActiveLabel = "";
        public TestDoor Door = new();
        public TestHandoff Handoff = new();
        public ECombatDecision Expected;
        public int RequestedFrame = -1;
        public string Id = "bot-instance",
            ProfileId = "bot",
            Name = "Back4Streetz",
            Decision = "Flank";
        public FlankRuntime Flank = new();
        public HiddenExecutionRuntime HiddenExecution = new();
        public HiddenEnemyDecision Engine = new(new CometConfig());
    }

    static class NativeAdapter
    {
        public static bool IsSupportedAi(BotComponent b) => b.Supported;

        public static bool Throw(BotComponent b, Enemy e, out string reason)
        {
            reason = "";
            return true;
        }

        public static ECombatDecision Map(Tactic t) =>
            t switch
            {
                Tactic.Hold => ECombatDecision.Freeze,
                Tactic.Search => ECombatDecision.Search,
                Tactic.Flank => ECombatDecision.ShiftCover,
                Tactic.Push => ECombatDecision.RushEnemy,
                Tactic.FallBack => ECombatDecision.SeekCover,
                _ => ECombatDecision.ThrowGrenade,
            };
    }

    static class ContactSafety
    {
        public static bool Allowed = true;

        public static bool Allows(BotComponent b, Enemy e) => Allowed;
    }

    static class ZzapEnemyWeakness
    {
        internal static float Weakness;
        internal static float Score(BotComponent b, Enemy e) => Weakness;
    }

    public partial class Plugin
    {
        TestLog Logger = new();
        internal bool SelectedDoor, NearbyDoor;
        bool HasDoorAction(BotState s) => false;
        internal bool Unstarted(BotState s, Enemy e) => NativeSearchHasNotStarted(s, e);
        internal bool KeepSession(BotComponent b, BotState s)
        {
            var decision = ECombatDecision.None;
            bool result = false;
            return KeepCombatDoor(b, b.GoalEnemy, s, ref decision, ref result);
        }
        internal void ReleaseSession(BotState s, string reason) =>
            CloseDoorSession(s, DoorSessionReleaseReason(s, reason));
        internal void FinishDoorPhase(BotState s, string door, string outcome, bool open = false, bool independent = false) =>
            CloseFailedDoorSession(s, door, outcome, open, independent);
        internal bool CanResume(BotComponent b, VisibleChoice visible = null) =>
            HiddenSightMayTakeOver(b, b.GoalEnemy, visible);
        internal ECombatDecision NativeFallback(BotComponent b, bool rush)
        {
            var d = b.Decision.EnemyDecisions;
            d.Bot = b;
            AfterNativeDoorRush(d, b.GoalEnemy, ref rush);
            var result = rush ? ECombatDecision.RushEnemy : ECombatDecision.SeekCover;
            FinishNativeDoorChoice(d, b.GoalEnemy, true, true, ref result);
            return result;
        }
        bool EnsureDoorSession(BotComponent b, Enemy enemy, BotState state, bool search) => SelectedDoor;
        object NearestTacticalDoor(BotComponent b, Enemy enemy, BotState state, Vector3 known) => NearbyDoor ? this : null;
        public static Plugin Instance;
        public CometConfig config = new();
        public object world = new();
        public bool Authority = true,
            IsGhost,
            OtherSees;
        internal Dictionary<BotComponent, BotState> states = new();
        public Writer diagnostics = new();
        public string session = "test";
        public long sequence;
        public List<string> Events => diagnostics.Reasons;

        bool Ghost(string id) => IsGhost;

        static DoorPoint DP(Vector3 v) => new(v.x, v.y, v.z);

        static bool SourceOtherEnemyMaySeeMe(BotComponent b, Enemy e) => Instance.OtherSees;

        internal void Log(BotComponent b, BotState s, string reason) =>
            RecordHiddenExecution(b, s, reason);

        internal string Can(BotComponent b, BotState s, Tactic t) =>
            HiddenCanRun(b, b.GoalEnemy, s, t, HiddenBeingShot(b));

        internal Choice Keep(BotComponent b, BotState s, Choice c) =>
            KeepHiddenChoice(b, b.GoalEnemy, s, c, HiddenBeingShot(b));

        internal void Watch(BotComponent b, BotState s) => WatchHiddenMovement(b, b.GoalEnemy, s);

        internal bool CheckStall(BotComponent bot, BotState state, int time, bool native = true)
        {
            Time.time = time;
            var result = bot.Decision.CurrentCombatDecision;
            FinishNativeDoorChoice(bot.Decision.EnemyDecisions, bot.GoalEnemy, native, true, ref result);
            return state.StalledCover.IsCurrent(bot.GoalEnemy, time) && StalledOnHiddenContact(state, bot.GoalEnemy, time, 45);
        }

        internal ECombatDecision DefaultCover(BotComponent b, ECombatDecision result = ECombatDecision.SeekCover,
            bool nativeRan = true, bool accepted = true)
        {
            var decision = b.Decision.EnemyDecisions;
            decision.Bot = b;
            HoldWithoutCover(decision, b.GoalEnemy, nativeRan, accepted, ref result);
            return result;
        }

        void ArbitrationEvent(BotState state, string reason, string native) => Events.Add(reason);

        public void Partial(BotComponent b) =>
            FinishPartialSearch(b.Search.PathFinder, b.GoalEnemy);

        public bool Quiet(BotComponent b) => QuietHeardSearch(b, b.GoalEnemy);

        public bool Walk(BotComponent b)
        {
            bool sprint = true;
            WalkQuietSearch(b.Search, b.GoalEnemy, ref sprint);
            return sprint;
        }

        public bool Audio(BotComponent b, ref WantSearchReasonsStruct reason)
        {
            bool result = false;
            QuietAudioSearch(b.Search.Decider, b.GoalEnemy, ref reason, ref result);
            return result;
        }

        public bool Continue(BotComponent b, bool continuing, out EWantToSearchReason reason)
        {
            bool result = false;
            reason = EWantToSearchReason.None;
            QuietSearchAllowed(
                b.Search.Decider,
                b.GoalEnemy,
                typeof(SearchDecider).GetMethod(
                    continuing ? "ShallContinueSearch" : "shallBeginSearch"
                ),
                ref reason,
                ref result
            );
            return result;
        }

        public static void Bind()
        {
            nativeDistantShot = (EnemyDecisionClass d, Enemy e, out string r) =>
            {
                r = "";
                return d.FinishingDistantShot;
            };
            nativeShift = (EnemyDecisionClass d, Enemy e, out string r) =>
            {
                d.ShiftCalls++;
                r = d.Refusal;
                return d.Shift;
            };
            nativeRush = (EnemyDecisionClass d, Enemy e, out string r) =>
            {
                d.RushCalls++;
                r = d.Refusal;
                return d.Rush;
            };
            canStartSearch = (SearchDecider d, Enemy e, out ECantStartReason r) =>
            {
                d.StartCalls++;
                r = d.StartAllowed ? ECantStartReason.None : ECantStartReason.Suppressed;
                return d.StartAllowed;
            };
            shallSearch = (SearchDecider d, Enemy e, out EWantToSearchReason r) =>
            {
                d.WantCalls++;
                r = EWantToSearchReason.NewSearch_EnemyNotHeard;
                return d.WantAllowed;
            };
        }
    }

    public static class Cases
    {
        static int checks;

        static void Check(bool ok, string why)
        {
            checks++;
            if (!ok)
                throw new Exception(why);
        }

        static (Plugin, BotComponent, BotState) Setup()
        {
            Time.time = 10;
            ContactSafety.Allowed = true;
            var p = Plugin.Instance = new Plugin();
            Plugin.Bind();
            var b = new BotComponent();
            var s = new BotState { Owner = b };
            p.states[b] = s;
            return (p, b, s);
        }

        static void CheckNoCoverHold()
        {
            var (p, b, s) = Setup();
            b.Cover.CoverPoints.Clear();
            b.GoalEnemy.Path.PathToEnemyStatus = NavMeshPathStatus.PathInvalid;
            foreach (var earlier in new[] { ECombatDecision.Search, ECombatDecision.ShiftCover, ECombatDecision.Freeze, ECombatDecision.StandAndShoot })
                Check(p.DefaultCover(b, earlier) == earlier, "earlier native decision survives: " + earlier);
            Check(p.DefaultCover(b, nativeRan: false) == ECombatDecision.SeekCover, "utility or third-party prefix owns SeekCover");
            Check(p.DefaultCover(b, accepted: false) == ECombatDecision.SeekCover, "rejected native decision");
            Check(p.Events.Count == 0, "skipped branches never start the clock");

            bool Holds() => p.DefaultCover(b) == ECombatDecision.Freeze;
            b.Cover.CoverInUse = new();
            Check(!Holds(), "cover in use");
            b.Cover.CoverInUse = null;
            b.Cover.CoverPoints.Add(new());
            Check(!Holds(), "candidate cover exists");
            b.Cover.CoverPoints.Clear();
            foreach (var path in new[] { NavMeshPathStatus.PathPartial, NavMeshPathStatus.PathComplete })
            {
                b.GoalEnemy.Path.PathToEnemyStatus = path;
                Check(!Holds(), "native path: " + path);
            }
            b.GoalEnemy.Path.PathToEnemyStatus = NavMeshPathStatus.PathInvalid;
            b.GoalEnemy.IsVisible = true;
            Check(!Holds(), "visible enemy");
            b.GoalEnemy.IsVisible = false;
            b.BotOwner.Memory.IsUnderFire = true;
            Check(!Holds(), "under fire");
            b.BotOwner.Memory.IsUnderFire = false;
            b.Medical.TimeSinceShot = 4.99f;
            Check(!Holds(), "hit less than five seconds ago");
            b.Medical.TimeSinceShot = 5f;
            var other = new Enemy();
            b.EnemyController.KnownEnemies.Add(other);
            other.Status.ShotAtMeRecently = true;
            Check(!Holds(), "another contact recently fired at the bot");
            other.Status.ShotAtMeRecently = false;
            other.Status.ShotMeRecently = true;
            Check(!Holds(), "another contact recently hit the bot");
            other.Status.ShotMeRecently = false;
            Check(Holds(), "exactly five seconds since last hit");
            for (int t = 11; t < 40; t++)
            {
                Time.time = t;
                if (t == 20)
                {
                    b.GoalEnemy = new Enemy();
                    b.GoalEnemy.Path.PathToEnemyStatus = NavMeshPathStatus.PathInvalid;
                }
                Check(Holds(), "continuous hold across ticks and target changes at " + t);
            }
            Time.time = 39.99f;
            Check(Holds(), "just below thirty seconds");
            Time.time = 40;
            Check(!Holds(), "thirty-second cap");
            Time.time = 59.99f;
            Check(!Holds(), "twenty-second ban still active");
            Time.time = 60;
            Check(Holds(), "ban expires exactly at twenty seconds");
            Check(p.Events.Count == 3 && p.Events[1] == "default-no-cover-hold-capped", "only start, cap and restart logged");

            Time.time = 61;
            b.GoalEnemy.IsVisible = true;
            Check(!Holds(), "sight interrupts an active hold immediately");
            b.GoalEnemy.IsVisible = false;
            Time.time = 61.01f;
            Check(Holds() && s.HiddenExecution.NoCoverSince == Time.time, "gap over one second restarts the timer");
            Time.time = 62;
            b.BotOwner.Memory.IsUnderFire = true;
            Check(!Holds(), "fire interrupts an active hold immediately");
            var second = new BotComponent();
            second.Cover.CoverPoints.Clear();
            second.GoalEnemy.Path.PathToEnemyStatus = NavMeshPathStatus.PathInvalid;
            var secondState = p.states[second] = new BotState { Owner = second };
            Check(p.DefaultCover(second) == ECombatDecision.Freeze && secondState.HiddenExecution.NoCoverSince == 62,
                "independent clock for another bot");
        }

        public static void Run()
        {
            CheckNoCoverHold();
            // Raid 503: the PMC had reached cover, but had no action or destination
            // facing a long-lost sniper, and the route to that contact never completed.
            foreach (string condition in new[] { "Samiy", "Freeze", "explicit fallback", "close angle", "active corner",
                "aiming", "squad overwatch", "new sight", "fresh report", "suppressed", "healing",
                "moving", "complete path", "under fire", "search destination", "shooting", "scav" })
            {
                var (p, b, s) = Setup();
                b.Decision.CurrentCombatDecision = ECombatDecision.SeekCover;
                b.Cover.CoverInUse = new() { BotInThisCover = true };
                b.GoalEnemy.Path.PathToEnemyStatus = NavMeshPathStatus.PathPartial;
                b.GoalEnemy.KnownPlaces.BotDistanceFromLastKnown = 275;
                b.Mover.ActivePath = null;
                bool released = false;
                for (int t = 0; t <= 45; t++)
                {
                    if (condition == "Freeze") b.Decision.CurrentCombatDecision = ECombatDecision.Freeze;
                    if (condition == "close angle") b.GoalEnemy.KnownPlaces.BotDistanceFromLastKnown = 25;
                    if (condition == "active corner") { s.AngleWatch.Active = true; s.AngleWatch.Kind = "corner"; }
                    if (condition == "aiming") b.AimStatus = AimStatus.AimComplete;
                    if (condition == "squad overwatch") b.Decision.CurrentSquadDecision = ESquadDecision.Overwatch;
                    if (condition == "new sight") b.GoalEnemy.IsVisible = t == 30;
                    if (condition == "fresh report" && t == 44) b.GoalEnemy.KnownPlaces.TimeLastKnownUpdated = t;
                    if (condition == "suppressed") b.Suppression.IsSuppressed = true;
                    if (condition == "healing") b.Decision.CurrentSelfDecision = ESelfActionType.Heal;
                    if (condition == "moving") b.Mover.Moving = true;
                    if (condition == "complete path") b.GoalEnemy.Path.PathToEnemyStatus = NavMeshPathStatus.PathComplete;
                    if (condition == "under fire") b.BotOwner.Memory.IsUnderFire = true;
                    if (condition == "search destination") b.Search.PathFinder.TargetPlace = new();
                    if (condition == "shooting") b.BotOwner.ShootData.Shooting = true;
                    if (condition == "scav") b.Player = "scav";
                    released |= p.CheckStall(b, s, t, condition != "explicit fallback");
                }
                Check(released == (condition == "Samiy"), "native fallback or protected action: " + condition);
            }
            // Raid 504: SAIN reports PathComplete, but refuses search and a cover shift.
            foreach (string situation in new[]{ "iBDW", "no refusal", "new evidence", "accepted tactic", "in cover", "nearby", "held corner" })
            {
                var (p, b, s) = Setup();
                b.Decision.CurrentCombatDecision = ECombatDecision.SeekCover;
                b.Cover.CoverInUse = null;
                b.Mover.ActivePath = null;
                var enemy = b.GoalEnemy;
                enemy.Path.PathToEnemyStatus = NavMeshPathStatus.PathComplete;
                enemy.KnownPlaces.BotDistanceFromLastKnown = situation == "nearby" ? 12 : 136;
                if (situation == "in cover") b.Cover.CoverInUse = new() { BotInThisCover = true };
                if (situation == "held corner") { s.AngleWatch.Active = true; s.AngleWatch.Kind = "corner"; }
                var refusals = new Dictionary<string,string>{
                    [nameof(Tactic.Search)] = "search-native-refused:DontWantTo/ShallNotSearch/None",
                    [nameof(Tactic.Flank)] = "native-shift:cantShift"
                };
                if (situation != "no refusal") s.StalledCover.ObserveChoice(enemy, 0, false, refusals);
                refusals.Remove(nameof(Tactic.Search));
                for (int t = 0; t <= 90; t++)
                {
                    if (situation == "new evidence" && t == 55) enemy.KnownPlaces.TimeLastKnownUpdated = t;
                    if (t == 55) s.StalledCover.ObserveChoice(enemy, 0, situation == "accepted tactic", refusals);
                    Check(p.CheckStall(b, s, t) == (situation == "iBDW" && t == 90), "complete path: " + situation + " @" + t);
                }
            }
            foreach (var scenario in new[] { "bilitv_youzi", "finished path", "native wait", "advancing",
                "alternate action", "squad angle", "hold angle", "watched corner", "door", "paused path",
                "walking", "aiming", "hurt", "medical", "new search target", "new place", "partial", "COMET hold" })
            {
                var (p, b, s) = Setup();
                var e = b.GoalEnemy;
                b.Decision.CurrentCombatDecision = ECombatDecision.Search;
                b.CurrentAction = new SearchAction();
                b.Search.SearchActive = true;
                b.Search.SearchTarget = e;
                b.Search.PathFinder.TargetPlace = e.KnownPlaces.LastKnownPlace;
                b.Mover.ActivePath = null;
                e.Path.PathToEnemyStatus = NavMeshPathStatus.PathComplete;
                switch (scenario)
                {
                    case "finished path": b.Mover.ActivePath = new() { Status = EBotMoveStatus.Complete }; break;
                    case "native wait": b.Search.CurrentState = ESearchMove.Wait; break;
                    case "advancing": b.Search.CurrentState = ESearchMove.Advance; break;
                    case "alternate action": b.CurrentAction = new object(); break;
                    case "squad angle": b.Decision.CurrentSquadDecision = ESquadDecision.Overwatch; break;
                    case "hold angle": s.HoldAngle.Active = true; break;
                    case "watched corner": s.AngleWatch.Active = true; s.AngleWatch.Kind = "corner"; break;
                    case "door": s.Door.SessionPlan = "trap"; break;
                    case "paused path": b.Mover.ActivePath = new() { Status = EBotMoveStatus.Paused }; break;
                    case "walking": b.Mover.ActivePath = new() { Status = EBotMoveStatus.Moving }; break;
                    case "aiming": b.Aim.AimStatus = AimStatus.AimComplete; break;
                    case "hurt": b.Medical.TimeSinceShot = 1; break;
                    case "medical": b.Decision.CurrentSelfDecision = ESelfActionType.Heal; break;
                    case "new search target": b.Search.SearchTarget = new Enemy(); break;
                    case "new place": b.Search.PathFinder.TargetPlace = new Place(); break;
                    case "partial": e.Path.PathToEnemyStatus = NavMeshPathStatus.PathPartial; break;
                    case "COMET hold": s.ActiveLabel = "COMET:Hold"; break;
                }
                Check(p.Unstarted(s, e) == (scenario is "bilitv_youzi" or "finished path"),
                    "Reserve unstarted search: " + scenario);
            }

            foreach (var why in new[] { "door-mover-refused", "door-approach-timeout", "ambush-approach-timeout",
                "peek-native-open-refused", "clear-open-timeout", "recon-door-did-not-open",
                "move-stalled", "run-by-move-timeout", "step-move-stalled", "peek-return-no-path",
                "run-by-return-no-path", "entry-crossing-refused", "clear-native-move-refused", "clear-entry-recheck:clear-no-path" })
            {
                var (p, _, s) = Setup();
                s.Door.SessionDoor = "314";
                s.Door.SessionAt = 9.9f;
                p.FinishDoorPhase(s, "other", why);
                Check(s.Door.SessionDoor == "314", "another door cannot terminate the current session");
                p.FinishDoorPhase(s, "314", why);
                Time.time = 11;
                p.ReleaseSession(s, "native-decision-cleared");
                Check(s.Door.SessionDoor == "" && !s.Door.Cooldowns.CanUse("next", 39.999)
                    && s.Door.Cooldowns.CanUse("next", 40) && !s.Door.Cooldowns.CanUse("314", 69.999)
                    && s.Door.Cooldowns.CanUse("314", 70), "failed door survives later cleanup: " + why);
            }
            {
                var (p, _, s) = Setup();
                s.Door.SessionDoor = "314";
                foreach (var why in new[] { "door-incomplete-stack-route", "clear-no-interior-route",
                    "step-no-path", "peek-path-not-observed", "ambush-session-timeout", "door-third-party",
                    "clear-no-path", "clear-entry-recheck:clear-no-current-route" })
                    p.FinishDoorPhase(s, "314", why);
                foreach (var why in new[] { "peek-door-did-not-open", "clear-open-timeout", "recon-door-did-not-open" })
                    p.FinishDoorPhase(s, "314", why, open: true);
                Check(s.Door.SessionDoor == "314" && s.Door.Cooldowns.CanProbe(10),
                    "candidate skips, ownership changes and an already open door add no failure penalty");
            }
            foreach (var why in new[] { "support-move-stuck", "support-move-timeout", "support-move-refused", "resume-move-refused" })
            {
                var (p, _, s) = Setup();
                p.FinishDoorPhase(s, "314", why);
                Check(s.Door.Cooldowns.CanProbe(10), "stale callbacks without an owned session are ignored");
                p.FinishDoorPhase(s, "314", why, independent: true);
                Check(!s.Door.Cooldowns.CanProbe(39.999) && s.Door.Cooldowns.CanUse("next", 40)
                    && !s.Door.Cooldowns.CanUse("314", 69.999) && s.Door.Cooldowns.CanUse("314", 70),
                    "independently owned movement updates the participant's cooldown: " + why);
            }
            foreach (var plan in new[] { "peek", "clear", "trap" })
            {
                var (p, b, s) = Setup();
                s.Door.SessionAt = 9;
                s.Door.SessionDoor = "314";
                s.Door.SessionPlan = plan;
                s.Door.SessionEnemy = b.GoalEnemy.EnemyProfileId;
                Check(p.KeepSession(b, s), "same goal keeps each door plan");
                b.GoalEnemy = new Enemy { EnemyProfileId = "other" };
                Check(!p.KeepSession(b, s) && s.Door.SessionPlan.Length == 0,
                    "new goal ends the combat door session");
                Time.time = 11;
                p.ReleaseSession(s, "adapter-error");
                Check(!s.Door.Cooldowns.CanUse("314", 17.999) && s.Door.Cooldowns.CanUse("314", 18)
                    && s.Door.Cooldowns.CanUse("next", 13), "later cleanup cannot reset early timers");
            }
            foreach (var (why, next, underFire, shortRetry) in new[] {
                ("sain-request-not-applied", ECombatDecision.StandAndShoot, true, true),
                ("sain-priority:ShiftCover/None/None", ECombatDecision.ShiftCover, false, true),
                ("sain-priority:ShiftCover/None/None", ECombatDecision.ShiftCover, true, false),
                ("sain-request-not-applied", ECombatDecision.Search, false, false),
                ("handoff-native-priority", ECombatDecision.Search, false, false),
                ("storm-native-rush", ECombatDecision.Search, false, true),
                ("door-enemy-visible", ECombatDecision.Search, false, true),
                ("inactive-ghost-or-non-authority", ECombatDecision.StandAndShoot, false, false),
            })
            {
                var (p, b, s) = Setup();
                s.Door.SessionAt = 9;
                s.Door.SessionPlan = "clear";
                s.Door.SessionDoor = "314";
                b.Decision.CurrentCombatDecision = next;
                b.BotOwner.Memory.IsUnderFire = underFire;
                p.ReleaseSession(s, why);
                Check(s.Door.Cooldowns.CanUse("314", 18) == shortRetry
                    && s.Door.Cooldowns.CanUse("other", 13) == shortRetry, "actual release cause: " + why);
            }
            {
                var (p, b, _) = Setup();
                Check(p.CanResume(b), "hidden memory may take over an unclaimed visible contact");
                Check(!p.CanResume(b, new VisibleChoice { Decision = VisibleTactic.Cover }),
                    "an executable visible choice takes precedence over hidden memory");
                b.Decision.CurrentCombatDecision = ECombatDecision.ShootDistantEnemy;
                b.Decision.EnemyDecisions.FinishingDistantShot = true;
                Check(!p.CanResume(b), "SAIN retains its active distant shot");
                b.Decision.EnemyDecisions.FinishingDistantShot = false;
                Check(p.CanResume(b), "the old decision name cannot block an expired shot");
                foreach (ESuppressionState level in Enum.GetValues(typeof(ESuppressionState)))
                {
                    b.Suppression.CurrentState = level;
                    Check(p.CanResume(b) == (level <= ESuppressionState.Medium),
                        "visible fallback respects the source aggressive branch");
                }
            }
            {
                var (p, b, s) = Setup();
                p.SelectedDoor = true;
                s.Door.SessionPlan = "clear";
                Check(p.NativeFallback(b, false) == ECombatDecision.SeekCover, "unarmed native fallback stays native");
                s.Door.NativeFallback = true;
                Check(p.NativeFallback(b, true) == ECombatDecision.RushEnemy, "native rush wins before tactical door check");
                s.Door.NativeFallback = true;
                Check(p.NativeFallback(b, false) == ECombatDecision.Search && s.Handoff.Cleared
                    && s.RequestedFrame == Time.frameCount && !s.Door.NativeSelected, "native declined rush hands selected clear to SearchAction once");
                s.Door.SessionPlan = "trap";
                s.Door.NativeFallback = true;
                Check(p.NativeFallback(b, false) == ECombatDecision.Freeze && s.Decision == "Hold", "combat trap uses FreezeAction");
            }
            {
                var (p, b, s) = Setup();
                Api.Decisions.Sent.Clear();
                s.HiddenExecution.Refusals["Search"] = "partial";
                s.HiddenExecution.Refusals["Flank"] = "native-ended";
                p.Log(b, s, "hidden-none-runnable");
                Check(
                    p.diagnostics.Saved.Count == 1
                        && Api.Decisions.Sent.Count == 1
                        && p.diagnostics.Saved[0].Contains("native-ended")
                        && p.diagnostics.Saved[0].Contains("partial"),
                    "single diagnostic includes every refusal and reaches RR"
                );
                for (int i = 0; i < 29; i++)
                {
                    Time.time = 10 + i * .1f;
                    p.Log(b, s, "alternating-" + i);
                }
                Check(
                    p.diagnostics.Saved.Count == 1,
                    "changing refusal reasons cannot defeat three second throttle"
                );
                p.diagnostics.Quiet = true;
                Time.time = 13;
                p.Log(b, s, "quiet");
                Check(
                    p.diagnostics.Saved.Count == 1 && Api.Decisions.Sent.Count == 2,
                    "Quiet filters disk while preserving RR publication"
                );
                p.diagnostics.Fail = true;
                Time.time = 16;
                p.Log(b, s, "offline");
                Check(true, "diagnostic failure never escapes into gameplay");
            }
            {
                var (p, b, s) = Setup();
                foreach (
                    var reason in new[] { "dontWantTo", "suppressed", "cantShift", "native-ended" }
                )
                {
                    b.Decision.EnemyDecisions.Refusal = reason;
                    Check(
                        p.Can(b, s, Tactic.Flank) == "native-shift:" + reason,
                        "native ShiftCover refusal controls flank: " + reason
                    );
                }
                b.Decision.EnemyDecisions.Shift = true;
                Check(
                    p.Can(b, s, Tactic.Flank) == "" && b.Decision.EnemyDecisions.ShiftCalls == 5,
                    "native continuation accepted without another geometry veto"
                );
                b.Search.Decider.Allowed = false;
                b.Search.Decider.Reasons.PathCalcFailReason = "partial";
                Check(
                    p.Can(b, s, Tactic.Search).Contains("partial")
                        && b.GoalEnemy.Status.NumberOfSearchesStarted == 0,
                    "refused search not counted as a start"
                );
                b.Search.Decider.Allowed = true;
                Check(
                    p.Can(b, s, Tactic.Search) == ""
                        && b.GoalEnemy.Status.NumberOfSearchesStarted == 1,
                    "source start count incremented"
                );
                b.Decision.CurrentCombatDecision = ECombatDecision.Search;
                p.Can(b, s, Tactic.Search);
                Check(
                    b.GoalEnemy.Status.NumberOfSearchesStarted == 1,
                    "continuation not counted as new search"
                );
                Check(p.Can(b, s, Tactic.Push) == "", "source 35 percent/40m fallback allowed");
                p.NearbyDoor = true;
                Check(p.Can(b, s, Tactic.Push) == "zzap-push-not-through-door", "ordinary push cannot charge a strong enemy through a refused door");
                ZzapEnemyWeakness.Weakness = .5f;
                Check(p.Can(b, s, Tactic.Push) == "", "weakness threshold allows ordinary push");
                ZzapEnemyWeakness.Weakness = 0;
                b.Info.Personality = "Wreckless";
                Check(p.Can(b, s, Tactic.Push) == "", "reckless personality may rush past the door");
                b.Info.Personality = "Normal";
                p.SelectedDoor = true;
                Check(p.Can(b, s, Tactic.Push) == "", "selected combat door is taken before ordinary push");
                p.NearbyDoor = p.SelectedDoor = false;
                b.BotOwner.Ammo = .3499f;
                Check(p.Can(b, s, Tactic.Push) != "", "source ammo threshold");
                b.BotOwner.Ammo = .35f;
                b.Info.Personality = "Coward";
                Check(p.Can(b, s, Tactic.Push) != "", "Coward cannot bypass native rush refusal");
                b.Decision.EnemyDecisions.Rush = true;
                Check(p.Can(b, s, Tactic.Push) == "", "Coward can use accepted native rush");
                b.GoalEnemy.KnownPlaces.BotDistanceFromLastKnown = 2.49f;
                Check(
                    p.Can(b, s, Tactic.Push) == "zzap-push-nowhere",
                    "source straight-distance guard"
                );
            }
            {
                var (p, b, s) = Setup();
                p.OtherSees = true;
                Check(
                    p.Can(b, s, Tactic.Hold) == "zzap-hold-other-enemy",
                    "secondary threat blocks Hold"
                );
                p.OtherSees = false;
                Time.time = 13.99f;
                Check(p.Can(b, s, Tactic.Hold) != "", "four second source window retained");
                Time.time = 14;
                Check(p.Can(b, s, Tactic.Hold) == "", "window not renewed each tick");
                b.EnemyController.KnownEnemies.Add(
                    new() { Status = new() { ShotAtMeRecently = true } }
                );
                Check(
                    p.Can(b, s, Tactic.Hold) == "zzap-hold-under-fire",
                    "recent shots before native under-fire flag respected"
                );
                b.Cover.CoverPoints.Clear();
                Check(
                    p.Can(b, s, Tactic.FallBack) == "zzap-fallback-no-cover",
                    "native cover availability"
                );
            }
            foreach (
                var tactic in new[]
                {
                    Tactic.Hold,
                    Tactic.Search,
                    Tactic.Push,
                    Tactic.FallBack,
                    Tactic.Flank,
                    Tactic.Grenade,
                }
            )
            {
                var (p, b, s) = Setup();
                p.Keep(b, s, new() { Decision = tactic });
                b.Decision.CurrentCombatDecision = NativeAdapter.Map(tactic);
                Time.time = 11.99f;
                Check(
                    p.Keep(b, s, new()).Decision == (tactic == Tactic.Grenade ? null : tactic),
                    "keep source actions only"
                );
                Time.time = 12;
                Check(
                    p.Keep(b, s, new()).Decision == null,
                    "keep expires after exactly two seconds, no sliding deadline"
                );
            }
            {
                var (p, b, s) = Setup();
                p.Keep(b, s, new() { Decision = Tactic.Flank });
                b.Decision.CurrentCombatDecision = ECombatDecision.ShiftCover;
                b.GoalEnemy = new() { RealDistance = 16 };
                Check(
                    p.Keep(b, s, new()).Decision == Tactic.Flank,
                    "unseen far target swap can retain source action"
                );
                b.GoalEnemy.RealDistance = 15;
                Check(p.Keep(b, s, new()).Decision == null, "near target swap does not retain");
                b.GoalEnemy.RealDistance = 30;
                b.Medical.TimeSinceShot = 1;
                Check(
                    p.Keep(b, s, new()).Decision == null,
                    "being shot interrupts keep immediately"
                );
            }
            {
                var (p, b, s) = Setup();
                b.Decision.CurrentCombatDecision = ECombatDecision.Search;
                p.Watch(b, s);
                Time.time = 16;
                p.Watch(b, s);
                Check(
                    b.GoalEnemy.KnownPlaces.LastKnownPlace.HasArrivedPersonal
                        && p.Events.Contains("zzap-move-stalled-Search"),
                    "source stalled search marks visited with diagnostic"
                );
                Check(
                    p.Can(b, s, Tactic.Search) == "zzap-search-stalled"
                        && p.Can(b, s, Tactic.Push) == "zzap-push-nowhere",
                    "source watchdog gates both moving stances"
                );
            }
            {
                var (p, b, s) = Setup();
                Check(p.Quiet(b) && !p.Walk(b), "quiet audio fallback walks");
                var r = new WantSearchReasonsStruct
                {
                    NotWantToSearchReason = ENotWantToSearchReason.WontSearchFromAudio,
                };
                b.Search.Decider.StartAllowed = false;
                Check(
                    !p.Audio(b, ref r)
                        && r.NotWantToSearchReason == ENotWantToSearchReason.CantStart
                        && b.Search.Decider.WantCalls == 0,
                    "quiet fallback cannot bypass native heavy suppression"
                );
                r.NotWantToSearchReason = ENotWantToSearchReason.WontSearchFromAudio;
                b.Search.Decider.StartAllowed = true;
                Check(
                    p.Audio(b, ref r) && r.NotWantToSearchReason == ENotWantToSearchReason.None,
                    "quiet resumes native remaining checks"
                );
                r.NotWantToSearchReason = ENotWantToSearchReason.Arrived;
                int calls = b.Search.Decider.StartCalls;
                Check(
                    !p.Audio(b, ref r) && b.Search.Decider.StartCalls == calls,
                    "visited contact refusal not overridden"
                );
                Check(
                    p.Continue(b, true, out var cr)
                        && cr == EWantToSearchReason.ContinueSearch_EnemyNotHeard
                        && p.Continue(b, false, out cr)
                        && cr == EWantToSearchReason.NewSearch_EnemyNotHeard,
                    "quiet source begin and continuation reasons"
                );
            }
            foreach (
                string scope in new[]
                {
                    "solo",
                    "fika-host",
                    "fika-client",
                    "ghost",
                    "disabled",
                    "unsupported",
                    "inactive",
                    "ended",
                    "no-world",
                    "own-squad",
                }
            )
            {
                var (p, b, s) = Setup();
                switch (scope)
                {
                    case "fika-client":
                        p.Authority = false;
                        break;
                    case "ghost":
                        p.IsGhost = true;
                        break;
                    case "disabled":
                        p.config.Enabled = false;
                        break;
                    case "unsupported":
                        b.Supported = false;
                        break;
                    case "inactive":
                        b.BotActive = false;
                        break;
                    case "ended":
                        b.GameEnding = true;
                        break;
                    case "no-world":
                        p.world = null;
                        break;
                    case "own-squad":
                        ContactSafety.Allowed = false;
                        break;
                }
                bool allowed = scope is "solo" or "fika-host";
                b.Cover.CoverPoints.Clear();
                b.GoalEnemy.Path.PathToEnemyStatus = NavMeshPathStatus.PathInvalid;
                Check((p.DefaultCover(b) == ECombatDecision.Freeze) == allowed, "default cover authority/lifetime: " + scope);
                b.GoalEnemy.Path.PathToEnemyStatus = NavMeshPathStatus.PathPartial;
                b.Position = new(8, 0, 0);
                b.Search.PathFinder.TargetPlace = b.GoalEnemy.KnownPlaces.LastKnownPlace;
                Check(p.Quiet(b) == allowed, "quiet search authority/lifetime scope: " + scope);
                p.Partial(b);
                Check(
                    (b.GoalEnemy.KnownPlaces.Searched == 1) == allowed,
                    "partial completion authority/lifetime scope: " + scope
                );
            }
            foreach (
                string guard in new[]
                {
                    "complete",
                    "invalid",
                    "no-corners",
                    "far",
                    "new-place",
                    "visited",
                    "valid",
                }
            )
            {
                var (p, b, s) = Setup();
                b.GoalEnemy.Path.PathToEnemyStatus = NavMeshPathStatus.PathPartial;
                b.Position = new(8, 0, 0);
                b.Search.PathFinder.TargetPlace = b.GoalEnemy.KnownPlaces.LastKnownPlace;
                switch (guard)
                {
                    case "complete":
                        b.GoalEnemy.Path.PathToEnemyStatus = NavMeshPathStatus.PathComplete;
                        break;
                    case "invalid":
                        b.GoalEnemy.Path.PathToEnemyStatus = NavMeshPathStatus.PathInvalid;
                        break;
                    case "no-corners":
                        b.GoalEnemy.Path.PathCornerCount = 0;
                        break;
                    case "far":
                        b.Position = new(7.99f, 0, 0);
                        break;
                    case "new-place":
                        b.GoalEnemy.KnownPlaces.LastKnownPlace = new();
                        break;
                    case "visited":
                        b.GoalEnemy.KnownPlaces.LastKnownPlace.HasArrivedSquad = true;
                        break;
                }
                p.Partial(b);
                Check(
                    b.Search.PathFinder.Resets == (guard == "valid" ? 1 : 0),
                    "source partial-end guard: " + guard
                );
                if (guard == "valid")
                    Check(
                        p.Events.Contains("zzap-search-partial-end-reached"),
                        "partial completion observable"
                    );
            }
            Console.WriteLine(
                $"Hidden execution/search production adapters: {checks} checks passed."
            );
        }
    }
}
