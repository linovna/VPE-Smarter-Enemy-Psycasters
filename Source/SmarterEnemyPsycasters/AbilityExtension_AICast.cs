using System;
using Verse;

namespace SmarterEnemyPsycasters
{
    public enum AICastRole
    {
        /// <summary>Cast on an enemy (or an enemy's position).</summary>
        Offensive,
        /// <summary>Cast on an ally or on the caster to help them.</summary>
        Support,
        /// <summary>Gap closer for melee casters (power leap, skip).</summary>
        Mobility,
        /// <summary>Buff cast on the caster itself.</summary>
        SelfBuff
    }

    public enum AICastWeapon
    {
        Any,
        /// <summary>Melee weapon (psyfocus staff included) or unarmed.</summary>
        Melee,
        Ranged
    }

    /// <summary>
    /// Whitelists an ability for the enemy psycaster AI (see AICasterUtility).
    /// Non-player pawns never cast a psycast without this extension.
    /// </summary>
    public class AbilityExtension_AICast : DefModExtension
    {
        public AICastRole role = AICastRole.Offensive;

        /// <summary>Optional custom worker (subclass of AICastWorker). Defaults to the role's worker.</summary>
        public Type workerClass;

        // ===== Caster =====

        /// <summary>Weapon the caster must hold.</summary>
        public AICastWeapon weapon = AICastWeapon.Any;

        /// <summary>
        /// Distance between the caster and the target (enemy) in which the ability is cast.
        /// For self buffs and mobility: distance to the current enemy target.
        /// </summary>
        public float minEnemyDistance = 0f;
        public float maxEnemyDistance = 999f;

        /// <summary>Minimum neural heat of the caster, as a fraction of its limit (aggressive heat dump, heat focus).</summary>
        public float minEntropy = 0f;

        /// <summary>Self buff: maximum psyfocus of the caster (heat focus).</summary>
        public float maxPsyfocus = 1f;

        /// <summary>Self buff: maximum light level on the caster's cell (darkvision: only in the dark).</summary>
        public float maxGlow = 1f;

        /// <summary>Self buff / Support: not cast if an enemy is this close to the caster (long channels).</summary>
        public float noEnemyWithin = 0f;

        /// <summary>Self buff: the caster must be in cover from its current target (long channels).</summary>
        public bool requireCover;

        /// <summary>Not limited by the psyfocus kept in reserve for other spells when cast as a buff.</summary>
        public bool ignoreReserve;

        // ===== Target =====

        /// <summary>
        /// Hediff meaning the effect is already on the target (or on the caster for self buffs).
        /// Defaults to the hediff of the ability's VEF AbilityExtension_Hediff.
        /// </summary>
        public HediffDef activeHediff;

        /// <summary>Hediff meaning the second target (enemy) is already affected (luck transfer).</summary>
        public HediffDef secondHediff;

        /// <summary>Each caster casts it at most once on each enemy (chaos skip).</summary>
        public bool oncePerTarget;

        /// <summary>Skip targets already in a mental state (berserk...).</summary>
        public bool skipMentalState;

        /// <summary>Skip targets already stunned.</summary>
        public bool skipStunned;

        /// <summary>Try enemies fighting an ally in melee first.</summary>
        public bool preferMeleeWithAlly;

        /// <summary>Try enemies in cover first.</summary>
        public bool preferInCover;

        // ===== Friendly fire =====

        /// <summary>Not cast if an ally (or the caster) is this close to the target. Negative: the ability's radius.</summary>
        public float allyRadius = 0f;

        /// <summary>Not cast if an ally stands this close to the line between the caster and the target (cones, rays).</summary>
        public float allyLineWidth = 0f;

        // ===== Area =====

        /// <summary>Minimum number of enemies within countRadius of the target.</summary>
        public int minEnemiesInRadius = 0;

        /// <summary>Radius for minEnemiesInRadius and moreEnemiesThanAllies. Negative: the ability's radius.</summary>
        public float countRadius = -1f;

        /// <summary>More enemies than allies (caster included) within countRadius of the target.</summary>
        public bool moreEnemiesThanAllies;

        /// <summary>Not recast by the AI within this radius of a previous cast for noRecastTicks (cold zone).</summary>
        public float noRecastRadius = 0f;
        public int noRecastTicks = 0;

        // ===== Support =====

        /// <summary>Ally pain must be at least this high (painblock).</summary>
        public float minPain = 0f;

        /// <summary>Ally must be fighting: has an enemy target, is in melee or was hurt recently (focus).</summary>
        public bool allyFighting;

        /// <summary>Ally must be in melee with an enemy or have been hurt recently (overshield).</summary>
        public bool allyEngaged;

        /// <summary>Downed allies can be targeted (painblock can get a pawn downed by pain back up).</summary>
        public bool allowDowned;

        /// <summary>The caster can target itself.</summary>
        public bool allowSelf = true;

        // ===== Mobility =====

        /// <summary>Minimum distance to the enemy target to leap/skip to it.</summary>
        public float minLeapDistance = 6f;

        /// <summary>Minimum delay between two gap closers of the same pawn.</summary>
        public int mobilityCooldownTicks = 900;

        /// <summary>Two-target teleport (skip): first target is the caster, second the destination.</summary>
        public bool teleportSelf;

        /// <summary>
        /// teleportSelf only: also used to travel to the position the fight AI walks to (cover...),
        /// for casters holding a ranged weapon or keeping their distance.
        /// </summary>
        public bool useForTravel;

        /// <summary>useForTravel: minimum distance to the destination (shorter moves are walked).</summary>
        public float minTravelDistance = 8f;

        /// <summary>
        /// teleportSelf only: casters keeping their distance (ranged weapon, psyfocus staff) teleport away
        /// to a covered cell when an enemy reaches them in melee.
        /// </summary>
        public bool useForEscape;

        private AICastWorker worker;

        public AICastWorker Worker
        {
            get
            {
                if (worker == null)
                {
                    worker = (AICastWorker)Activator.CreateInstance(workerClass ?? DefaultWorkerClass());
                    worker.ext = this;
                }
                return worker;
            }
        }

        private Type DefaultWorkerClass()
        {
            switch (role)
            {
                case AICastRole.Support:
                    return typeof(AICastWorker_Support);
                case AICastRole.Mobility:
                    return typeof(AICastWorker_Mobility);
                case AICastRole.SelfBuff:
                    return typeof(AICastWorker_SelfBuff);
                default:
                    return typeof(AICastWorker_Enemy);
            }
        }
    }

    /// <summary>
    /// Marks a weapon as a spellcasting focus (psyfocus staff): casters holding it (or unarmed) keep their distance
    /// and cast. Casters holding any other melee weapon fight in melee.
    /// </summary>
    public class WeaponExtension_CasterFocus : DefModExtension
    {
    }

    /// <summary>Marks a psycaster path as melee: its casters don't keep their distance (Warlord / PsyKnight).</summary>
    public class PathExtension_AIMelee : DefModExtension
    {
    }
}
