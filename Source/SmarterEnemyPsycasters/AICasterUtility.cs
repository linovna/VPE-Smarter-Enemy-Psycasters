using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RimWorld;
using RimWorld.Planet;
using VanillaPsycastsExpanded;
using VEF.Abilities;
using Verse;
using Verse.AI;
using Ability = VEF.Abilities.Ability;

namespace SmarterEnemyPsycasters
{
    /// <summary>
    /// Psycast AI of non-player pawns. Replaces VEF's AI (which only shoots single-target spells at the current enemy):
    /// only abilities whitelisted with AbilityExtension_AICast are cast, with this order:
    /// 1. support an ally that needs it, 2. gap closer or attack, 3. self buffs.
    /// Casters that rely on spells (no ranged weapon, not a melee path) keep their distance between casts.
    /// </summary>
    public static class AICasterUtility
    {
        /// <summary>Minimum delay between two casts of the same pawn.</summary>
        public const int CastGapTicks = 120;

        /// <summary>Delay before re-evaluating after finding nothing to cast.</summary>
        public const int EvalIntervalTicks = 60;

        /// <summary>Jobs of AI casters are re-evaluated at least this often, so that spells are cast on time.</summary>
        public const int MaxJobExpiryTicks = 240;

        /// <summary>Enemy closer than this: spell casters fight in melee.</summary>
        public const float MeleeDistance = 4.5f;

        /// <summary>Psyfocus kept for useful spells when deciding to cast a buff.</summary>
        public const float BuffPsyfocusReserve = 0.3f;

        /// <summary>Spells with a longer range (cold zone) are positioned for at this range.</summary>
        public const float MaxPositioningRange = 30f;

        /// <summary>How long a caster keeps positioning for the same planned spell.</summary>
        public const int PlanDurationTicks = 600;

        /// <summary>
        /// When the current target can't be hit (ally next to it...), a caster may move at most this far
        /// to get in range of another enemy.
        /// </summary>
        public const float FallbackMoveDistance = 8f;

        /// <summary>Support-only casters only keep their distance for support spells with at least this range.</summary>
        public const float MinSupportPositioningRange = 10f;

        public class CasterState
        {
            public int learnedCount = -1;
            public readonly List<Ability> support = new List<Ability>();
            public readonly List<Ability> attack = new List<Ability>(); // offensive + mobility
            public readonly List<Ability> buffs = new List<Ability>();
            /// <summary>Offensive spells with a range: the caster positions for one of them.</summary>
            public readonly List<Ability> positioningPool = new List<Ability>();
            /// <summary>Support-only casters: positioning for their longest support spell.</summary>
            public Ability supportPositioning;
            /// <summary>Longest range positioning spell: used when moving for the planned spell would leave cover.</summary>
            public Ability longestPositioning;
            public bool meleePath;
            public float minFuelCost = float.MaxValue;

            public int lastCastTick = -99999;
            public int nextEvalTick;
            public int lastMobilityTick = -99999;
            public Ability plannedAbility;
            public int planUntilTick;
            /// <summary>Abilities with oncePerTarget already cast on an enemy: (ability shortHash, enemy id).</summary>
            public readonly HashSet<long> castOnTargets = new HashSet<long>();

            public static long TargetKey(Def def, Thing target)
            {
                return ((long)def.shortHash << 32) | (uint)target.thingIDNumber;
            }

            public bool HasAny => support.Count > 0 || attack.Count > 0 || buffs.Count > 0;
            public bool HasNonBuff => support.Count > 0 || attack.Count > 0;
        }

        private static readonly ConditionalWeakTable<Pawn, CasterState> states = new ConditionalWeakTable<Pawn, CasterState>();
        private static readonly AICastContext ctx = new AICastContext();
        private static readonly List<Ability> tmpAbilities = new List<Ability>();

        /// <summary>AI state of a non-player psycaster, or null if it has no whitelisted ability.</summary>
        public static CasterState GetState(Pawn pawn)
        {
            if (pawn == null || !pawn.Spawned || pawn.Downed || pawn.InMentalState)
            {
                return null;
            }
            // The player keeps full control of their own pawns (VEF's drafted job giver derives from JobGiver_AIFightEnemy)
            if (pawn.Faction != null && pawn.Faction.IsPlayer)
            {
                return null;
            }
            List<Ability> learned = pawn.GetComp<CompAbilities>()?.LearnedAbilities;
            if (learned.NullOrEmpty())
            {
                return null;
            }
            CasterState state = states.GetValue(pawn, _ => new CasterState());
            if (state.learnedCount != learned.Count)
            {
                Rebuild(pawn, learned, state);
            }
            return state.HasAny ? state : null;
        }

