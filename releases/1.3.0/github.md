# COMET 1.3.0 | Knowing when to walk away

This is the final standalone COMET release. I'll be porting its features into SAIN.

## Choosing which fights to take

- **Let an enemy pass.** A PMC can hold fire when an enemy hasn't noticed them. Rats and Cowards may even let an unaware scav walk by with little loot at stake.
- **Protect the haul.** Valuable loot, injuries and a planned extraction all make avoiding a fight more likely. A bot can still return fire under pressure.
- **Loot thresholds by personality.** The defaults range from 250,000 RUB for a Timmy to 2 million for a GigaChad. You can set each personality's threshold in the web editor.
- **Losing squadmates.** A PMC can break contact after an ally dies. A Rat left alone after both teammates go down is more likely to leave than a Chad.
- **Outnumbered.** A PMC can withdraw when known enemies outnumber the PMC and its nearby squadmates.
- **Running low on ammo.** A PMC can reconsider a fight when it's running out of rounds it can actually fire.
- **Badly hurt.** A seriously wounded PMC can fall back if it lacks the right medicine.
- **Withdrawal settings.** Tune the odds by personality, the ammo threshold and time spent in cover. Squad losses, enemy numbers and supply problems have separate toggles.

## Combat and medicine

- **Surprised by a distant shot.** A PMC hit by an unseen shooter favors cover. If it already sees the shooter, it can return fire normally. The default distance is 80 m and can be changed in the web editor.
- **Indoor weapon choice.** A PMC carrying a bolt-action and an assault rifle favors the assault rifle indoors if it has at least 10 usable rounds. It counts rounds in the gun, compatible magazines and loose ammo it can load.
- **Stalled searches.** PMCs can give up a search that never gets underway. Deliberately holding an angle still works.
- **Repeated first aid.** Fixed PMCs wrapping the same wound over and over near full health. They can still continue treatment when needed.
- **Choosing a bleed treatment.** Bots account for the points a medkit spends restoring HP first. If it would run dry before stopping the bleed, they can choose a suitable bandage or other treatment.

## Replays

These events are available with **Essential replay data** on and **Extended replay data** off.

- **Door entries.** See when bots stack up, kick a door, throw a grenade into a room or cross the threshold.
- **Door support and feints.** Replays record who watches an entrance, holds a door angle or fakes a grenade, heal or stim.
- **Combat movement.** Replays show quiet approaches, pauses to fire, corner chases and moves to fresh cover.
- **Movement under fire.** See when a bot lowers its sights while moving or keeps its eyes on a threat while heading for cover.
- **Squad actions.** Replays record shots from crossfire positions, flank attacks and bots holding back from an assault.
- **Friendly firing lanes.** See when a bot waits for a teammate's firing lane to clear or steps out of the way.
- **Search outcomes.** See when a bot investigates after a sound goes quiet or gives up an empty search.
- **Breaking contact.** Replay viewers can show why a PMC withdrew alongside what it did next, including a zigzag on the way to cover.

## Performance

- **Raid startup.** COMET prepares less diagnostic code when Extended is off. Common first-contact work is still prepared before combat.
- **Contact tracking.** COMET tracks changes in visibility and skips repeated work on unchanged contacts.
- **Medical checks.** Bots reuse the same injury check when comparing kits. Idle bots do less medical work.
- **Doors and weapon switches.** COMET skips idle door checks and unnecessary checks when the main weapon is already selected.
- **Replay recording.** Aim-down-sights and combat outcome events are encoded only when needed.
