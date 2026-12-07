using HarmonyLib;
using RimWorld;
using VanillaPsycastsExpanded.Harmonist;
using Verse;
using Verse.AI;

namespace SmarterEnemyPsycasters
{
    /// <summary>
    /// Mind control cast by a pawn the AI controls (any non-player caster), on anyone.
    /// VPE switches the target's faction, which has many side effects on a colonist (work priorities, medical care,
    /// allowed areas and surgery bills reset, ideoligion role and slave status lost, mechanitor's mechs switching
    /// sides, possible game over), and leaves a non-player target without lord (it wanders instead of fighting).
    /// Instead, the target keeps its faction and gets the SEP_MindControlled mental state: it can't be controlled
    /// (by the player or its lord) and attacks the members of its own faction.
    /// Mind control cast by the player keeps VPE's behaviour (the target joins the player).
    /// The mental state ends with the mind control hediff, and the hediff ends with the mental state (downed...).
    /// Not hostile to anyone: turrets, colonists and raiders don't target them automatically.
    /// </summary>
    public static class MindControlUtility
    {
        private static MentalStateDef mentalState;

        /// <summary>The mental state is ending and removing the hediff: don't end it again.</summary>
        public static bool ending;

        public static MentalStateDef MentalState => mentalState ?? (mentalState = DefDatabase<MentalStateDef>.GetNamed("SEP_MindControlled"));

        public static bool ControlledByAI(HediffComp_MindControl comp)
        {
            Pawn caster = comp.ability?.pawn;
            return caster != null && comp.Pawn != null && (caster.Faction == null || !caster.Faction.IsPlayer);
        }

        public static bool IsMindControlled(Pawn pawn)
        {
            return pawn.MentalStateDef == MentalState;
        }

        /// <summary>Ends the mental state of a pawn whose mind control hediff is gone.</summary>
        public static void EndMentalState(Pawn pawn)
        {
            if (pawn != null && !ending && IsMindControlled(pawn))
            {
                pawn.MentalState.RecoverFromState();
            }
        }
    }

    [HarmonyPatch(typeof(HediffComp_MindControl), nameof(HediffComp_MindControl.CompPostPostAdd))]
    public static class HediffComp_MindControl_CompPostPostAdd_Patch
    {
        public static bool Prefix(HediffComp_MindControl __instance)
        {
            if (!MindControlUtility.ControlledByAI(__instance))
            {
                return true;
            }
            Pawn pawn = __instance.Pawn;
            if (pawn.Spawned && !pawn.Downed && !pawn.Dead)
            {
                pawn.mindState.mentalStateHandler.TryStartMentalState(MindControlUtility.MentalState, forced: true, forceWake: true);
            }
            // No faction change
            return false;
        }
    }

    [HarmonyPatch(typeof(HediffComp_MindControl), nameof(HediffComp_MindControl.CompPostPostRemoved))]
    public static class HediffComp_MindControl_CompPostPostRemoved_Patch
    {
        private static readonly AccessTools.FieldRef<HediffComp_MindControl, Faction> oldFaction =
            AccessTools.FieldRefAccess<HediffComp_MindControl, Faction>("oldFaction");

        public static bool Prefix(HediffComp_MindControl __instance)
        {
            // Our mind control never stored a faction to restore
            if (oldFaction(__instance) != null)
            {
                return true;
            }
            MindControlUtility.EndMentalState(__instance.Pawn);
            return false;
        }
    }

    /// <summary>Mental state of a pawn mind controlled by an AI caster. Never ends by itself.</summary>
    public class MentalState_SEPMindControlled : MentalState
    {
        public override RandomSocialMode SocialModeMax()
        {
            return RandomSocialMode.Off;
        }

        public override void PostEnd()
        {
            base.PostEnd();
            // Ended early (downed...): end the mind control too
            Hediff hediff = pawn.health?.hediffSet?.hediffs.Find(h => h.TryGetComp<HediffComp_MindControl>() != null);
            if (hediff != null)
            {
                MindControlUtility.ending = true;
                try
                {
                    pawn.health.RemoveHediff(hediff);
                }
                finally
                {
                    MindControlUtility.ending = false;
                }
            }
        }
    }

    /// <summary>
    /// Mind controlled pawn: shoots the closest member of its own faction in range if it can,
    /// otherwise attacks the closest one in melee.
    /// </summary>
    public class JobGiver_SEPMindControlled : ThinkNode_JobGiver
    {
        private const float MaxSearchDistance = 40f;
        private const int JobExpiryTicks = 120;

        protected override Job TryGiveJob(Pawn pawn)
        {
            Faction faction = pawn.Faction;
            if (faction == null || !pawn.Spawned)
            {
                return null;
            }
            Pawn target = (Pawn)GenClosest.ClosestThingReachable(pawn.Position, pawn.Map, ThingRequest.ForGroup(ThingRequestGroup.Pawn),
                PathEndMode.Touch, TraverseParms.For(pawn), MaxSearchDistance,
                t => t is Pawn p && p != pawn && p.Faction == faction && !p.Downed && !p.Dead && !MindControlUtility.IsMindControlled(p)
                    && (p.RaceProps.Humanlike || p.RaceProps.IsMechanoid));
            if (target == null)
            {
                return null;
            }
            Verb verb = pawn.TryGetAttackVerb(target, allowManualCastWeapons: false);
            if (verb != null && !verb.IsMeleeAttack && verb.CanHitTarget(target))
            {
                Job shoot = JobMaker.MakeJob(JobDefOf.AttackStatic, target);
                shoot.endIfCantShootTargetFromCurPos = true;
                shoot.expiryInterval = JobExpiryTicks;
                shoot.checkOverrideOnExpire = true;
                return shoot;
            }
            Job melee = JobMaker.MakeJob(JobDefOf.AttackMelee, target);
            melee.expiryInterval = JobExpiryTicks;
            melee.checkOverrideOnExpire = true;
            melee.killIncappedTarget = false;
            return melee;
        }
    }
}

namespace SmarterEnemyPsycasters
{
    /// <summary>
    /// Snap Out! (weilbyte.snapout): allies can't "calm down" a mind controlled pawn (it would end the mind control,
    /// and Combat Extended's tactical jobs then conflict with the calm down reservation). Only applied when Snap Out! is loaded.
    /// </summary>
    [HarmonyPatch]
    public static class SnapOut_WorkGiver_CalmPawnDown_Patch
    {
        private static System.Type WorkGiverType => AccessTools.TypeByName("SnapOut.WorkGiver_CalmPawnDown");

        public static bool Prepare()
        {
            return WorkGiverType != null;
        }

        public static System.Reflection.MethodBase TargetMethod()
        {
            return AccessTools.Method(WorkGiverType, "JobOnThing");
        }

        public static bool Prefix(Thing targetThing, ref Job __result)
        {
            if (targetThing is Pawn pawn && MindControlUtility.IsMindControlled(pawn))
            {
                __result = null;
                return false;
            }
            return true;
        }
    }
}