        private static AbilityExtension_AICast Ext(Ability ability)
        {
            return ability.def.GetModExtension<AbilityExtension_AICast>();
        }

        private static float PsyfocusCost(Ability ability, Pawn pawn)
        {
            return ability.def.GetModExtension<AbilityExtension_Psycast>()?.GetPsyfocusUsedByPawn(pawn) ?? 0f;
        }

        private static void Rebuild(Pawn pawn, List<Ability> learned, CasterState state)
        {
            state.learnedCount = learned.Count;
            state.support.Clear();
            state.attack.Clear();
            state.buffs.Clear();
            state.positioningPool.Clear();
            state.supportPositioning = null;
            state.longestPositioning = null;
            state.plannedAbility = null;
            state.minFuelCost = float.MaxValue;
            float bestSupportRange = 0f;

            for (int i = 0; i < learned.Count; i++)
            {
                Ability ability = learned[i];
                AbilityExtension_AICast ext = Ext(ability);
                if (ext == null)
                {
                    continue;
                }
                switch (ext.role)
                {
                    case AICastRole.Support:
                        state.support.Add(ability);
                        float supportRange = ability.GetRangeForPawn();
                        // Short range support spells (overshield) would bring the caster next to the enemies
                        if (supportRange >= MinSupportPositioningRange && supportRange > bestSupportRange)
                        {
                            bestSupportRange = supportRange;
                            state.supportPositioning = ability;
                        }
                        break;
                    case AICastRole.SelfBuff:
                        state.buffs.Add(ability);
                        break;
                    default:
                        state.attack.Add(ability);
                        if (ext.role == AICastRole.Offensive && ability.GetRangeForPawn() > 1.5f)
                        {
                            state.positioningPool.Add(ability);
                        }
                        break;
                }
                if (ext.role == AICastRole.Offensive || ext.role == AICastRole.Support)
                {
                    state.minFuelCost = UnityEngine.Mathf.Min(state.minFuelCost, PsyfocusCost(ability, pawn));
                }
            }

            float bestRange = 0f;
            foreach (Ability a in state.positioningPool)
            {
                float range = a.GetRangeForPawn();
                if (range > bestRange)
                {
                    bestRange = range;
                    state.longestPositioning = a;
                }
            }
            if (state.longestPositioning == null)
            {
                state.longestPositioning = state.supportPositioning;
            }

            List<PsycasterPathDef> paths = pawn.Psycasts()?.unlockedPaths;
            state.meleePath = paths != null && paths.Any(p => p.HasModExtension<PathExtension_AIMelee>());
        }

        // ================= Casting =================

        public static Job TryGetCastJob(Pawn pawn, Thing enemyTarget, CasterState state)
        {
            int now = Find.TickManager.TicksGame;
            if (now - state.lastCastTick < CastGapTicks || now < state.nextEvalTick)
            {
                return null;
            }
            ctx.Init(pawn, enemyTarget, state);
            try
            {
                Job job = TryList(state.support, state, false)
                    ?? TryList(state.attack, state, false)
                    ?? TryList(state.buffs, state, state.HasNonBuff);
                if (job == null)
                {
                    state.nextEvalTick = now + EvalIntervalTicks;
                }
                return job;
            }
            finally
            {
                ctx.Clear();
            }
        }

        private static Job TryList(List<Ability> abilities, CasterState state, bool keepReserve)
        {
            if (abilities.Count == 0)
            {
                return null;
            }
            tmpAbilities.Clear();
            tmpAbilities.AddRange(abilities);
            tmpAbilities.Shuffle();
            try
            {
                for (int i = 0; i < tmpAbilities.Count; i++)
                {
                    Job job = TryAbility(tmpAbilities[i], state, keepReserve);
                    if (job != null)
                    {
                        return job;
                    }
                }
            }
            finally
            {
                tmpAbilities.Clear();
            }
            return null;
        }

