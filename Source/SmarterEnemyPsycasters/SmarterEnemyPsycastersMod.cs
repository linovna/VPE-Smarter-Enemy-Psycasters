using HarmonyLib;
using Verse;

namespace SmarterEnemyPsycasters
{
    public class SmarterEnemyPsycastersMod : Mod
    {
        public SmarterEnemyPsycastersMod(ModContentPack content) : base(content)
        {
            new Harmony("seromas.SmarterEnemyPsycasters").PatchAll();
        }
    }
}
