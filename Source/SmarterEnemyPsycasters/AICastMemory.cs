using System.Collections.Generic;
using Verse;
using AbilityDef = VEF.Abilities.AbilityDef;

namespace SmarterEnemyPsycasters
{
    /// <summary>
    /// Remembers where the AI cast long-lasting area spells (cold zone), so that it doesn't recast them on the same spot.
    /// Not saved: after a reload, an area may be recast once.
    /// </summary>
    public static class AICastMemory
    {
        private struct Entry
        {
            public Map map;
            public AbilityDef def;
            public IntVec3 cell;
            public int expireTick;
        }

        private static readonly List<Entry> entries = new List<Entry>();

        public static void Notify_Cast(Map map, AbilityDef def, IntVec3 cell, int durationTicks, int now)
        {
            entries.Add(new Entry { map = map, def = def, cell = cell, expireTick = now + durationTicks });
        }

        public static bool CastRecentlyNear(Map map, AbilityDef def, IntVec3 cell, float radius, int now)
        {
            float radiusSq = radius * radius;
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                Entry e = entries[i];
                if (e.expireTick <= now || e.map == null || e.map.Index < 0)
                {
                    entries.RemoveAt(i);
                    continue;
                }
                if (e.map == map && e.def == def && e.cell.DistanceToSquared(cell) <= radiusSq)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
