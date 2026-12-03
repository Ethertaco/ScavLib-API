using System.Collections.Generic;
using UnityEngine;

namespace ScavLib.util
{
    /// <summary>
    /// World-space item utilities. Complements PlayerUtil, which handles
    /// items already in the player's inventory.
    ///
    /// Use these for: scanning items near a position, modifying an existing
    /// Item instance's condition or favourite flag, destroying items, and
    /// querying the global ItemInfo registry.
    /// </summary>
    public static class ItemUtil
    {
        // World scanning

        /// <summary>
        /// Find all Item instances within a given radius of a world position.
        /// Searches every Item in the scene — fine for radii up to a chunk
        /// or two, but avoid calling this every frame for huge ranges.
        /// </summary>
        /// <param name="center">World-space center.</param>
        /// <param name="radius">Search radius in world units.</param>
        /// <param name="includeContained">
        /// If true, items inside containers are also considered.
        /// If false (default), only loose items in the world are returned.
        /// </param>
        public static List<Item> FindNearby(Vector2 center, float radius, bool includeContained = false)
        {
            var result = new List<Item>();
            if (radius <= 0f) return result;

            float sqr = radius * radius;
            var all = Object.FindObjectsOfType<Item>();
            foreach (var item in all)
            {
                if (item == null) continue;
                if (!includeContained && item.ParentContainer() != null) continue;

                float d = ((Vector2)item.transform.position - center).sqrMagnitude;
                if (d <= sqr) result.Add(item);
            }
            return result;
        }

        /// <summary>
        /// Find the single closest Item to a world position, or null if none exist.
        /// </summary>
        public static Item FindClosest(Vector2 center, float maxRadius = float.MaxValue, bool includeContained = false)
        {
            Item best = null;
            float bestSqr = maxRadius * maxRadius;

            var all = Object.FindObjectsOfType<Item>();
            foreach (var item in all)
            {
                if (item == null) continue;
                if (!includeContained && item.ParentContainer() != null) continue;

                float d = ((Vector2)item.transform.position - center).sqrMagnitude;
                if (d < bestSqr)
                {
                    bestSqr = d;
                    best = item;
                }
            }
            return best;
        }

        // Instance manipulation

        /// <summary>
        /// Set an item's condition (durability, 0~1) safely.
        /// Uses Item.SetCondition() under the hood, which correctly drains
        /// liquid container contents proportionally — direct field writes
        /// would not.
        /// </summary>
        public static void SetCondition(Item item, float condition)
        {
            if (item == null) return;
            item.SetCondition(Mathf.Clamp01(condition));
        }

        /// <summary>
        /// Repair an item to full condition.
        /// </summary>
        public static void Repair(Item item)
        {
            SetCondition(item, 1f);
        }

        /// <summary>
        /// Mark or unmark an item as favourited.
        /// </summary>
        public static void SetFavourited(Item item, bool favourited)
        {
            if (item == null) return;
            item.favourited = favourited;
        }

        /// <summary>
        /// Destroy an Item instance, removing it from any container it might
        /// be in. The GameObject is destroyed at end of frame.
        /// </summary>
        public static void Destroy(Item item)
        {
            if (item == null) return;

            var parent = item.ParentContainer();
            if (parent != null)
            {
                // Detach from container so the container's bookkeeping stays
                // consistent. Setting parent to null is the simplest way; the
                // game's Update loop will then destroy the orphan.
                item.transform.SetParent(null, true);
            }

            Object.Destroy(item.gameObject);
        }

        // Global registry queries

        /// <summary>
        /// Look up an ItemInfo definition from the global item registry.
        /// Returns null if the ID is unknown.
        /// </summary>
        public static ItemInfo GetInfo(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (Item.GlobalItems == null) return null;
            return Item.GlobalItems.TryGetValue(id, out var info) ? info : null;
        }

        /// <summary>
        /// True if the given item ID is registered in the global registry.
        /// </summary>
        public static bool IsKnownId(string id)
        {
            return GetInfo(id) != null;
        }

        /// <summary>
        /// Get all registered item IDs. The returned collection is a snapshot
        /// — modifying it does not affect the registry.
        /// </summary>
        public static IEnumerable<string> GetAllIds()
        {
            if (Item.GlobalItems == null) return System.Linq.Enumerable.Empty<string>();
            return new List<string>(Item.GlobalItems.Keys);
        }
    }
}
