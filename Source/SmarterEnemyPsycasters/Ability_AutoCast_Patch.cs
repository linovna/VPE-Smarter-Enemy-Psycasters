using HarmonyLib;
using VanillaPsycastsExpanded;
using Ability = VEF.Abilities.Ability;

namespace SmarterEnemyPsycasters
{
    /// <summary>
    /// Disables VEF's AI casting (Pawn.TryGetAttackVerb postfix) of psycasts for non-player pawns:
    /// their psycasts are handled by AICasterUtility, which only casts whitelisted spells.
    /// The player's autocast setting is unchanged.
    /// </summary>
    [HarmonyPatch(typeof(Ability), nameof(Ability.AutoCast), MethodType.Getter)]
    public static class Ability_AutoCast_Patch
    {
        public static void Postfix(Ability __instance, ref bool __result)
        {
            if (__result && __instance.pawn != null && !__instance.pawn.IsColonistPlayerControlled
                && __instance.def.HasModExtension<AbilityExtension_Psycast>())
            {
                __result = false;
            }
        }
    }
}
