using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using VanillaPsycastsExpanded;
using VEF.Abilities;
using Verse;
using Ability = VEF.Abilities.Ability;

namespace SmarterEnemyPsycasters
{
    /// <summary>Chooses the targets of one whitelisted ability for the AI, or refuses to cast it.</summary>
    public abstract class AICastWorker
    {
        public AbilityExtension_AICast ext;

        public abstract bool TryGetTargets(AICastContext ctx, Ability ability, out GlobalTargetInfo[] targets);

        /// <summary>Moves the matching elements first, keeping the order otherwise.</summary>
        protected static void StablePartition(List<Pawn> list, System.Predicate<Pawn> first)
        {
            List<Pawn> head = new List<Pawn>();
            List<Pawn> tail = new List<Pawn>();
            for (int i = 0; i < list.Count; i++)
            {
                (first(list[i]) ? head : tail).Add(list[i]);
            }
            list.Clear();
            list.AddRange(head);
            list.AddRange(tail);
        }

        /// <summary>
        /// The ability could be cast on this enemy if it were in range (friendly fire, area conditions...).
        /// Used to choose where spell casters position themselves.
        /// </summary>
        public virtual bool IsGoodTarget(AICastContext ctx, Ability ability, Pawn enemy)
        {
            return true;
        }

        protected HediffDef ActiveHediff(Ability ability)
        {
            return ext.activeHediff ?? ability.def.GetModExtension<AbilityExtension_Hediff>()?.hediff;
        }

        protected static bool IsPsychic(Ability ability)
        {
            return ability.def.GetModExtension<AbilityExtension_Psycast>()?.psychic ?? false;
        }

        protected float Radius(Ability ability, float value)
        {
            return value < 0f ? ability.GetRadiusForPawn() : value;
        }

        protected static bool WeaponMatches(Pawn pawn, AICastWeapon weapon)
        {
            ThingWithComps primary = pawn.equipment?.Primary;
            switch (weapon)
            {
                case AICastWeapon.Melee:
                    return primary == null || !primary.def.IsRangedWeapon;
                case AICastWeapon.Ranged:
                    return primary != null && primary.def.IsRangedWeapon;
                default:
                    return true;
            }
        }

        protected bool HasActiveHediff(Ability ability, Pawn pawn)
        {
            HediffDef hediff = ActiveHediff(ability);
            return hediff != null && pawn.health.hediffSet.HasHediff(hediff);
        }
    }

    /// <summary>
    /// Offensive spell on an enemy pawn. Tries the current target first, then the other close enemies,
    /// so that a spell blocked by friendly fire on one target is cast on another one.
    /// </summary>
    public class AICastWorker_Enemy : AICastWorker
    {
        private static readonly List<Pawn> tmpCandidates = new List<Pawn>();

        public override bool TryGetTargets(AICastContext ctx, Ability ability, out GlobalTargetInfo[] targets)
        {
            targets = null;
            Pawn caster = ctx.caster;
            if (!WeaponMatches(caster, ext.weapon))
            {
                return false;
            }
            if (ext.minEntropy > 0f && caster.psychicEntropy.EntropyRelativeValue < ext.minEntropy)
            {
                return false;
            }
            float range = ability.GetRangeForPawn();
            float maxDist = UnityEngine.Mathf.Min(range, ext.maxEnemyDistance);
            float maxDistSq = maxDist * maxDist;
            float minDistSq = ext.minEnemyDistance * ext.minEnemyDistance;

            tmpCandidates.Clear();
            List<Pawn> enemies = ctx.Enemies;
            for (int i = 0; i < enemies.Count && tmpCandidates.Count < AICastContext.MaxEnemyCandidates; i++)
            {
                float distSq = enemies[i].Position.DistanceToSquared(caster.Position);
                if (distSq <= maxDistSq && distSq >= minDistSq)
                {
                    tmpCandidates.Add(enemies[i]);
                }
            }
            if (tmpCandidates.Count == 0)
            {
                return false;
            }
            SortCandidates(ctx, tmpCandidates);

            try
            {
                for (int i = 0; i < tmpCandidates.Count; i++)
                {
                    Pawn enemy = tmpCandidates[i];
                    if (ValidTarget(ctx, ability, enemy) && CanReach(ctx, ability, enemy) && TryBuildTargets(ctx, ability, enemy, out targets))
                    {
                        return true;
                    }
                }
            }
            finally
            {
                tmpCandidates.Clear();
            }
            targets = null;
            return false;
        }

