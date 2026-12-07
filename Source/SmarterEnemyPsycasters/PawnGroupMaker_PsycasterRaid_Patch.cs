using HarmonyLib;
using RimWorld;
using VanillaPsycastsExpanded;
using Verse;

namespace SmarterEnemyPsycasters
{
    /// <summary>
    /// VPE's psycaster raid strategy forces the first pawn of the raid to be a psycaster
    /// (RaidStrategyWorker_ImmediateAttack_Psycasters.CanUsePawnGenOption), but VPE only filters groups the other way
    /// (its psycaster groups are refused to other strategies). The faction's normal Combat groups stay selectable
    /// for a psycaster raid: when one of them is picked, no option is allowed, the raid generates no pawn
    /// and IncidentWorker_Raid fails silently (nothing spawns, no letter, no error).
    /// For a tribe, only 70 of 295 group commonality has psycasters, so about 3 psycaster raids in 4 failed.
    /// Fix: a psycaster raid only uses groups containing a psycaster pawnkind (same test as VPE's strategy).
    /// </summary>
    [HarmonyPatch(typeof(PawnGroupMaker), nameof(PawnGroupMaker.CanGenerateFrom))]
    public static class PawnGroupMaker_PsycasterRaid_Patch
    {
        public static void Postfix(ref bool __result, PawnGroupMaker __instance, PawnGroupMakerParms parms)
        {
            if (!__result || !(parms.raidStrategy?.Worker is RaidStrategyWorker_ImmediateAttack_Psycasters))
            {
                return;
            }
            __result = __instance.options != null
                && __instance.options.Any(o => o.kind.HasModExtension<PawnKindAbilityExtension_Psycasts>());
        }
    }
}