        private static Job TryAbility(Ability ability, CasterState state, bool keepReserve)
        {
            AbilityExtension_AICast ext = Ext(ability);
            Pawn pawn = ctx.caster;
            if (ext.role == AICastRole.Mobility && ctx.now - state.lastMobilityTick < ext.mobilityCooldownTicks)
            {
                return null;
            }
            if (keepReserve && !ext.ignoreReserve && pawn.psychicEntropy.CurrentPsyfocus - PsyfocusCost(ability, pawn) < BuffPsyfocusReserve)
            {
                return null;
            }
            // Cooldown, psyfocus, neural heat, psychic sensitivity, path lock...
            if (!ability.IsEnabledForPawn(out _))
            {
                return null;
            }
            if (!ext.Worker.TryGetTargets(ctx, ability, out GlobalTargetInfo[] targets))
            {
                return null;
            }
            Job job = MakeCastJob(pawn, ability, targets);
            if (job == null)
            {
                return null;
            }
            state.lastCastTick = ctx.now;
            if (ext.role == AICastRole.Mobility)
            {
                state.lastMobilityTick = ctx.now;
            }
            if (ability == state.plannedAbility)
            {
                // Plan the next spell
                state.plannedAbility = null;
            }
            if (ext.oncePerTarget && targets[0].Thing is Pawn targetPawn)
            {
                state.castOnTargets.Add(CasterState.TargetKey(ability.def, targetPawn));
            }
            if (ext.noRecastRadius > 0f && ext.noRecastTicks > 0)
            {
                AICastMemory.Notify_Cast(ctx.map, ability.def, targets[0].Cell, ext.noRecastTicks, ctx.now);
            }
            return job;
        }

        /// <summary>
        /// Same as VEF's Ability.StartAbilityJob, but returns the job to the think tree
        /// instead of interrupting the current job from inside a job giver.
        /// </summary>
        private static Job MakeCastJob(Pawn pawn, Ability ability, GlobalTargetInfo[] targets)
        {
            foreach (AbilityExtension_AbilityMod modExtension in ability.AbilityModExtensions)
            {
                if (!modExtension.Valid(targets, ability))
                {
                    return null;
                }
            }
            CompAbilities comp = pawn.GetComp<CompAbilities>();
            LocalTargetInfo jobTarget = targets[0].IsMapTarget ? (LocalTargetInfo)targets[0] : default;
            ability.currentTargets = targets;
            GlobalTargetInfo[] castTargets = targets;
            ability.ModifyTargets(ref castTargets);
            comp.currentlyCasting = ability;
            comp.currentlyCastingTargets = castTargets;
            return JobMaker.MakeJob(ability.def.jobDef ?? VFE_DefOf_Abilities.VFEA_UseAbility, jobTarget);
        }

        // ================= Travel by teleport =================

        /// <summary>
        /// The caster keeps its distance instead of running into melee: ranged weapon, or psyfocus staff / unarmed
        /// when not on a melee path. Warlords (melee path) fight in melee with anything but a ranged weapon.
        /// </summary>
        public static bool KeepsDistance(Pawn pawn, bool meleePath)
        {
            ThingWithComps primary = pawn.equipment?.Primary;
            if (primary != null && primary.def.IsRangedWeapon)
            {
                return true;
            }
            if (meleePath)
            {
                return false;
            }
            return primary == null || primary.def.HasModExtension<WeaponExtension_CasterFocus>();
        }

        /// <summary>
        /// Targets of a self teleport to cell, or null if the ability can't reach it:
        /// two-target teleports (skip) take the caster then the destination; one-target ones (shadowskip) only the destination.
        /// </summary>
        public static GlobalTargetInfo[] SelfTeleportTargets(Ability ability, Pawn pawn, IntVec3 cell)
        {
            Map map = pawn.Map;
            if (ability.def.targetCount >= 2)
            {
                if (pawn.Position.DistanceTo(cell) > ability.GetRangeForPawn())
                {
                    return null;
                }
                if (ability.def.requireLineOfSight && !GenSight.LineOfSight(pawn.Position, cell, map, skipFirstCell: true))
                {
                    return null;
                }
                return new[] { new GlobalTargetInfo(pawn), new GlobalTargetInfo(cell, map) };
            }
            // Range, sight and the ability's own rules (shadowskip: dark cell)
            if (!ability.CanHitTarget(cell))
            {
                return null;
            }
            return new[] { new GlobalTargetInfo(cell, map) };
        }

        private static bool FreeStandable(IntVec3 cell, Map map)
        {
            return cell.InBounds(map) && cell.Standable(map) && !cell.Fogged(map) && cell.GetFirstPawn(map) == null;
        }

