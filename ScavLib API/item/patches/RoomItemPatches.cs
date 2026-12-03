using HarmonyLib;
using ScavLib.network;
using UnityEngine;

namespace ScavLib.item.patches
{
    [HarmonyPatch]
    internal static class RoomItemPatches
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        [HarmonyPatch(typeof(Item), nameof(Item.SetupItems))]
        private static void RestoreCatalog() => RoomContent.InjectItems();

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        [HarmonyPatch(typeof(ItemLootPool), nameof(ItemLootPool.InitializePool))]
        private static void PruneRoomItemsFromLoot() => RoomContent.PruneNativeLoot();

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Item), nameof(Item.Stats), MethodType.Getter)]
        private static bool ReadRoomItemStats(Item __instance, ref ItemInfo __result)
        {
            // Keep using the instance's types when a catalog rebuild or disconnect changes the table.
            if (__instance == null || !__instance.TryGetComponent<CustomItemTag>(out var tag) ||
                tag.CustomItemId != __instance.id || tag.RoomItemInfo == null)
                return true;

            __result = tag.RoomItemInfo;
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        [HarmonyPatch(typeof(Utils), nameof(Utils.Create), new[] { typeof(string), typeof(Vector2), typeof(float) })]
        private static bool AtPosition(string id, Vector2 pos, float rot, ref GameObject __result) =>
            !RoomContent.TryGetItem(id, out var item) || !UtilsCreatePatch.TrySpawnAt(id, item, pos,
                Quaternion.Euler(0f, 0f, rot), out __result);

        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        [HarmonyPatch(typeof(Utils), nameof(Utils.Create), new[] { typeof(string), typeof(Transform) })]
        private static bool UnderParent(string id, Transform trans, ref GameObject __result) =>
            !RoomContent.TryGetItem(id, out var item) || !UtilsCreatePatch.TrySpawnUnder(id, item, trans, out __result);

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Locale), nameof(Locale.GetItem))]
        private static bool ItemText(string str, ref string __result)
        {
            if (RoomContent.TryGetItem(str, out var item))
            {
                __result = item.Info.fullName;
                return false;
            }
            if (str == null || !str.EndsWith("dsc", System.StringComparison.Ordinal) ||
                !RoomContent.TryGetItem(str.Substring(0, str.Length - 3), out item)) return true;
            __result = item.Info.description;
            return false;
        }
    }
}