        public override bool IsGoodTarget(AICastContext ctx, Ability ability, Pawn enemy)
        {
            return ValidTarget(ctx, ability, enemy);
        }

        protected virtual void SortCandidates(AICastContext ctx, List<Pawn> candidates)
        {
            if (ext.preferMeleeWithAlly)
            {
                StablePartition(candidates, p => ctx.InMeleeWithAlly(p));
            }
            if (ext.preferInCover)
            {
                IntVec3 from = ctx.caster.Position;
                Map map = ctx.map;
                StablePartition(candidates, p => CoverUtility.CalculateOverallBlockChance(p, from, map) > 0.2f);
            }
        }

        protected virtual bool ValidTarget(AICastContext ctx, Ability ability, Pawn enemy)
        {
            if (IsPsychic(ability) && enemy.GetStatValue(StatDefOf.PsychicSensitivity) <= 0f)
            {
                return false;
            }
            if (HasActiveHediff(ability, enemy))
            {
                return false;
            }
            if (ext.skipMentalState && enemy.InMentalState)
            {
                return false;
            }
            if (ext.skipStunned && enemy.stances?.stunner != null && enemy.stances.stunner.Stunned)
            {
                return false;
            }
            if (ext.oncePerTarget && ctx.state != null && ctx.state.castOnTargets.Contains(AICasterUtility.CasterState.TargetKey(ability.def, enemy)))
            {
                return false;
            }

            IntVec3 cell = enemy.Position;
            // Friendly fire
            float allyRadius = Radius(ability, ext.allyRadius);
            if (allyRadius > 0f && ctx.AnyAllyNear(cell, allyRadius))
            {
                return false;
            }
            if (ext.allyLineWidth > 0f && ctx.AnyAllyNearLine(ctx.caster.Position, cell, ext.allyLineWidth))
            {
                return false;
            }
            // Area conditions
            float countRadius = Radius(ability, ext.countRadius);
            if (ext.minEnemiesInRadius > 0 && ctx.CountEnemiesNear(cell, countRadius) < ext.minEnemiesInRadius)
            {
                return false;
            }
            if (ext.moreEnemiesThanAllies && ctx.CountAlliesNear(cell, countRadius) >= ctx.CountEnemiesNear(cell, countRadius))
            {
                return false;
            }
            if (ext.noRecastRadius > 0f && AICastMemory.CastRecentlyNear(ctx.map, ability.def, cell, ext.noRecastRadius, ctx.now))
            {
                return false;
            }
            return true;
        }

        /// <summary>Range, line of sight and VEF/VPE targeting rules.</summary>
        protected virtual bool CanReach(AICastContext ctx, Ability ability, Pawn enemy)
        {
            return ability.CanHitTarget(enemy);
        }

        protected virtual bool TryBuildTargets(AICastContext ctx, Ability ability, Pawn enemy, out GlobalTargetInfo[] targets)
        {
            targets = new[] { new GlobalTargetInfo(enemy) };
            return true;
        }
    }

    /// <summary>
    /// Chaos skip: teleports an enemy to a random spot (out of its cover). Enemies in cover are tried first.
    /// Two targets: the enemy, then a random destination, like VEF's "Random" targeting mode.
    /// </summary>
    public class AICastWorker_ChaosSkip : AICastWorker_Enemy
    {
        protected override bool CanReach(AICastContext ctx, Ability ability, Pawn enemy)
        {
            // The first targeting parameters of the ability are made for player selection; only check range and sight
            float range = ability.GetRangeForPawn();
            if (enemy.Position.DistanceToSquared(ctx.caster.Position) > range * range)
            {
                return false;
            }
            return !ability.def.requireLineOfSight || GenSight.LineOfSight(ctx.caster.Position, enemy.Position, ctx.map, skipFirstCell: true);
        }