        /// <summary>
        /// Replaces a fight Goto (to cover, to a shooting position) by a self skip to the same cell,
        /// for casters that keep their distance. Melee casters use skip as a gap closer instead (AICastWorker_Mobility).
        /// </summary>
        public static Job TryGetTravelJob(Pawn pawn, Job gotoJob, CasterState state)
        {
            if (gotoJob?.def != JobDefOf.Goto || !gotoJob.targetA.IsValid || !KeepsDistance(pawn, state.meleePath))
            {
                return null;
            }
            Map map = pawn.Map;
            IntVec3 dest = gotoJob.targetA.Cell;
            float dist = pawn.Position.DistanceTo(dest);
            int now = Find.TickManager.TicksGame;
            for (int i = 0; i < state.attack.Count; i++)
            {
                Ability ability = state.attack[i];
                AbilityExtension_AICast ext = Ext(ability);
                if (!ext.useForTravel || !ext.teleportSelf || now - state.lastMobilityTick < ext.mobilityCooldownTicks)
                {
                    continue;
                }
                if (dist < ext.minTravelDistance || !FreeStandable(dest, map) || !ability.IsEnabledForPawn(out _))
                {
                    continue;
                }
                GlobalTargetInfo[] targets = SelfTeleportTargets(ability, pawn, dest);
                Job job = targets != null ? MakeCastJob(pawn, ability, targets) : null;
                if (job != null)
                {
                    state.lastMobilityTick = now;
                    return job;
                }
            }
            return null;
        }

        /// <summary>Escape: distance from the attacker, and from the other enemies.</summary>
        private const float EscapeMinDistance = 8f;
        private const float EscapeMaxDistance = 20f;
        private const float EscapeEnemyClearance = 6f;
        private const int EscapeMaxCellsChecked = 250;

        /// <summary>
        /// Casters keeping their distance (ranged weapon, psyfocus staff) caught in melee teleport away
        /// to a covered cell (shadowskip, skip), if they know such an ability (useForEscape).
        /// </summary>
        public static Job TryGetEscapeJob(Pawn pawn, Thing enemyTarget, CasterState state)
        {
            if (!KeepsDistance(pawn, state.meleePath))
            {
                return null;
            }
            Map map = pawn.Map;
            Pawn attacker = null;
            foreach (IntVec3 c in GenAdj.CellsAdjacent8Way(pawn))
            {
                if (!c.InBounds(map))
                {
                    continue;
                }
                Pawn p = c.GetFirstPawn(map);
                if (p != null && !p.Downed && p.HostileTo(pawn))
                {
                    attacker = p;
                    break;
                }
            }
            if (attacker == null)
            {
                return null;
            }
            int now = Find.TickManager.TicksGame;
            ctx.Init(pawn, enemyTarget, state);
            try
            {
                for (int i = 0; i < state.attack.Count; i++)
                {
                    Ability ability = state.attack[i];
                    AbilityExtension_AICast ext = Ext(ability);
                    if (!ext.useForEscape || !ext.teleportSelf || now - state.lastMobilityTick < ext.mobilityCooldownTicks || !ability.IsEnabledForPawn(out _))
                    {
                        continue;
                    }
                    GlobalTargetInfo[] targets = FindEscapeTargets(pawn, attacker, ability);
                    Job job = targets != null ? MakeCastJob(pawn, ability, targets) : null;
                    if (job != null)
                    {
                        state.lastMobilityTick = now;
                        state.lastCastTick = now;
                        return job;
                    }
                }
            }
            finally
            {
                ctx.Clear();
            }
            return null;
        }

        /// <summary>Best reachable cell away from the attacker and the other enemies, in cover from the attacker if possible.</summary>
        private static GlobalTargetInfo[] FindEscapeTargets(Pawn pawn, Pawn attacker, Ability ability)
        {
            Map map = pawn.Map;
            float maxDist = UnityEngine.Mathf.Min(EscapeMaxDistance, ability.GetRangeForPawn(), GenRadial.MaxRadialPatternRadius - 1f);
            if (maxDist <= EscapeMinDistance)
            {
                return null;
            }
            int minIndex = GenRadial.NumCellsInRadius(EscapeMinDistance);
            int maxIndex = GenRadial.NumCellsInRadius(maxDist);
            GlobalTargetInfo[] best = null;
            float bestScore = float.MinValue;
            for (int n = 0; n < EscapeMaxCellsChecked; n++)
            {
                IntVec3 cell = pawn.Position + GenRadial.RadialPattern[Rand.Range(minIndex, maxIndex)];
                if (!FreeStandable(cell, map) || cell.DistanceTo(attacker.Position) < EscapeMinDistance)
                {
                    continue;
                }
                if (ctx.CountEnemiesNear(cell, EscapeEnemyClearance) > 0)
                {
                    continue;
                }
                float score = CoverUtility.CalculateOverallBlockChance(cell, attacker.Position, map) + Rand.Value * 0.05f;
                if (score <= bestScore)
                {
                    continue;
                }
                GlobalTargetInfo[] targets = SelfTeleportTargets(ability, pawn, cell);
                if (targets != null)
                {
                    best = targets;
                    bestScore = score;
                }
            }
            return best;
        }

