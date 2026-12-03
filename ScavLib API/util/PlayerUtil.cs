using System.Collections.Generic;
using UnityEngine;
using ScavLib.compat.casmp;

namespace ScavLib.util
{
    /// <summary>
    /// Safe, null-protected wrappers around the player's <see cref="Body"/> component.
    /// All methods return safe default values (0, false, null) when no world is loaded —
    /// they will never throw a NullReferenceException.
    ///
    /// Two write paths are provided:
    ///   • Recommended path — methods that respect the game's internal logic
    ///     (animations, sounds, side effects). Use these by default.
    ///   • Raw path (suffix Raw) — direct field writes with Mathf.Clamp protection.
    ///     Bypass game logic intentionally. Use only when you know what you are doing.
    ///
    /// Player helpers are grouped by purpose across the partial class.
    ///   PlayerUtil.Vitals.cs       — vital sign reads (blood, heart, temperature, etc.)
    ///   PlayerUtil.States.cs       — state queries (alive, conscious, dying, etc.)
    ///   PlayerUtil.Drugs.cs        — drug component queries / removal
    ///   PlayerUtil.Appearance.cs   — disfigurement, eyes, mind-wipe, horrified level
    ///   PlayerUtil.Sleep.cs        — sleep quality timer
    ///   PlayerUtil.LastStand.cs    — last-stand state, antibiotic immunity
    ///   PlayerUtil.Recovery.cs     — Feed/Hydrate/HealAll and friends
    ///   PlayerUtil.RawWrites.cs    — direct field writes (Set*Raw)
    ///   PlayerUtil.Thresholds.cs   — named threshold constants
    /// </summary>
    public static partial class PlayerUtil
    {
        /// <summary>
        /// Give the player an item by resource ID.
        /// Spawns the item at the player's position and auto-picks it up.
        /// Returns the spawned GameObject, or null on failure.
        /// </summary>
        public static GameObject GiveItem(string id)
        {
            return GameUtil.SpawnAtPlayer(id);
        }

        /// <summary>Spawns and gives one item to an empty native slot on the world authority.</summary>
        public static bool TryGiveItem(string id, int slot, out Item item, Body recipient = null)
        {
            item = null;
            if (ReferenceEquals(recipient, null)) recipient = GameUtil.GetBody();
            if (!recipient || !recipient.alive || !GameUtil.IsWorldLoaded || WorldGeneration.world.generatingWorld ||
                TogetherSession.IsRemoteClient || recipient.slots == null || slot < 0 || slot >= recipient.slots.Length ||
                recipient.slots[slot] == null || recipient.HoldingItem(slot) || string.IsNullOrWhiteSpace(id) ||
                Item.GlobalItems == null || !Item.GlobalItems.TryGetValue(id, out var info) || info == null ||
                (info.onlyHoldInHands && !recipient.slots[slot].isHand))
                return false;
            var spawned = GameUtil.SpawnItem(id, recipient.transform.position);
            if (!spawned) return false;
            try
            {
                if (!spawned.TryGetComponent<Item>(out var created)) return false;
                recipient.PickUpItem(created, slot, force: true);
                if (recipient.GetItem(slot) != created) return false;
                item = created;
                return true;
            }
            finally { if (!item) Object.Destroy(spawned); }
        }

        /// <summary>
        /// Drop the first inventory item matching the given resource ID.
        /// Returns true if an item was found and dropped.
        /// </summary>
        public static bool TakeItem(string id)
        {
            var body = GameUtil.GetBody();
            if (body == null) return false;

            Item found;
            if (!body.FindByIdSurface(id, out found)) return false;

            body.DropItem(found);
            return true;
        }

        /// <summary>
        /// Returns true if the player has at least one item with the given ID
        /// anywhere in their surface inventory (slots + wearables).
        /// </summary>
        public static bool HasItem(string id)
        {
            var body = GameUtil.GetBody();
            if (body == null) return false;

            Item _;
            return body.FindByIdSurface(id, out _);
        }

        /// <summary>
        /// Get all items currently in the player's slot inventory (not wearables).
        /// Returns an empty list if not in game.
        /// </summary>
        public static List<Item> GetAllItems()
        {
            var body = GameUtil.GetBody();
            if (body == null) return new List<Item>();
            return body.GetAllItems();
        }

        /// <summary>
        /// Search the full inventory (including containers and wearables) for an
        /// item matching the given ID. Slower than <see cref="HasItem"/> but
        /// finds items nested inside backpacks and other containers.
        /// </summary>
        public static bool FindItemById(string id, out Item item)
        {
            item = null;
            var body = GameUtil.GetBody();
            if (body == null) return false;
            return body.FindByIdThorough(id, out item);
        }

        /// <summary>
        /// Search the full inventory by item tag. See <see cref="FindItemById"/>.
        /// </summary>
        public static bool FindItemByTag(string tag, out Item item)
        {
            item = null;
            var body = GameUtil.GetBody();
            if (body == null) return false;
            return body.FindByTagThorough(tag, out item);
        }
    }
}
