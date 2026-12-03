using System.Reflection;
using HarmonyLib;

namespace ScavLib.compat.ccl
{
    // Keep the original Unity component layout when CCL materializes an SLA item.
    [HarmonyPatch]
    internal static class CclNativeItemTemplatePatch
    {
        private static MethodBase TargetMethod() => AccessTools.DeclaredMethod(
            CclContentBackend.ApiAssembly.GetType("CUCoreLib.Helpers.CustomInstantiate", true), "ChooseTemplateId");

        [HarmonyPrefix]
        private static bool Prefix(ItemInfo __0, ref string __result)
        {
            var template = CclContentBackend.ResolveNativeItemTemplate(__0);
            if (template == null) return true;
            __result = template;
            return false;
        }
    }
}
