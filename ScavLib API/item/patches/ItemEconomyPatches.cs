using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using ScavLib.compat.ccl;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ScavLib.item.patches
{
    internal static class ItemEconomyPatches
    {
        internal static bool Available { get; private set; }
        internal static readonly MethodInfo LoadResource = typeof(Resources).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(method => method.Name == nameof(Resources.Load) && !method.IsGenericMethod &&
                method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(new[] { typeof(string) }));

        internal static void Install()
        {
            var harmony = new Harmony("com.kanisuko.scavlib.economy");
            try
            {
                PatchLoot(harmony, AccessTools.DeclaredMethod(typeof(BuildingEntity), "CheckDamage") ??
                    AccessTools.DeclaredMethod(typeof(BuildingEntity), "Update"), nameof(BeforeBuilding), nameof(AfterLoot), nameof(BuildingLoot));
                PatchLoot(harmony, AccessTools.DeclaredMethod(typeof(CorpseScript), "Start"), nameof(BeforeCorpse), nameof(AfterCorpse),
                    CclContentBackend.Selected ? null : nameof(SpawnLoot));
                harmony.Patch(AccessTools.DeclaredMethod(typeof(TraderScript), nameof(TraderScript.GenerateInventory)),
                    prefix: new HarmonyMethod(typeof(ItemEconomyPatches), nameof(BeforeStock)) { priority = Priority.First },
                    postfix: new HarmonyMethod(typeof(ItemEconomyPatches), nameof(AfterStock)),
                    finalizer: new HarmonyMethod(typeof(ItemEconomyPatches), nameof(AfterLoot)));
                if (!CclContentBackend.Selected) harmony.PatchAll(typeof(TraderUiSpritePatch));
                Available = true;
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                ScavLibPlugin.Log.LogError($"[ScavLib] Item distribution integration unavailable: {ex}");
            }
        }

        private static void PatchLoot(Harmony harmony, MethodInfo native, string prefix, string finalizer, string transpiler)
        {
            harmony.Patch(native,
                prefix: new HarmonyMethod(typeof(ItemEconomyPatches), prefix) { priority = Priority.First, before = new[] { CclContentBackend.PluginGuid } },
                transpiler: transpiler == null ? null : new HarmonyMethod(typeof(ItemEconomyPatches), transpiler),
                finalizer: new HarmonyMethod(typeof(ItemEconomyPatches), finalizer));
        }

        private static void BeforeBuilding(BuildingEntity __instance, out ItemEconomy.PoolFrame __state)
        {
            __state = null;
            if (__instance.health >= .5f) return;
            string id = __instance.id;
            if (string.IsNullOrEmpty(id)) id = __instance.gameObject.name.Replace("(Clone)", "").Trim();
            __state = ItemEconomy.OpenLootPool(id);
        }

        private static bool BeforeCorpse(CorpseScript __instance, out (ItemEconomy.PoolFrame Frame, string[] Categories) __state)
        {
            __state = (__instance.animalCorpse ? null : ItemEconomy.OpenLootPool("corpse"), __instance.categories);
            if (__state.Frame == null || CclContentBackend.Selected) return true;
            __instance.categories = CategoriesWithLoot(__instance.categories);
            if (__instance.categories?.Length > 0) return true;
            // Keep the native mercenary interaction when there are no eligible corpse drops.
            if (PlayerCamera.main?.body?.charType == 2 && __instance.TryGetComponent<BuildingEntity>(out var building))
                building.cantHit = false;
            return false;
        }

        private static void AfterCorpse(CorpseScript __instance, (ItemEconomy.PoolFrame Frame, string[] Categories) __state)
        {
            if (__state.Frame == null) return;
            __instance.categories = __state.Categories;
            __state.Frame.Close();
        }

        private static void AfterLoot(ItemEconomy.PoolFrame __state) => __state?.Close();

        private static void BeforeStock(out ItemEconomy.PoolFrame __state) => __state = ItemEconomy.OpenLootPool("trader");

        private static void AfterStock(TraderScript __instance) => ItemEconomy.StartStock(__instance);

        private static IEnumerable<CodeInstruction> BuildingLoot(IEnumerable<CodeInstruction> instructions)
        {
            var type = typeof(BuildingEntity);
            var count = AccessTools.Field(type, nameof(BuildingEntity.guaranteedDropAmount));
            var categories = AccessTools.Field(type, nameof(BuildingEntity.itemCategoriesToAdd));
            var readCount = AccessTools.DeclaredMethod(typeof(ItemEconomyPatches), nameof(AvailableBuildingDrops));
            var readCategories = AccessTools.DeclaredMethod(typeof(ItemEconomyPatches), nameof(BuildingCategoriesWithLoot));
            var body = CclContentBackend.Selected ? instructions : SpawnLoot(instructions);
            foreach (var instruction in body)
            {
                if (instruction.opcode == OpCodes.Ldfld)
                {
                    MethodInfo reader = null;
                    if (Equals(instruction.operand, count)) reader = readCount;
                    else if (Equals(instruction.operand, categories)) reader = readCategories;
                    if (reader != null)
                    {
                        instruction.opcode = OpCodes.Call;
                        instruction.operand = reader;
                    }
                }
                yield return instruction;
            }
        }

        private static int AvailableBuildingDrops(BuildingEntity building) =>
            !ItemEconomy.HasScopedLootPool || building.itemCategoriesToAdd?.Any(HasEntries) == true ? building.guaranteedDropAmount : 0;

        private static string[] BuildingCategoriesWithLoot(BuildingEntity building) =>
            ItemEconomy.HasScopedLootPool ? CategoriesWithLoot(building.itemCategoriesToAdd) : building.itemCategoriesToAdd;

        private static string[] CategoriesWithLoot(string[] categories) =>
            categories == null || categories.All(HasEntries) ? categories : categories.Where(HasEntries).ToArray();

        private static bool HasEntries(string category) => category != null &&
            ItemLootPool.pool.TryGetValue(category, out var entries) && entries.Count != 0;

        private static IEnumerable<CodeInstruction> SpawnLoot(IEnumerable<CodeInstruction> instructions)
        {
            var instantiate = typeof(Object).GetMethods(BindingFlags.Static | BindingFlags.Public).Single(method =>
                method.Name == nameof(Object.Instantiate) && !method.IsGenericMethod &&
                method.GetParameters().Select(parameter => parameter.ParameterType)
                    .SequenceEqual(new[] { typeof(Object), typeof(Vector3), typeof(Quaternion) }));
            var replacement = AccessTools.DeclaredMethod(typeof(ItemEconomyPatches), nameof(InstantiateLoot));
            var code = instructions.ToList();
            int first = -1, replaced = 0;
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].Calls(LoadResource)) first = i;
                else if (first >= 0 && code[i].Calls(instantiate))
                {
                    code[first].opcode = OpCodes.Nop;
                    code[first].operand = null;
                    code[i].operand = replacement;
                    first = -1;
                    replaced++;
                }
            }
            if (replaced == 0) throw new InvalidOperationException("No native loot instantiation was found.");
            return code;
        }

        private static Object InstantiateLoot(string id, Vector3 position, Quaternion rotation) =>
            CustomItemRegistry.Contains(id)
                ? (Object)Utils.Create(id, position, rotation.eulerAngles.z)
                : Object.Instantiate(Resources.Load(id), position, rotation);
    }
}
