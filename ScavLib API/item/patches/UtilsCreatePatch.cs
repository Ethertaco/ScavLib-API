using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ScavLib.item.patches
{
    /// <summary>Spawns registered custom items through the game's item factory.</summary>
    /// <remarks>
    /// A template is briefly deactivated so the new instance can receive its
    /// custom ID and sprite before its components run Awake. Item components
    /// such as liquid containers read their final ItemInfo during Awake.
    /// A finally block restores the template's original active state.
    /// Unregistered IDs continue through the normal factory path.
    /// </remarks>
    internal static class UtilsCreatePatch
    {
        private static readonly Dictionary<string, (CustomItem Definition, GameObject Prefab)> PreviewTemplates =
            new Dictionary<string, (CustomItem, GameObject)>(StringComparer.OrdinalIgnoreCase);
        private static Transform _previewRoot;

        internal static GameObject GetPreview(CustomItem item)
        {
            if (PreviewTemplates.TryGetValue(item.Id, out var entry) && ReferenceEquals(entry.Definition, item) && entry.Prefab)
                return entry.Prefab;
            ForgetPreview(item.Id);
            if (!(PrefabTemplateCache.Resolve(item.TemplateId) is GameObject original) || !original) return null;
            if (!_previewRoot)
            {
                var root = new GameObject("ScavLib item previews") { hideFlags = HideFlags.HideAndDontSave };
                root.SetActive(false);
                Object.DontDestroyOnLoad(root);
                _previewRoot = root.transform;
            }
            var prefab = Object.Instantiate(original, _previewRoot, false);
            prefab.SetActive(false);
            FinishSpawn(prefab, item, item.Id);
            PreviewTemplates.Add(item.Id, (item, prefab));
            return prefab;
        }

        internal static bool IsPreview(Transform item) => _previewRoot && item.IsChildOf(_previewRoot);

        internal static void ForgetPreview(string id)
        {
            if (!PreviewTemplates.TryGetValue(id, out var entry)) return;
            PreviewTemplates.Remove(id);
            if (entry.Prefab) Object.Destroy(entry.Prefab);
        }

        [HarmonyPatch(typeof(Utils), nameof(Utils.Create),
            new[] { typeof(string), typeof(Vector2), typeof(float) })]
        internal static class PosRot
        {
            [HarmonyPrefix]
            [HarmonyPriority(Priority.Low)]
            private static bool Prefix(string id, Vector2 pos, float rot, ref GameObject __result)
            {
                return !CustomItemRegistry.TryGet(id, out var custom) ||
                    !TrySpawnAt(id, custom, pos, Quaternion.Euler(0f, 0f, rot), out __result);
            }
        }

        internal static bool TrySpawnAt(string id, CustomItem custom, Vector3 position, Quaternion rotation, out GameObject instance)
        {
            var template = PrefabTemplateCache.Resolve(custom.TemplateId);
            if (template == null)
            {
                instance = null;
                return false;
            }

            instance = InstantiateDeferred(template, source => Object.Instantiate(source, position, rotation) as GameObject,
                custom, id);
            return true;
        }

        [HarmonyPatch(typeof(Utils), nameof(Utils.Create),
            new[] { typeof(string), typeof(Transform) })]
        internal static class Parented
        {
            [HarmonyPrefix]
            [HarmonyPriority(Priority.Low)]
            private static bool Prefix(string id, Transform trans, ref GameObject __result)
            {
                return !CustomItemRegistry.TryGet(id, out var custom) || !TrySpawnUnder(id, custom, trans, out __result);
            }
        }

        internal static bool TrySpawnUnder(string id, CustomItem custom, Transform parent, out GameObject instance)
        {
            var template = PrefabTemplateCache.Resolve(custom.TemplateId);
            instance = template == null ? null : InstantiateDeferred(template,
                source => Object.Instantiate(source, parent) as GameObject, custom, id);
            return template != null;
        }

        // Deferred-Awake clone: disable source prefab, instantiate,
        // patch identity fields, then activate clone so Awake runs
        // exactly once with the final mod id.
        private static GameObject InstantiateDeferred(
            Object templateObj,
            System.Func<Object, GameObject> instantiator,
            CustomItem custom, string id)
        {
            // Resources can return non-GameObject Objects in pathological
            // cases. We only need to suspend Awake when the source carries
            // a Unity activeSelf flag (i.e. is a GameObject). Otherwise
            // we just clone normally — components on a non-GameObject
            // template can't have an Item-id-dependent Awake to begin with.
            var prefabGO = templateObj as GameObject;

            if (prefabGO == null)
            {
                var fallback = instantiator(templateObj);
                FinishSpawn(fallback, custom, id);
                RunSpawnHooks(fallback, custom);
                return fallback;
            }

            bool prefabWasActive = prefabGO.activeSelf;
            GameObject clone = null;

            try
            {
                // Suspend Awake on the upcoming clone by making the source
                // inactive. The clone inherits the inactive state.
                if (prefabWasActive) prefabGO.SetActive(false);

                clone = instantiator(prefabGO);
                if (clone == null)
                {
                    ScavLibPlugin.Log.LogError(
                        $"[UtilsCreatePatch] Object.Instantiate returned null for '{id}'.");
                    return null;
                }

                // Patch identity fields BEFORE the clone activates so
                // every Awake-time Item.Stats read sees the mod ItemInfo.
                FinishSpawn(clone, custom, id);

                // Activate the clone. Awake fires here, exactly once,
                // with the final id already in place.
                clone.SetActive(true);

                RunSpawnHooks(clone, custom);
            }
            finally
            {
                // Always restore the prefab's active flag, even if
                // FinishSpawn or OnSpawn threw. The prefab is shared
                // template state and must survive this call unchanged.
                if (prefabWasActive && prefabGO != null) prefabGO.SetActive(true);
            }

            return clone;
        }

        /// <summary>
        /// Apply identity fields (name, sprite, item.id, liquid fill sprite)
        /// and attach the CustomItemTag. Safe to call on an inactive clone.
        /// </summary>
        private static void FinishSpawn(GameObject go, CustomItem custom, string id)
        {
            if (go == null) return;

            try
            {
                go.name = id;

                if (custom.Sprite != null &&
                    go.TryGetComponent<SpriteRenderer>(out var sr))
                    sr.sprite = custom.Sprite;

                if (go.TryGetComponent<Item>(out var item))
                    item.id = id;

                if (custom.LiquidFillSprite != null &&
                    go.TryGetComponent<WaterContainerItem>(out var wc))
                    wc.fillSprite = custom.LiquidFillSprite;

                AdvancedItemPatches.PrepareWearable(go, custom.Advanced);

                var tag = go.AddComponent<CustomItemTag>();
                tag.CustomItemId = id;
                tag.Owner = custom.Owner;
                if (network.RoomContent.TryGetItem(id, out var roomItem) && ReferenceEquals(roomItem, custom))
                    tag.RoomItemInfo = roomItem.Info;
            }
            catch (System.Exception ex)
            {
                ScavLibPlugin.Log.LogError(
                    $"[UtilsCreatePatch] Failed finishing spawn of '{id}': {ex}");
            }
        }

        private static void RunSpawnHooks(GameObject go, CustomItem custom)
        {
            if (go == null) return;
            foreach (var component in custom.SpawnComponents)
            {
                try
                {
                    if (go.GetComponent(component) == null)
                        go.AddComponent(component);
                }
                catch (System.Exception ex)
                {
                    ScavLibPlugin.Log.LogError($"[UtilsCreatePatch] Could not attach '{component.FullName}' to '{custom.Id}': {ex}");
                }
            }
            custom.RunSpawnHook(go);
        }
    }
}
