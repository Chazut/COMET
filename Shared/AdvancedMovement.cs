using System;

namespace Comet.Core;

// Optional bot slides and dives through Sage's Advanced Movement
// (com.sage.advancedmovement, All Rights Reserved). Nothing of that mod is copied,
// changed or shipped: when it is installed, its own body clips are played on the
// bot through the same calls its Fika add-on uses for other players, and the bot's
// movement is COMET's code. Without the mod none of this runs. Off by default:
// the mod's author has to agree to this use for COMET before it is turned on.
public sealed class AdvancedMovementConfig
{
    public bool Enabled { get; set; }

    // Grenade it can't outrun: dive away (straight ahead of the body, open lane,
    // room to lie down) instead of dropping prone.
    public bool GrenadeDive { get; set; } = true;
    public double GrenadeDiveChance { get; set; } = 60;

    // Sprinting to cover under fire or in sight: slide the last 3-5.5 m in.
    public bool CoverSlide { get; set; } = true;
    public double CoverSlideChance { get; set; } = 30;

    // Rushing personalities slide at the enemy they just saw (5.5-12 m), hip fire.
    public bool RushSlide { get; set; } = true;
    public double RushSlideChance { get; set; } = 35;

    // At a rush jump moment: slide instead of the jump, aiming at the enemy.
    public bool SprintSlideShot { get; set; } = true;
    public double SprintSlideShotChance { get; set; } = 40;

    // Running away under fire: slide on the way, alternating sides.
    public bool RetreatSlide { get; set; } = true;
    public double RetreatSlideChance { get; set; } = 35;

    // Badly hurt or hit several times in 2 s while running: dive out of sight.
    public bool DesperateDive { get; set; } = true;
    public double DesperateDiveChance { get; set; } = 50;
    public double DesperateDiveHits { get; set; } = 3;

    // Seconds before the same bot may slide or dive again.
    public double CooldownSeconds { get; set; } = 12;

    // Shots fired while sliding or diving leave the muzzle, not the chest-high aim point.
    public bool MovingShotFix { get; set; } = true;

    // Every move whose conditions are met (chances ignored). Testing only.
    public bool TestModeAlways { get; set; }

    // One BepInEx log line per started/finished/skipped move.
    public bool Log { get; set; }

    public void Validate()
    {
        CometConfig.Range(GrenadeDiveChance, 0, 100, nameof(GrenadeDiveChance));
        CometConfig.Range(CoverSlideChance, 0, 100, nameof(CoverSlideChance));
        CometConfig.Range(RushSlideChance, 0, 100, nameof(RushSlideChance));
        CometConfig.Range(SprintSlideShotChance, 0, 100, nameof(SprintSlideShotChance));
        CometConfig.Range(RetreatSlideChance, 0, 100, nameof(RetreatSlideChance));
        CometConfig.Range(DesperateDiveChance, 0, 100, nameof(DesperateDiveChance));
        CometConfig.Range(DesperateDiveHits, 1, 10, nameof(DesperateDiveHits));
        CometConfig.Range(CooldownSeconds, 0, 120, nameof(CooldownSeconds));
    }
}