        // ================= Keeping distance =================

        /// <summary>
        /// For casters that rely on spells (psyfocus staff or unarmed, not a melee path): instead of running into melee,
        /// stay at the range of the next planned spell, in cover if possible. If the current target can't be hit
        /// (ally next to it...), move a little to get in range of another enemy.
        /// Returns null to keep the vanilla job: melee when an enemy is very close, or when out of psyfocus.
        /// </summary>
        public static Job TryGetStanceJob(Pawn pawn, Thing enemyTarget, CasterState state)
        {
            if (state.meleePath)
            {
                return null;
            }
            // Ranged weapons: vanilla shooter behaviour. Real melee weapons (eltex blades, maces...): melee.
            ThingWithComps primary = pawn.equipment?.Primary;
            if (primary != null && !primary.def.HasModExtension<WeaponExtension_CasterFocus>())
            {
                return null;
            }
            if (pawn.Position.DistanceToSquared(enemyTarget.Position) <= MeleeDistance * MeleeDistance)
            {
                return null;
            }
            // Spells usable again later? (psyfocus only comes back by meditating)
            Pawn_PsychicEntropyTracker psy = pawn.psychicEntropy;
            if (psy == null || psy.PsychicSensitivity <= 0f || psy.CurrentPsyfocus < state.minFuelCost)
            {
                return null;
            }
            int now = Find.TickManager.TicksGame;
            Ability planned = GetPlannedAbility(pawn, state, now);
            if (planned?.verb == null)
            {
                return null;
            }

            ctx.Init(pawn, enemyTarget, state);
            try
            {
                float range = PositioningRange(planned);
                int waitTicks = UnityEngine.Mathf.Clamp(state.lastCastTick + CastGapTicks - now, 60, 120);

                // Target the caster positions for: its current target, or a close enough enemy it can hit
                Thing target = enemyTarget;
                float maxRangeFromCaster = 0f;
                AICastWorker worker = Ext(planned).Worker;
                if (planned != state.supportPositioning && enemyTarget is Pawn enemyPawn && !worker.IsGoodTarget(ctx, planned, enemyPawn))
                {
                    Pawn fallback = FindFallbackTarget(planned, worker, enemyTarget, range + FallbackMoveDistance);
                    if (fallback != null)
                    {
                        target = fallback;
                        maxRangeFromCaster = FallbackMoveDistance;
                    }
                }

                // Already in cover and in spell range of its target: only move to another covered position
                Map map = pawn.Map;
                bool keepCover = pawn.Position.WalkableBy(map, pawn) && IsCovered(pawn.Position, enemyTarget, map) && AnySpellCanHit(state, enemyTarget);

                Job job = PositionJob(pawn, state, planned, target, maxRangeFromCaster, waitTicks, keepCover);
                if (job == null && target != enemyTarget)
                {
                    job = PositionJob(pawn, state, planned, enemyTarget, 0f, waitTicks, keepCover);
                }
                return job;
            }
            finally
            {
                ctx.Clear();
            }
        }

        /// <summary>
        /// Next spell the caster positions for: a random affordable offensive spell (so that short range spells
        /// get used too), kept until it is cast or for PlanDurationTicks. Support-only casters: their longest support spell.
        /// </summary>
        private static Ability GetPlannedAbility(Pawn pawn, CasterState state, int now)
        {
            if (state.positioningPool.Count == 0)
            {
                return state.supportPositioning;
            }
            float psyfocus = pawn.psychicEntropy.CurrentPsyfocus;
            Ability planned = state.plannedAbility;
            if (planned != null && now < state.planUntilTick && state.positioningPool.Contains(planned) && PsyfocusCost(planned, pawn) <= psyfocus)
            {
                return planned;
            }
            tmpAbilities.Clear();
            for (int i = 0; i < state.positioningPool.Count; i++)
            {
                if (PsyfocusCost(state.positioningPool[i], pawn) <= psyfocus)
                {
                    tmpAbilities.Add(state.positioningPool[i]);
                }
            }
            if (!tmpAbilities.TryRandomElement(out planned))
            {
                planned = state.positioningPool.RandomElement();
            }
            tmpAbilities.Clear();
            state.plannedAbility = planned;
            state.planUntilTick = now + PlanDurationTicks;
            return planned;
        }

