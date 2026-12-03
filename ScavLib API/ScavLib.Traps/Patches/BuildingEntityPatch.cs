using HarmonyLib;
using System.Reflection;

namespace TrapLib.Patches;

/// <summary>Connects legacy traps to native building damage and localization.</summary>
internal static class BuildingEntityPatch
{
    private static readonly FieldInfo Indestructible = AccessTools.Field(typeof(BuildingEntity), "indestructible");

    internal static void Apply(Harmony harmony)
    {
        var type = typeof(BuildingEntity);
        // The demo checks field writes in Update. The full game checks damage in the health setter.
        var damage = AccessTools.DeclaredMethod(type, "CheckDamage") ?? AccessTools.DeclaredMethod(type, "Update");
        harmony.Patch(damage, prefix: new HarmonyMethod(typeof(BuildingEntityPatch), nameof(MarkTrapDamage))
        {
            priority = Priority.First
        });
        harmony.Patch(AccessTools.DeclaredMethod(type, "Start"),
            postfix: new HarmonyMethod(typeof(BuildingEntityPatch), nameof(RestoreTrapLocale)));
    }

    private static void MarkTrapDamage(BuildingEntity __instance)
    {
        if (__instance.health < .5f && TrapBase.TrapBuildings.Contains(__instance) &&
            !(Indestructible?.GetValue(__instance) is true) &&
            __instance.TryGetComponent<TrapBase>(out var trap))
            trap.MarkDestroyed();
    }

    private static void RestoreTrapLocale(BuildingEntity __instance)
    {
        if (!__instance.TryGetComponent<TrapBase>(out var trap) || trap.Config == null) return;

        Utilities.TrapLocale.Resolve(trap.Config, out var fullName, out var description);
        __instance.fullName = fullName;
        __instance.description = description;
    }
}
