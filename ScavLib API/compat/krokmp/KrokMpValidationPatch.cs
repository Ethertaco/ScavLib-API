using HarmonyLib;
using KrokoshaCasualtiesMP;
using ScavLib.item;
using UnityEngine;

namespace ScavLib.compat.krokmp
{
    [HarmonyPatch(typeof(NetObjectRegistry), nameof(NetObjectRegistry.ObjectCanBeIgnoredForNetwork))]
    internal static class KrokMpValidationPatch
    {
        [HarmonyPrefix] // 使用 Prefix 抢先判定
        private static bool Prefix(GameObject obj, ref bool __result)
        {
            // 核心逻辑：只要带有 ScavLib 标签的对象，强制标记为“不可忽略”
            // 这样 KrokMP 就不会因为在 Resources 里找不到它而尝试销毁它
            if (obj != null && obj.TryGetComponent<CustomItemTag>(out _))
            {
                __result = false;
                return false; // 跳过原版逻辑，防止 KrokMP 的资源路径检查
            }
            return true; // 其他原版对象走 KrokMP 自己的判定
        }
    }
}