        /// <summary>Closest enemy (other than the current target) within maxDistance on which the spell can be cast.</summary>
        private static Pawn FindFallbackTarget(Ability ability, AICastWorker worker, Thing current, float maxDistance)
        {
            float maxDistSq = maxDistance * maxDistance;
            List<Pawn> enemies = ctx.Enemies;
            int checkedCount = 0;
            for (int i = 0; i < enemies.Count && checkedCount < AICastContext.MaxEnemyCandidates; i++)
            {
                Pawn enemy = enemies[i];
                if (enemy == current)
                {
                    continue;
                }
                if (enemy.Position.DistanceToSquared(ctx.caster.Position) > maxDistSq)
                {
                    // Enemies are sorted by distance (current target aside)
                    break;
                }
                checkedCount++;
                if (worker.IsGoodTarget(ctx, ability, enemy))
                {
                    return enemy;
                }
            }
            return null;
        }

        private static float PositioningRange(Ability ability)
        {
            return UnityEngine.Mathf.Min(ability.GetRangeForPawn(), MaxPositioningRange);
        }

        /// <summary>
        /// Like vanilla ranged pawns (JobGiver_AIFightEnemy), with spells:
        /// - in cover and at least one spell reaches the target from here: stay (never leave cover for the planned spell);
        /// - otherwise go to a position in range of the planned spell if it is in cover, else in range of the longest
        ///   range spell (least exposed position);
        /// - keepCover: never trade the current cover for an uncovered position.
        /// </summary>
        private static Job PositionJob(Pawn pawn, CasterState state, Ability planned, Thing target, float maxRangeFromCaster, int waitTicks, bool keepCover)
        {
            Map map = pawn.Map;
            bool canStand = pawn.Position.WalkableBy(map, pawn) && map.pawnDestinationReservationManager.CanReserve(pawn.Position, pawn);
            if (canStand && IsCovered(pawn.Position, target, map) && AnySpellCanHit(state, target))
            {
                return WaitJob(pawn, waitTicks);
            }

            bool found = TryFindPosition(pawn, target, planned, maxRangeFromCaster, out IntVec3 dest);
            if (!found || !IsCovered(dest, target, map))
            {
                Ability longest = state.longestPositioning;
                if (longest != null && longest != planned && TryFindPosition(pawn, target, longest, maxRangeFromCaster, out IntVec3 longestDest))
                {
                    dest = longestDest;
                    found = true;
                }
            }
            if (!found)
            {
                return null;
            }
            if (dest == pawn.Position || (keepCover && !IsCovered(dest, target, map)))
            {
                return WaitJob(pawn, waitTicks);
            }
            Job job = JobMaker.MakeJob(JobDefOf.Goto, dest);
            job.expiryInterval = MaxJobExpiryTicks;
            job.checkOverrideOnExpire = true;
            return job;
        }

        private static Job WaitJob(Pawn pawn, int waitTicks)
        {
            pawn.pather?.StopDead();
            return JobMaker.MakeJob(JobDefOf.Wait_Combat, waitTicks, checkOverrideOnExpiry: true);
        }

        /// <summary>A pawn standing on cell has cover against shots from the target.</summary>
        private static bool IsCovered(IntVec3 cell, Thing target, Map map)
        {
            return CoverUtility.CalculateOverallBlockChance(cell, target.Position, map) > 0.01f;
        }

        private static bool AnySpellCanHit(CasterState state, Thing target)
        {
            if (state.positioningPool.Count == 0)
            {
                return state.supportPositioning?.verb != null && state.supportPositioning.verb.CanHitTarget(target);
            }
            for (int i = 0; i < state.positioningPool.Count; i++)
            {
                Verb verb = state.positioningPool[i].verb;
                if (verb != null && verb.CanHitTarget(target))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool TryFindPosition(Pawn pawn, Thing target, Ability ability, float maxRangeFromCaster, out IntVec3 dest)
        {
            dest = IntVec3.Invalid;
            if (ability.verb == null)
            {
                return false;
            }
            return CastPositionFinder.TryFindCastPosition(new CastPositionRequest
            {
                caster = pawn,
                target = target,
                verb = ability.verb,
                maxRangeFromTarget = PositioningRange(ability),
                maxRangeFromCaster = maxRangeFromCaster,
                wantCoverFromTarget = true
            }, out dest);
        }
    }
}
