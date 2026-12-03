using HarmonyLib;

namespace ScavLib.i18n
{
    /// <summary>Injects mod translations during game locale and item initialization.</summary>
    [HarmonyPatch]
    public static class LocalePatches
    {
        [HarmonyPatch(typeof(Locale), nameof(Locale.LoadLanguage))]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        public static void Postfix_LoadLanguage()
        {
            // Load custom translations into the locale table.
            LocaleManager.PerformInjection();
            // Refresh the names of existing item instances.
            SyncModItemInstances();
        }

        [HarmonyPatch(typeof(Item), nameof(Item.SetupItems))]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        public static void Postfix_SetupItems() => SyncModItemInstances();

        public static void SyncModItemInstances()
        {
            if (Item.GlobalItems == null) return;
            foreach (string id in LocaleManager.ItemIds)
            {
                if (Item.GlobalItems.TryGetValue(id, out ItemInfo info))
                    ApplyItemText(id, info);
            }
        }

        internal static void ApplyItemText(string id, ItemInfo info)
        {
            if (LocaleManager.TryGetItemText(id, out var name)) info.fullName = name;
            if (LocaleManager.TryGetItemText(id + "dsc", out var description)) info.description = description;
        }
    }
}
