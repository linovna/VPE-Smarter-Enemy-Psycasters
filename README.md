# VPE – Smarter Enemy Psycasters

A RimWorld mod (1.6 and 1.7), add-on for
[Vanilla Psycasts Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=2842502659),
that gives enemy psycasters a real combat AI.

Without it, enemy casters use the generic ability AI of Vanilla Expanded Framework: it only fires
single-target spells at the pawn they are already fighting, and it can pick spells that are useless
in combat or that hit their own allies. This mod replaces that AI for every non-player psycaster.
The player's own pawns and autocast settings are not touched.

## Features

- **Whitelisted spells only**: enemies cast only the 33 combat psycasts listed in
  [`Patches/VPE_AICast.xml`](Patches/VPE_AICast.xml), never utility spells or spells that would
  put them in a coma. Psychic spells are never cast on psychically deaf targets.
- **Decision order**: support an ally that needs it (Painblock, Overshield, Focus), then close
  the gap or attack, then self buffs. Area spells check how many enemies and allies stand in the
  blast; cones and rays check the line of fire; long-lasting areas (Cold Zone) are not recast on
  the same spot; Chaos Skip throws each entrenched enemy out of cover once per caster.
- **Stance by weapon**: casters with a psyfocus staff, or unarmed, keep their distance and only
  fight in melee when an enemy gets close. Casters with another melee weapon, and Warlords, fight
  in melee and leap or skip to their target. Casters with a gun shoot like regular raiders and
  cast when they can. Casters who know Skip or Shadowskip teleport to cover instead of walking
  there, and teleport away when caught in melee.
- **At least one usable spell**: every enemy psycaster spawns with at least one combat psycast
  the AI can use, with its prerequisites. Some pawn kinds get guaranteed spells (Focus for
  Protectors).
- **Psycaster raid fix**: Vanilla Psycasts Expanded could pick a group without any caster for a
  psycaster raid, and the raid then failed silently (about 3 tribal raids in 4). Psycaster raids
  now only use groups that contain a caster. Tribal Wildspeakers no longer join raids.
- **Mind control by enemies**: a pawn mind controlled by an enemy keeps its faction and attacks
  its own allies until the effect ends. A colonist comes back with its work priorities, allowed
  areas, bills and role intact. Mind control cast by the player still works as in Vanilla
  Psycasts Expanded.

## Compatibility

- **Vanilla Factions Expanded – Empire** (optional): deserter Nightstalkers (Eclipse, Darkvision,
  Shadowskip) and Harmonists (Mind Control, Luck Transfer, Heat Focus) are supported, through
  [`ModPatches/`](ModPatches), loaded only when that mod is active.
- **Vanilla Psycasts Expanded – Biotech Integration**: use it with
  [VPE – Biotech Integration Tweaks](https://steamcommunity.com/sharedfiles/filedetails/?id=3559207907),
  otherwise some enemy casters can spawn without the gene needed for their psycasts.
- **Snap Out!**: colonists don't try to calm down a mind controlled pawn.
- Loads without errors without Royalty or Vanilla Factions Expanded – Empire.

## Code

C# targeting .NET Framework 4.8, patched into the game with Harmony and built against the
RimWorld 1.6 reference assemblies (`Krafs.Rimworld.Ref`), so the same DLL runs on 1.6 and 1.7.
The project is in [`Source/SmarterEnemyPsycasters/`](Source/SmarterEnemyPsycasters); it
references the Vanilla Expanded Framework and Vanilla Psycasts Expanded assemblies from the Steam
Workshop folder (`WorkshopDir` in the `.csproj`).

| File | Role |
|---|---|
| `AICasterUtility.cs` | the AI: caster state, cast decision, stance, teleport to cover and escape |
| `AICastWorkers.cs` | one worker per kind of spell (attack, support, mobility, self buff) and for special cases (Chaos Skip, Eclipse, Luck Transfer, Mind Control) |
| `AbilityExtension_AICast.cs` | the XML extension that whitelists a psycast and sets its conditions |
| `AICastContext.cs`, `AICastMemory.cs` | data shared by one decision; areas already covered |
| `JobGiver_AIFightEnemy_TryGiveJob_Patch.cs` | hooks the AI into the vanilla fight job giver |
| `Ability_AutoCast_Patch.cs` | turns off the framework's AI for non-player psycasts |
| `PawnGenerator_Psycasts_Patch.cs` | guaranteed and fallback psycasts at pawn generation |
| `PawnGroupMaker_PsycasterRaid_Patch.cs` | psycaster raid fix |
| `MindControl_Patches.cs` | mind control by enemies as a mental state |

The AI is data-driven: each psycast gets an `AbilityExtension_AICast` in XML with a role
(offensive, support, mobility, self buff) and conditions (range, friendly fire radius, minimum
number of enemies hit, target already affected, neural heat…). Adding a spell to the AI, or
tuning one, is an XML patch; the options are documented at the top of
[`Patches/VPE_AICast.xml`](Patches/VPE_AICast.xml).

## Dependencies

- [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077)
- [Vanilla Expanded Framework](https://steamcommunity.com/sharedfiles/filedetails/?id=2023507013)
- [Vanilla Psycasts Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=2842502659)

In-game test checklist (in French): [`todo.txt`](todo.txt).