        protected override bool TryBuildTargets(AICastContext ctx, Ability ability, Pawn enemy, out GlobalTargetInfo[] targets)
        {
            targets = null;
            float minRadius = UnityEngine.Mathf.Max(ability.def.minRadius, 0f);
            float maxRadius = UnityEngine.Mathf.Min(ability.GetRadiusForPawn(), GenRadial.MaxRadialPatternRadius - 1f);
            int minIndex = GenRadial.NumCellsInRadius(minRadius);
            int maxIndex = GenRadial.NumCellsInRadius(maxRadius);
            if (maxIndex <= minIndex)
            {
                return false;
            }
            for (int attempt = 0; attempt < 30; attempt++)
            {
                IntVec3 cell = enemy.Position + GenRadial.RadialPattern[Rand.Range(minIndex, maxIndex)];
                if (cell.InBounds(ctx.map) && cell.Standable(ctx.map) && !cell.Fogged(ctx.map))
                {
                    targets = new[] { new GlobalTargetInfo(enemy), new GlobalTargetInfo(cell, ctx.map) };
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>Buff on the caster.</summary>
    public class AICastWorker_SelfBuff : AICastWorker
    {
        public override bool TryGetTargets(AICastContext ctx, Ability ability, out GlobalTargetInfo[] targets)
        {
            targets = null;
            Pawn caster = ctx.caster;
            if (!WeaponMatches(caster, ext.weapon))
            {
                return false;
            }
            float dist = caster.Position.DistanceTo(ctx.enemyTarget.Position);
            if (dist < ext.minEnemyDistance || dist > ext.maxEnemyDistance)
            {
                return false;
            }
            if (HasActiveHediff(ability, caster) || !CasterConditions(ctx, ext))
            {
                return false;
            }
            targets = new[] { new GlobalTargetInfo(caster) };
            return true;
        }

        /// <summary>Neural heat, psyfocus, light, enemies around and cover conditions on the caster.</summary>
        public static bool CasterConditions(AICastContext ctx, AbilityExtension_AICast ext)
        {
            Pawn caster = ctx.caster;
            Pawn_PsychicEntropyTracker psy = caster.psychicEntropy;
            if (ext.minEntropy > 0f && (psy == null || psy.EntropyRelativeValue < ext.minEntropy))
            {
                return false;
            }
            if (ext.maxPsyfocus < 1f && (psy == null || psy.CurrentPsyfocus > ext.maxPsyfocus))
            {
                return false;
            }
            if (ext.maxGlow < 1f && ctx.map.glowGrid.GroundGlowAt(caster.Position) > ext.maxGlow)
            {
                return false;
            }
            if (ext.noEnemyWithin > 0f && ctx.CountEnemiesNear(caster.Position, ext.noEnemyWithin) > 0)
            {
                return false;
            }
            if (ext.requireCover && CoverUtility.CalculateOverallBlockChance(caster.Position, ctx.enemyTarget.Position, ctx.map) <= 0.01f)
            {
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Eclipse: cast once per map when the fight starts in daylight, far enough from the enemies to channel it.
    /// Never during an eclipse or at night (the map is already dark).
    /// </summary>
    public class AICastWorker_Eclipse : AICastWorker
    {
        /// <summary>Sky light above which it is "day".</summary>
        private const float MinSkyGlow = 0.5f;

        public override bool TryGetTargets(AICastContext ctx, Ability ability, out GlobalTargetInfo[] targets)
        {
            targets = null;
            Map map = ctx.map;
            if (map.IsPocketMap || map.skyManager.CurSkyGlow < MinSkyGlow)
            {
                return false;
            }
            if (AICastMemory.CastRecentlyNear(map, ability.def, ctx.caster.Position, 9999f, ctx.now))
            {
                return false;
            }
            if (!AICastWorker_SelfBuff.CasterConditions(ctx, ext))
            {
                return false;
            }
            targets = new[] { new GlobalTargetInfo(ctx.caster) };
            return true;
        }
    }

    /// <summary>
    /// Luck transfer: the first target becomes lucky (never misses, never hit), the second one unlucky.
    /// Pairs an ally in melee (or the caster) with the enemy attacking it, both within range.
    /// </summary>
    public class AICastWorker_LuckTransfer : AICastWorker
    {
        public override bool TryGetTargets(AICastContext ctx, Ability ability, out GlobalTargetInfo[] targets)
        {
            targets = null;
            Pawn caster = ctx.caster;
            float range = ability.GetRangeForPawn();
            float rangeSq = range * range;
            HediffDef lucky = ActiveHediff(ability);
            HediffDef unlucky = ext.secondHediff;
            List<Pawn> enemies = ctx.Enemies;
            List<Pawn> allies = ctx.Allies;
            Pawn bestAlly = null;
            Pawn bestEnemy = null;
            for (int i = 0; i < enemies.Count; i++)
            {
                Pawn enemy = enemies[i];
                if (enemy.Position.DistanceToSquared(caster.Position) > rangeSq || !InSight(ctx, enemy))
                {
                    continue;
                }
                if (unlucky != null && enemy.health.hediffSet.HasHediff(unlucky))
                {
                    continue;
                }
                // An ally (the caster included) fighting this enemy in melee
                for (int j = 0; j < allies.Count; j++)
                {
                    Pawn ally = allies[j];
                    if (ally.Dead || ally.Downed || !ally.Position.AdjacentTo8WayOrInside(enemy.Position))
                    {
                        continue;
                    }
                    if (ally.Position.DistanceToSquared(caster.Position) > rangeSq || (ally != caster && !InSight(ctx, ally)))
                    {
                        continue;
                    }
                    if ((lucky != null && ally.health.hediffSet.HasHediff(lucky)) || ally.GetStatValue(StatDefOf.PsychicSensitivity) <= 0f)
                    {
                        continue;
                    }
                    if (bestAlly == null || ally == caster)
                    {
                        bestAlly = ally;
                        bestEnemy = enemy;
                    }
                }
                // The caster itself, threatened by a close enemy
                if (bestAlly == null && (lucky == null || !caster.health.hediffSet.HasHediff(lucky)) && caster.GetStatValue(StatDefOf.PsychicSensitivity) > 0f)
                {
                    bestAlly = caster;
                    bestEnemy = enemy;
                }
                if (bestAlly == caster)
                {
                    break;
                }
            }
            if (bestAlly == null)
            {
                return false;
            }
            targets = new[] { new GlobalTargetInfo(bestAlly), new GlobalTargetInfo(bestEnemy) };
            return true;
        }

        private static bool InSight(AICastContext ctx, Pawn pawn)
        {
            return GenSight.LineOfSight(ctx.caster.Position, pawn.Position, ctx.map, skipFirstCell: true);
        }
    }

    /// <summary>
    /// Mind control on any humanlike enemy (see MindControl_Patches): the most dangerous one in range,
    /// enemies fighting an ally in melee first.
    /// </summary>
    public class AICastWorker_MindControl : AICastWorker_Enemy
    {
        protected override void SortCandidates(AICastContext ctx, List<Pawn> candidates)
        {
            candidates.SortByDescending(p => p.equipment?.Primary?.MarketValue ?? 0f);
            base.SortCandidates(ctx, candidates);
        }

        protected override bool ValidTarget(AICastContext ctx, Ability ability, Pawn enemy)
        {
            if (!enemy.RaceProps.Humanlike || enemy.InMentalState)
            {
                return false;
            }
            return base.ValidTarget(ctx, ability, enemy);
        }
    }

    /// <summary>Spell on an ally (or the caster) that needs it.</summary>
    public class AICastWorker_Support : AICastWorker
    {
        private static readonly List<Pawn> tmpCandidates = new List<Pawn>();

        public override bool TryGetTargets(AICastContext ctx, Ability ability, out GlobalTargetInfo[] targets)
        {
            targets = null;
            Pawn caster = ctx.caster;
            float range = UnityEngine.Mathf.Max(ability.GetRangeForPawn(), 1.5f);
            float rangeSq = range * range;

            tmpCandidates.Clear();
            List<Pawn> allies = ctx.Allies;
            for (int i = 0; i < allies.Count; i++)
            {
                Pawn ally = allies[i];
                if (ally == caster && !ext.allowSelf)
                {
                    continue;
                }
                if (ally.Dead || (ally.Downed && !ext.allowDowned) || ally.Position.DistanceToSquared(caster.Position) > rangeSq)
                {
                    continue;
                }
                if (NeedsIt(ctx, ability, ally))
                {
                    tmpCandidates.Add(ally);
                }
            }
            if (tmpCandidates.Count == 0)
            {
                return false;
            }
            if (ext.minPain > 0f)
            {
                // Closest to collapsing first
                tmpCandidates.SortByDescending(p => p.health.hediffSet.PainTotal);
            }
            else
            {
                tmpCandidates.Shuffle();
            }
            try
            {
                for (int i = 0; i < tmpCandidates.Count; i++)
                {
                    Pawn ally = tmpCandidates[i];
                    if (ally == caster || ability.CanHitTarget(ally))
                    {
                        targets = new[] { new GlobalTargetInfo(ally) };
                        return true;
                    }
                }
            }
            finally
            {
                tmpCandidates.Clear();
            }
            return false;
        }

        private bool NeedsIt(AICastContext ctx, Ability ability, Pawn ally)
        {
            if (HasActiveHediff(ability, ally))
            {
                return false;
            }
            if (IsPsychic(ability) && ally.GetStatValue(StatDefOf.PsychicSensitivity) <= 0f)
            {
                return false;
            }
            if (ext.minPain > 0f && ally.health.hediffSet.PainTotal < ext.minPain)
            {
                return false;
            }
            if (ext.allyFighting && ally.mindState?.enemyTarget == null && !ctx.InMeleeWithEnemy(ally) && (ally.mindState == null || ally.mindState.lastHarmTick < ctx.now - 600))
            {
                return false;
            }
            if (ext.allyEngaged && !ctx.InMeleeWithEnemy(ally) && (ally.mindState == null || ally.mindState.lastHarmTick < ctx.now - 180))
            {
                return false;
            }
            return true;
        }
    }

    /// <summary>Gap closer for melee casters: lands next to the enemy target.</summary>
    public class AICastWorker_Mobility : AICastWorker
    {
        private static readonly List<IntVec3> tmpCells = new List<IntVec3>();

        public override bool TryGetTargets(AICastContext ctx, Ability ability, out GlobalTargetInfo[] targets)
        {
            targets = null;
            Pawn caster = ctx.caster;
            // Melee fighters only: real melee weapon, or a Warlord with anything but a ranged weapon
            if (!ctx.CasterFightsInMelee)
            {
                return false;
            }
            Thing enemy = ctx.enemyTarget;
            float range = ability.GetRangeForPawn();
            float dist = caster.Position.DistanceTo(enemy.Position);
            if (dist < ext.minLeapDistance || dist > range)
            {
                return false;
            }

            tmpCells.Clear();
            foreach (IntVec3 c in GenAdj.CellsAdjacent8Way(enemy))
            {
                tmpCells.Add(c);
            }
            IntVec3 from = caster.Position;
            tmpCells.SortBy(c => c.DistanceToSquared(from));
            try
            {
                for (int i = 0; i < tmpCells.Count; i++)
                {
                    IntVec3 cell = tmpCells[i];
                    if (!cell.InBounds(ctx.map) || !cell.Standable(ctx.map) || cell.Fogged(ctx.map) || cell.GetFirstPawn(ctx.map) != null)
                    {
                        continue;
                    }
                    if (cell.DistanceTo(from) > range || !GenSight.LineOfSight(from, cell, ctx.map, skipFirstCell: true))
                    {
                        continue;
                    }
                    if (ext.teleportSelf)
                    {
                        targets = AICasterUtility.SelfTeleportTargets(ability, caster, cell);
                        if (targets != null)
                        {
                            return true;
                        }
                        continue;
                    }
                    if (ability.CanHitTarget(cell))
                    {
                        targets = new[] { new GlobalTargetInfo(cell, ctx.map) };
                        return true;
                    }
                }
            }
            finally
            {
                tmpCells.Clear();
            }
            return false;
        }
    }
}
