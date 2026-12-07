using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace SmarterEnemyPsycasters
{
    /// <summary>
    /// Psycast AI of non-player pawns (see AICasterUtility): when the pawn decides to fight,
    /// cast a whitelisted spell if one is worth it, otherwise keep spell casters at range.
    /// </summary>
    [HarmonyPatch(typeof(JobGiver_AIFightEnemy), "TryGiveJob")]
    public static class JobGiver_AIFightEnemy_TryGiveJob_Patch
    {
        public static void Postfix(Pawn pawn, ref Job __result)
        {
            // Only when the AI actually wants to fight
            if (__result == null)
            {
                return;
            }
            Thing enemy = pawn.mindState?.enemyTarget;
            if (enemy == null || !enemy.Spawned || enemy.Map != pawn.Map)
            {
                return;
            }
            AICasterUtility.CasterState state = AICasterUtility.GetState(pawn);
            if (state == null)
            {
                return;
            }

            // Caught in melee while keeping its distance: teleport away (shadowskip...)
            Job escape = AICasterUtility.TryGetEscapeJob(pawn, enemy, state);
            if (escape != null)
            {
                __result = escape;
                return;
            }

            Job job = AICasterUtility.TryGetCastJob(pawn, enemy, state) ?? AICasterUtility.TryGetStanceJob(pawn, enemy, state);
            if (job != null)
            {
                __result = job;
            }
            // Skip instead of walking to cover / to a shooting position
            Job travel = AICasterUtility.TryGetTravelJob(pawn, __result, state);
            if (travel != null)
            {
                __result = travel;
                return;
            }
            if (job != null)
            {
                return;
            }
            // Re-evaluate often enough to cast spells on time (vanilla waits up to ~9 s in cover)
            if (__result.def == JobDefOf.Wait_Combat || __result.def == JobDefOf.Goto || __result.def == JobDefOf.AttackMelee)
            {
                if (__result.expiryInterval <= 0 || __result.expiryInterval > AICasterUtility.MaxJobExpiryTicks)
                {
                    __result.expiryInterval = AICasterUtility.MaxJobExpiryTicks;
                }
                __result.checkOverrideOnExpire = true;
            }
        }
    }
}
