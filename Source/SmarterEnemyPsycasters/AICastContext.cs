using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;

namespace SmarterEnemyPsycasters
{
    /// <summary>
    /// Data shared by all the checks of one AI decision. Enemy and ally lists are built lazily,
    /// once per decision, and reused (no allocation).
    /// </summary>
    public class AICastContext
    {
        /// <summary>Only the closest enemies are considered as spell targets.</summary>
        public const int MaxEnemyCandidates = 12;

        public Pawn caster;
        public Map map;
        public Thing enemyTarget;
        public int now;
        /// <summary>AI state of the caster (null outside of a cast decision).</summary>
        public AICasterUtility.CasterState state;

        private readonly List<Pawn> enemies = new List<Pawn>();
        private readonly List<Pawn> allies = new List<Pawn>();
        private bool enemiesBuilt;
        private bool alliesBuilt;

        public void Init(Pawn caster, Thing enemyTarget, AICasterUtility.CasterState state = null)
        {
            this.caster = caster;
            this.state = state;
            map = caster.Map;
            this.enemyTarget = enemyTarget;
            now = Find.TickManager.TicksGame;
            enemies.Clear();
            allies.Clear();
            enemiesBuilt = false;
            alliesBuilt = false;
        }

        public void Clear()
        {
            caster = null;
            state = null;
            map = null;
            enemyTarget = null;
            enemies.Clear();
            allies.Clear();
        }

        /// <summary>Hostile, active pawns, closest first (the current target first).</summary>
        public List<Pawn> Enemies
        {
            get
            {
                if (!enemiesBuilt)
                {
                    enemiesBuilt = true;
                    List<IAttackTarget> targets = map.attackTargetsCache.GetPotentialTargetsFor(caster);
                    for (int i = 0; i < targets.Count; i++)
                    {
                        if (targets[i].Thing is Pawn p && p.Spawned && !p.Downed && !p.IsPsychologicallyInvisible() && p.HostileTo(caster))
                        {
                            enemies.Add(p);
                        }
                    }
                    IntVec3 pos = caster.Position;
                    Thing current = enemyTarget;
                    enemies.Sort((a, b) =>
                    {
                        if (a == b) return 0;
                        if (a == current) return -1;
                        if (b == current) return 1;
                        return a.Position.DistanceToSquared(pos).CompareTo(b.Position.DistanceToSquared(pos));
                    });
                }
                return enemies;
            }
        }

        /// <summary>Spawned pawns of the caster's faction (caster included).</summary>
        public List<Pawn> Allies
        {
            get
            {
                if (!alliesBuilt)
                {
                    alliesBuilt = true;
                    if (caster.Faction != null)
                    {
                        allies.AddRange(map.mapPawns.SpawnedPawnsInFaction(caster.Faction));
                    }
                    else
                    {
                        allies.Add(caster);
                    }
                }
                return allies;
            }
        }

        public bool AnyAllyNear(IntVec3 cell, float radius)
        {
            float radiusSq = radius * radius;
            List<Pawn> list = Allies;
            for (int i = 0; i < list.Count; i++)
            {
                if (!list[i].Dead && list[i].Position.DistanceToSquared(cell) <= radiusSq)
                {
                    return true;
                }
            }
            return false;
        }

        public int CountAlliesNear(IntVec3 cell, float radius)
        {
            float radiusSq = radius * radius;
            int count = 0;
            List<Pawn> list = Allies;
            for (int i = 0; i < list.Count; i++)
            {
                if (!list[i].Dead && !list[i].Downed && list[i].Position.DistanceToSquared(cell) <= radiusSq)
                {
                    count++;
                }
            }
            return count;
        }

        public int CountEnemiesNear(IntVec3 cell, float radius)
        {
            float radiusSq = radius * radius;
            int count = 0;
            List<Pawn> list = Enemies;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Position.DistanceToSquared(cell) <= radiusSq)
                {
                    count++;
                }
            }
            return count;
        }

        /// <summary>An ally (caster excluded) stands within width of the segment from -> to.</summary>
        public bool AnyAllyNearLine(IntVec3 from, IntVec3 to, float width)
        {
            float ax = from.x, az = from.z;
            float dx = to.x - ax, dz = to.z - az;
            float lengthSq = dx * dx + dz * dz;
            float widthSq = width * width;
            List<Pawn> list = Allies;
            for (int i = 0; i < list.Count; i++)
            {
                Pawn p = list[i];
                if (p == caster || p.Dead)
                {
                    continue;
                }
                float px = p.Position.x - ax, pz = p.Position.z - az;
                float t = lengthSq > 0f ? (px * dx + pz * dz) / lengthSq : 0f;
                if (t < 0f || t > 1f)
                {
                    continue;
                }
                float cx = px - t * dx, cz = pz - t * dz;
                if (cx * cx + cz * cz <= widthSq)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>An ally is in melee with this enemy (adjacent).</summary>
        public bool InMeleeWithAlly(Pawn enemy)
        {
            List<Pawn> list = Allies;
            for (int i = 0; i < list.Count; i++)
            {
                if (!list[i].Dead && !list[i].Downed && list[i].Position.AdjacentTo8WayOrInside(enemy.Position))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Melee fighter: real melee weapon, or a melee path (Warlord) not holding a ranged weapon.</summary>
        public bool CasterFightsInMelee => !AICasterUtility.KeepsDistance(caster, state != null && state.meleePath);

        /// <summary>An enemy is adjacent to this pawn.</summary>
        public bool InMeleeWithEnemy(Pawn pawn)
        {
            List<Pawn> list = Enemies;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Position.AdjacentTo8WayOrInside(pawn.Position))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
