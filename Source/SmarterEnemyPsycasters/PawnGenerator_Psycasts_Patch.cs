using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using VanillaPsycastsExpanded;
using VEF.Abilities;
using Verse;
using AbilityDef = VEF.Abilities.AbilityDef;

namespace SmarterEnemyPsycasters
{
    /// <summary>Psycasts guaranteed to a pawnkind's casters, if the path of the psycast is unlocked (gene active).</summary>
    public class PawnKindExtension_AICaster : DefModExtension
    {
        public List<AbilityDef> guaranteedAbilities = new List<AbilityDef>();
    }

    /// <summary>
    /// After VPE gives random psycasts to a generated non-player psycaster:
    /// - gives the pawnkind's guaranteed psycasts (PawnKindExtension_AICaster), with their prerequisites;
    /// - makes sure the pawn has at least one psycast the AI can use (AbilityExtension_AICast):
    ///   otherwise gives the lowest level one of its paths, with its prerequisites.
    /// </summary>
    [HarmonyPatch(typeof(PawnGenerator), "GenerateNewPawnInternal")]
    [HarmonyAfter("OskarPotocki.VanillaPsycastsExpanded")]
    public static class PawnGenerator_Psycasts_Patch
    {
        private const int DefaultMaxLevel = 3;

        public static void Postfix(Pawn __result)
        {
            if (__result == null || (__result.Faction != null && __result.Faction.IsPlayer))
            {
                return;
            }
            Hediff_PsycastAbilities psycasts = __result.Psycasts();
            if (psycasts == null || psycasts.unlockedPaths.NullOrEmpty())
            {
                return;
            }
            CompAbilities comp = __result.GetComp<CompAbilities>();
            if (comp == null)
            {
                return;
            }

            PawnKindExtension_AICaster kindExt = __result.kindDef?.GetModExtension<PawnKindExtension_AICaster>();
            if (kindExt != null)
            {
                foreach (AbilityDef def in kindExt.guaranteedAbilities)
                {
                    AbilityExtension_Psycast psycast = def.GetModExtension<AbilityExtension_Psycast>();
                    if (psycast != null && psycasts.unlockedPaths.Contains(psycast.path))
                    {
                        GiveWithPrerequisites(def, comp, psycasts);
                    }
                }
            }

            if (comp.LearnedAbilities.Any(a => a.def.HasModExtension<AbilityExtension_AICast>()))
            {
                return;
            }
            List<AbilityDef> candidates = new List<AbilityDef>();
            int bestLevel = int.MaxValue;
            foreach (PsycasterPathDef path in psycasts.unlockedPaths)
            {
                int maxLevel = MaxLevel(__result.kindDef, path);
                foreach (AbilityDef def in path.abilities)
                {
                    AbilityExtension_Psycast psycast = def.GetModExtension<AbilityExtension_Psycast>();
                    if (psycast == null || psycast.level > maxLevel || !def.HasModExtension<AbilityExtension_AICast>())
                    {
                        continue;
                    }
                    if (psycast.level < bestLevel)
                    {
                        bestLevel = psycast.level;
                        candidates.Clear();
                    }
                    if (psycast.level == bestLevel)
                    {
                        candidates.Add(def);
                    }
                }
            }
            if (candidates.TryRandomElement(out AbilityDef chosen))
            {
                GiveWithPrerequisites(chosen, comp, psycasts);
            }
        }

        /// <summary>Highest psycast level the pawnkind gives in this path (VPE: unlockedAbilityLevelRange, max excluded).</summary>
        private static int MaxLevel(PawnKindDef kind, PsycasterPathDef path)
        {
            PawnKindAbilityExtension_Psycasts ext = kind?.GetModExtension<PawnKindAbilityExtension_Psycasts>();
            if (ext?.unlockedPaths != null)
            {
                foreach (PathUnlockData data in ext.unlockedPaths)
                {
                    if (data.path == path)
                    {
                        return data.unlockedAbilityLevelRange.max - 1;
                    }
                }
            }
            return DefaultMaxLevel;
        }

        /// <summary>
        /// Gives the psycast and, if none of its prerequisites is learned, the lowest level prerequisite (recursively).
        /// Each new psycast costs a psylink level, like in VPE's generation.
        /// </summary>
        private static void GiveWithPrerequisites(AbilityDef def, CompAbilities comp, Hediff_PsycastAbilities psycasts, int depth = 0)
        {
            if (comp.HasAbility(def) || depth > 10)
            {
                return;
            }
            AbilityExtension_Psycast psycast = def.GetModExtension<AbilityExtension_Psycast>();
            if (psycast != null && !psycast.prerequisites.NullOrEmpty() && !psycast.prerequisites.Any(comp.HasAbility))
            {
                AbilityDef prerequisite = psycast.prerequisites
                    .OrderBy(p => p.GetModExtension<AbilityExtension_Psycast>()?.level ?? 0)
                    .First();
                GiveWithPrerequisites(prerequisite, comp, psycasts, depth + 1);
            }
            comp.GiveAbility(def);
            psycasts.ChangeLevel(1, sendLetter: false);
            psycasts.points--;
        }
    }
}
