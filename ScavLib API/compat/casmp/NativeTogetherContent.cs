using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ScavLib.compat.ccl;
using ScavLib.item;
using ScavLib.item.patches;
using ScavLib.liquid;
using UnityEngine;

namespace ScavLib.compat.casmp
{
    /// <summary>Resolves local SLA definitions for Together sessions without a CCL content backend.</summary>
    internal static class NativeTogetherContent
    {
        private static FieldInfo _liquidIds;
        private static FieldInfo _liquidNames;
        private static FieldInfo _receivedLiquids;
        private static Func<object, byte> _receivedLiquidId;
        private static string[] _roomLiquidOrder, _previousLiquidOrder;

        internal static void Initialize()
        {
            if (TogetherMessages.Request == null || CclContentBackend.Selected) return;
            var harmony = new Harmony("com.kanisuko.scavlib.together.content");
            try
            {
                var together = TogetherSession.Assembly;
                var menu = together.GetType("Together.UIMainMenu", true);
                var syncInfo = together.GetType("Together.SyncInfo", true);
                var liquids = together.GetType("Together.Item_SetupItems_Listener", true);
                _liquidIds = AccessTools.Field(liquids, "LiquidIdRegistry") ??
                    throw new MissingFieldException(liquids.FullName, "LiquidIdRegistry");
                _liquidNames = AccessTools.Field(liquids, "LiquidNetIdToId") ??
                    throw new MissingFieldException(liquids.FullName, "LiquidNetIdToId");
                harmony.Patch(AccessTools.DeclaredMethod(syncInfo, "InstantiateResource",
                    new[] { typeof(string), typeof(Vector2).MakeByRefType() }), prefix: Patch(nameof(SpawnLocalItem)));
                _receivedLiquids = AccessTools.Field(syncInfo, "_liquidStack");
                var liquidEntry = _receivedLiquids.FieldType.GetGenericArguments()[0];
                var liquidId = AccessTools.Field(liquidEntry, "LiquidId");
                _receivedLiquidId = value => (byte)liquidId.GetValue(value);
                harmony.Patch(AccessTools.DeclaredMethod(syncInfo, "UpdateLiquids"), prefix: Patch(nameof(HasKnownLiquidSlots)));
                harmony.Patch(AccessTools.DeclaredMethod(liquids, "Postfix"), postfix: Patch(nameof(RefreshLiquidIds)));
                harmony.Patch(AccessTools.PropertyGetter(menu, "CoreLibLoaded"), postfix: Patch(nameof(AllowNativeMultiplayer)));
                DisableCclSkinIntegration(together);
                ScavLibPlugin.Log.LogInfo("[ScavLib] Together content: SLA native.");
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                _liquidIds = null;
                _liquidNames = null;
                ScavLibPlugin.Log.LogError($"[ScavLib] Native Together content could not start: {ex.GetBaseException().Message}");
            }
        }

        private static HarmonyMethod Patch(string name) => new HarmonyMethod(typeof(NativeTogetherContent), name);

        private static void AllowNativeMultiplayer(ref bool __result) => __result = true;

        private static void DisableCclSkinIntegration(Assembly together)
        {
            var harmony = new Harmony("com.kanisuko.scavlib.together.optional-skins");
            var skin = together.GetType("SpriteReplacerPlugin");
            var input = skin?.GetNestedType("InputListener", BindingFlags.NonPublic);
            if (skin == null || input == null) return;
            try
            {
                new Harmony("com.yourname.spritereplacer").UnpatchSelf();
                foreach (string callback in new[] { "OnSceneLoaded", "OnSceneUnloaded", "OnActiveSceneChanged" })
                {
                    var target = AccessTools.DeclaredMethod(skin, callback);
                    if (target != null) harmony.Patch(target, prefix: Patch(nameof(SkipCclSkinCallback)));
                }
                harmony.Patch(AccessTools.DeclaredMethod(input, "Update"), prefix: Patch(nameof(SkipCclSkinCallback)));
                var diagnostic = AccessTools.DeclaredMethod(together.GetType("SkinTrace"), "NoteDefaultLeak");
                if (diagnostic != null) harmony.Patch(diagnostic, prefix: Patch(nameof(SkipCclSkinCallback)));
                // The native medical panel applies its stock portraits before this optional skin callback.
                var woundSkins = together.GetType("WoundViewIntegration");
                var applyWoundSkins = woundSkins == null ? null : AccessTools.DeclaredMethod(woundSkins, "Apply", new[] { typeof(WoundView) });
                if (applyWoundSkins != null) harmony.Patch(applyWoundSkins, prefix: Patch(nameof(SkipCclSkinCallback)));
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                ScavLibPlugin.Log.LogWarning($"[ScavLib] Could not suspend Together's CCL-dependent skin callbacks: {ex.GetBaseException().Message}");
            }
        }

