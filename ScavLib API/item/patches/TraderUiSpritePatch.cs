using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace ScavLib.item.patches
{
    /// <summary>Keeps the native trade panel and resolves SLA items through their registered templates.</summary>
    [HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.RefreshTraderInventories))]
    internal static class TraderUiSpritePatch
    {
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> UseItemTemplate(IEnumerable<CodeInstruction> instructions)
        {
            var replacement = AccessTools.DeclaredMethod(typeof(TraderUiSpritePatch), nameof(ResolvePrefab));
            return new CodeMatcher(instructions)
                .MatchForward(false, new CodeMatch(instruction => instruction.Calls(ItemEconomyPatches.LoadResource)))
                .ThrowIfInvalid("Native trader item resources could not be located.")
                .SetOperandAndAdvance(replacement).InstructionEnumeration();
        }

        private static Object ResolvePrefab(string id) =>
            Resources.Load(CustomItemRegistry.TryGet(id, out var custom) ? custom.TemplateId : id);

        [HarmonyPrefix]
        private static void Before(PlayerCamera __instance, out int __state) =>
            __state = __instance.traderInventory ? __instance.traderInventory.childCount : 0;

        [HarmonyPostfix]
        private static void After(PlayerCamera __instance, int __state)
        {
            var trader = __instance.currentTrader;
            if (!trader || trader.items == null || !__instance.traderInventory || !__instance.tradeMenu.activeSelf) return;
            var rows = trader.items.Where(item => item != null && !trader.collapsedCategories.Contains(item.preference)).ToArray();
            int row = 0;
            for (int i = __state; i < __instance.traderInventory.childCount && row < rows.Length; i++)
            {
                var panel = __instance.traderInventory.GetChild(i);
                if (panel.childCount < 2 || panel.name.IndexOf("TraderItemPanel", StringComparison.Ordinal) < 0) continue;
                var item = rows[row++];
                if (!CustomItemRegistry.TryGet(item.id, out var custom) || !custom.Sprite) continue;
                SetSprite(panel.GetChild(1).GetComponent<Image>(), custom.Sprite);
                var fill = panel.GetChild(0).GetComponent<Image>();
                if (fill && fill.enabled && custom.LiquidFillSprite) SetSprite(fill, custom.LiquidFillSprite);
            }
        }

        private static void SetSprite(Image image, Sprite sprite)
        {
            if (!image) return;
            image.sprite = sprite;
            image.rectTransform.sizeDelta = PlayerCamera.ImageSizeDelta(sprite.texture, 8f, 64f);
        }
    }
}
