using System;
using HarmonyLib;

namespace ScavLib.world
{
    /// <summary>Exposes SLA durability to the native building hit path while keeping object lifetime in SLA.</summary>
    internal static class PlaceableNativeDamage
    {
        private static AccessTools.FieldRef<BuildingEntity, float> _healthField;

        internal static bool Available => _healthField != null;
        internal static ref float RawHealth(BuildingEntity building) => ref _healthField(building);

        internal static void Install()
        {
            var harmony = new Harmony("com.kanisuko.scavlib.world.damage");
            var type = typeof(BuildingEntity);
            try
            {
                var checkDamage = AccessTools.Method(type, "CheckDamage");
                var field = AccessTools.Field(type, checkDamage == null ? "health" : "_health");
                var health = AccessTools.FieldRefAccess<BuildingEntity, float>(field);
                harmony.Patch(AccessTools.Method(type, "Start"), prefix: new HarmonyMethod(typeof(PlaceableNativeDamage), nameof(SkipNativeStart)));
                // The demo detects field writes in Update. The full game and Together call CheckDamage.
                harmony.Patch(checkDamage ?? AccessTools.Method(type, "Update"),
                    prefix: new HarmonyMethod(typeof(PlaceableNativeDamage), nameof(ResolveNativeDamage))
                {
                    priority = Priority.First
                });
                _healthField = health;
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                ScavLibPlugin.Log.LogError($"[ScavLib] Native placeable damage could not start: {ex.GetBaseException().Message}");
            }
        }

        private static bool SkipNativeStart(BuildingEntity __instance) =>
            !__instance.TryGetComponent<PlacedWorldObject>(out _);

        private static bool ResolveNativeDamage(BuildingEntity __instance)
        {
            if (!__instance.TryGetComponent<PlacedWorldObject>(out var placeable)) return true;
            placeable.SyncNativeHealth();
            return false;
        }
    }
}