        private static bool SkipCclSkinCallback() => false;

        private static bool SpawnLocalItem(string __0, ref Vector2 __1, ref GameObject __result)
        {
            if (string.IsNullOrEmpty(__0) || !CustomItemRegistry.TryGet(__0, out var item)) return true;
            if (!UtilsCreatePatch.TrySpawnAt(__0, item, __1, Quaternion.identity, out __result)) return true;
            TogetherRoomSync.StripReplicaContainer(__result);
            return false;
        }

        internal static void RefreshLobbyLiquids()
        {
            if (_liquidIds != null && !TogetherSession.IsRunning) RefreshLiquidIds();
        }

        internal static string[] CaptureRoomLiquidOrder() => (_liquidNames?.GetValue(null) as string[])?.ToArray();

        internal static Action ApplyRoomLiquidOrder(string[] names)
        {
            if (_liquidNames == null || names == null) return null;
            _previousLiquidOrder = CaptureRoomLiquidOrder();
            _roomLiquidOrder = names;
            RefreshLiquidIds();
            return () =>
            {
                var previous = _previousLiquidOrder;
                _previousLiquidOrder = _roomLiquidOrder = null;
                if (previous != null) WriteLiquidIds(previous);
            };
        }

        private static bool HasKnownLiquidSlots(object __instance)
        {
            if (!TogetherSession.IsRemoteClient) return true;
            var names = _liquidNames.GetValue(null) as string[];
            if (names == null || !(_receivedLiquids.GetValue(__instance) is IEnumerable liquids)) return true;
            foreach (var liquid in liquids)
            {
                byte index = _receivedLiquidId(liquid);
                if (index >= names.Length || names[index] == null || !Liquids.Registry.ContainsKey(names[index])) return false;
                if (_roomLiquidOrder == null && TogetherRoomSync.WaitingForRoomContent && CustomLiquidRegistry.Contains(names[index]))
                    return false;
            }
            return true;
        }

        private static void RefreshLiquidIds()
        {
            var original = (string[])_liquidNames.GetValue(null);
            if (original == null) return;
            if (_roomLiquidOrder != null) { WriteLiquidIds(_roomLiquidOrder); return; }

            // Keep native IDs stable and put SLA definitions in the same order on both peers.
            var names = original.Where(id => !CustomLiquidRegistry.Contains(id))
                .Concat(Liquids.Registry.Keys.Where(CustomLiquidRegistry.Contains).OrderBy(id => id, StringComparer.Ordinal)).ToArray();
            if (names.Length > byte.MaxValue + 1)
            {
                ScavLibPlugin.Log.LogWarning("[ScavLib] Together's liquid table is full. Reduce the registered liquid count.");
                return;
            }
            WriteLiquidIds(names);
        }

        private static void WriteLiquidIds(string[] names)
        {
            var ids = (Dictionary<string, byte>)_liquidIds.GetValue(null);
            if (ids == null) return;
            ids.Clear();
            for (int index = 0; index < names.Length; index++)
                if (Liquids.Registry.ContainsKey(names[index])) ids.Add(names[index], (byte)index);
            _liquidNames.SetValue(null, names);
        }
    }
}
