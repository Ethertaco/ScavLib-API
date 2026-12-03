using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ScavLib.compat.ccl;
using ScavLib.event_bus;
using UnityEngine;

namespace ScavLib.world
{
    /// <summary>Reports a definition published through either installed building registry.</summary>
    public sealed class BuildingRegisteredEvent : BusEvent
    {
        public string Id { get; }
        public PlaceableObjectDefinition Definition { get; }

        internal BuildingRegisteredEvent(string id, PlaceableObjectDefinition definition)
        {
            Id = id;
            Definition = definition;
        }
    }

    public static class WorldBuildings
    {
        private static readonly Dictionary<PlaceableObjectDefinition, GameObject> Templates =
            new Dictionary<PlaceableObjectDefinition, GameObject>();
        private static MethodInfo _cclPrefab;

        /// <summary>
        /// Looks up a stock or registered building prefab. Activate a clone of an inactive SLA prefab in a loaded
        /// authoritative world to spawn a free-standing instance at its exact position and rotation.
        /// </summary>
        public static bool TryGetPrefab(string id, out GameObject prefab)
        {
            prefab = null;
            if (string.IsNullOrWhiteSpace(id)) return false;
            if (PlaceableObjectDefinition.TryGetDefinition(id, out var definition))
            {
                prefab = Template(definition);
                return true;
            }
            if (_cclPrefab != null)
            {
                var args = new object[] { id, null };
                if (_cclPrefab.Invoke(null, args) is true && args[1] is GameObject ccl && ccl)
                {
                    prefab = ccl;
                    return true;
                }
            }
            var native = Resources.Load<GameObject>(id);
            if (!native || !native.GetComponent<BuildingEntity>()) return false;
            prefab = native;
            return true;
        }

        /// <summary>Spawns a stock or CCL building at the exact pose with native support checks disabled.</summary>
        public static bool TrySpawnNative(string id, Vector2 position, float degrees, out BuildingEntity instance)
        {
            instance = null;
            if (!PlaceableRuntime.IsAuthority || !event_bus.patches.GameplayObservation.InWorld ||
                !PlaceableRuntime.IsFinite(degrees) || !Inside(WorldGeneration.world, position) ||
                PlaceableObjectDefinition.TryGetDefinition(id, out _) || !TryGetPrefab(id, out var prefab) ||
                !prefab.TryGetComponent<BuildingEntity>(out _)) return false;
            var spawned = UnityEngine.Object.Instantiate(prefab, position, Quaternion.Euler(0f, 0f, degrees));
            instance = spawned.GetComponent<BuildingEntity>();
            instance.requireGround = false;
            if (!spawned.activeSelf) spawned.SetActive(true);
            return true;
        }

        /// <summary>Sets the native health value and runs the usual damage or destruction effects.</summary>
        public static bool TrySetHealth(BuildingEntity building, float health)
        {
            if (!building || !PlaceableRuntime.IsAuthority || !event_bus.patches.GameplayObservation.InWorld ||
                !PlaceableRuntime.IsFinite(health) || health < 0f) return false;
            if (building.TryGetComponent<PlacedWorldObject>(out var instance)) return instance.TrySetHealth(health);
            building.health = health;
            return true;
        }

        internal static bool Inside(WorldGeneration world, Vector2 point) => world &&
            Mathf.Abs(point.x) < world.halfWidth && Mathf.Abs(point.y) < world.halfHeight;

        internal static GameObject Template(PlaceableObjectDefinition definition)
        {
            if (!Templates.TryGetValue(definition, out var prefab) || !prefab)
            {
                prefab = new GameObject(definition.Name, typeof(SpriteRenderer));
                prefab.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(prefab);
                Templates[definition] = prefab;
                prefab.AddComponent<PlacedWorldObject>().PreparePrefab(definition);
            }
            return prefab;
        }

        internal static bool IsTemplate(PlaceableObjectDefinition definition, GameObject candidate) =>
            Templates.TryGetValue(definition, out var template) && template == candidate;

        internal static void RefreshTemplate(PlaceableObjectDefinition definition, bool keepsComponents)
        {
            if (!keepsComponents) ForgetTemplate(definition);
            else if (Templates.TryGetValue(definition, out var template) && template)
            {
                template.name = definition.Name;
                template.GetComponent<PlacedWorldObject>().PreparePrefab(definition);
            }
        }

        internal static void ForgetTemplate(PlaceableObjectDefinition definition)
        {
            if (!Templates.TryGetValue(definition, out var prefab)) return;
            Templates.Remove(definition);
            if (prefab) UnityEngine.Object.Destroy(prefab);
        }

        internal static void PublishRegistration(string id, PlaceableObjectDefinition definition)
        {
            if (EventBus.IsObserved<BuildingRegisteredEvent>()) EventBus.Post(new BuildingRegisteredEvent(id, definition));
        }

        internal static void BindCcl(Harmony harmony)
        {
            var assembly = CclContentBackend.ApiAssembly;
            var registry = assembly?.GetType("CUCoreLib.Registries.BuildingEntityRegistry");
            if (registry == null) return;
            _cclPrefab = registry.GetMethod("TryGetPrefab", new[] { typeof(string), typeof(GameObject).MakeByRefType() });
            var register = Array.Find(registry.GetMethods(BindingFlags.Public | BindingFlags.Static), method =>
            {
                var parameters = method.GetParameters();
                return method.Name == "Register" && parameters.Length == 2 && parameters[0].ParameterType == typeof(string);
            });
            if (register != null) harmony.Patch(register, postfix: new HarmonyMethod(typeof(WorldBuildings), nameof(AfterCclRegistration)));
        }

        private static void AfterCclRegistration(string __0)
        {
            if (!string.IsNullOrWhiteSpace(__0)) PublishRegistration(__0.Trim(), null);
        }
    }
}
