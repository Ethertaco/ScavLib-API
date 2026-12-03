using System.Collections;
using ScavLib.assets;
using ScavLib.bootstrap;
using ScavLib.compat.ccl;
using ScavLib.event_bus.patches;
using ScavLib.item;
using ScavLib.item.patches;
using ScavLib.network;
using ScavLib.world;
using UnityEngine;

namespace ScavLib.util
{
    /// <summary>
    /// Safe wrappers around common game-state operations.
    /// All methods handle null game state gracefully — safe to call from main menu.
    /// </summary>
    public static class GameUtil
    {
        // World / Player State

        /// <summary>
        /// True if a game world is currently loaded (i.e. player exists).
        /// Returns false in the main menu.
        /// </summary>
        public static bool IsInGame => PlayerCamera.main != null;

        /// <summary>
        /// True if the world generation system reports a loaded world.
        /// This is a stricter check than IsInGame — it specifically asks
        /// the WorldGeneration system whether the world data is present.
        /// </summary>
        public static bool IsWorldLoaded =>
            WorldGeneration.world != null && WorldGeneration.world.worldExists;

        /// <summary>
        /// Get the WorldGeneration instance, or null if not loaded.
        /// </summary>
        public static WorldGeneration GetWorld()
        {
            return WorldGeneration.world;
        }

        /// <summary>
        /// Get the player's Body, or null if not in game.
        /// </summary>
        public static Body GetBody()
        {
            return PlayerCamera.main != null ? PlayerCamera.main.body : null;
        }

        /// <summary>
        /// Try to get the player's Body.
        /// </summary>
        /// <returns>True if Body is available, false otherwise.</returns>
        public static bool TryGetBody(out Body body)
        {
            body = GetBody();
            return body != null;
        }

        /// <summary>
        /// Get the player's world position, or Vector2.zero if not in game.
        /// </summary>
        public static Vector2 GetPlayerPosition()
        {
            var body = GetBody();
            return body != null ? (Vector2)body.transform.position : Vector2.zero;
        }

        /// <summary>Reads the item under the game's current pointer, including inventory slots.</summary>
        public static bool TryGetHoveredItem(out Item item) => ItemPointerEvents.TryGetHovered(out item);

        /// <summary>Reads the world point used by the local body for aiming and throwing.</summary>
        public static bool TryGetAimPosition(out Vector2 position)
        {
            position = default;
            if (!TryGetBody(out var body)) return false;
            position = body.targetLookPos;
            return true;
        }

        /// <summary>Starts a Unity coroutine that can continue across scene changes.</summary>
        public static Coroutine StartCoroutine(IEnumerator routine) => DevelopmentHost.Run(routine);

        /// <summary>Stops a coroutine started by ScavLib's persistent Unity host.</summary>
        public static void StopCoroutine(Coroutine routine) => DevelopmentHost.Stop(routine);

        // Item Spawning

        /// <summary>Finds the native or registered prefab for an ID without spawning it in the world.</summary>
        /// <remarks>Prefab references belong to their registry. Use SpawnItem to run the registered spawn behavior.</remarks>
        public static bool TryGetPrefab(string id, out GameObject prefab)
        {
            prefab = null;
            if (string.IsNullOrWhiteSpace(id)) return false;
            if (RoomContent.TryGetItem(id, out var roomItem))
                prefab = UtilsCreatePatch.GetPreview(roomItem);
            else if (CclContentBackend.TryGetItemPrefab(id, out prefab))
                return true;
            else if (CustomItemRegistry.TryGet(id, out var item))
                prefab = UtilsCreatePatch.GetPreview(item);
            else if (WorldBuildings.TryGetPrefab(id, out prefab) || TryGetModAsset(id, out prefab))
                return true;
            else
                prefab = Resources.Load<GameObject>(id);
            return prefab != null;
        }

        /// <summary>Gets a static icon for a native or registered item, prefab or sprite ID.</summary>
        public static bool TryGetIcon(string id, out Sprite sprite)
        {
            sprite = null;
            if (string.IsNullOrWhiteSpace(id)) return false;
            bool room = RoomContent.TryGetItem(id, out var item);
            if (room || CustomItemRegistry.TryGet(id, out item))
            {
                sprite = item.Art?.Icon?.Frames[0].Sprite;
                if (sprite) return true;
                if (room && item.Sprite) { sprite = item.Sprite; return true; }
            }
            if (CclContentBackend.TryGetItemIcon(id, out sprite) || TryGetModAsset(id, out sprite)) return true;
            if (TryGetPrefab(id, out var prefab))
            {
                var renderer = prefab.GetComponent<SpriteRenderer>() ?? prefab.GetComponentInChildren<SpriteRenderer>(true);
                if (renderer && renderer.sprite) { sprite = renderer.sprite; return true; }
            }
            sprite = Resources.Load<Sprite>(id);
            return sprite != null;
        }

        private static bool TryGetModAsset<T>(string id, out T asset) where T : Object
        {
            int delimiter = id.IndexOf(':');
            asset = null;
            return delimiter > 0 && delimiter < id.Length - 1 &&
                ModAssets.TryGet(id.Substring(0, delimiter), id.Substring(delimiter + 1), out asset);
        }

        /// <summary>
        /// Spawn an item or building at a given world position.
        /// </summary>
        /// <param name="id">Resource ID (e.g. "bandage", "rifle"). Same IDs used by the spawn command.</param>
        /// <param name="position">World position.</param>
        /// <param name="rotation">Rotation in degrees. Defaults to 0.</param>
        /// <returns>Spawned GameObject, or null if id is invalid / world not loaded.</returns>
        public static GameObject SpawnItem(string id, Vector2 position, float rotation = 0f)
        {
            if (!IsInGame)
            {
                ScavLibPlugin.Log.LogWarning($"[GameUtil] SpawnItem('{id}') called but no world is loaded.");
                return null;
            }

            var go = Utils.Create(id, position, rotation);
            if (go == null)
                ScavLibPlugin.Log.LogWarning($"[GameUtil] Failed to spawn '{id}' — resource not found.");

            return go;
        }

        /// <summary>
        /// Spawn an item at a Transform's position, copying its rotation as well.
        /// </summary>
        public static GameObject SpawnItemAt(string id, Transform target)
        {
            if (target == null) return null;
            return SpawnItem(id, target.position, target.eulerAngles.z);
        }

        /// <summary>
        /// Spawn an item at the player's position and auto-pick it up if possible.
        /// </summary>
        /// <param name="id">Item resource ID.</param>
        /// <returns>Spawned GameObject, or null on failure.</returns>
        public static GameObject SpawnAtPlayer(string id)
        {
            if (!TryGetBody(out var body)) return null;

            var go = SpawnItem(id, body.transform.position);
            if (go == null) return null;

            if (go.TryGetComponent<Item>(out var item))
                body.AutoPickUpItem(item);

            return go;
        }

        // Output

        /// <summary>
        /// Log a message to the in-game developer console.
        /// Safe to call before the console is initialized — message is silently dropped.
        ///
        /// Multi-line messages are now split on '\n' (and stripped of
        /// any '\r' from CRLF line endings) and emitted one console line per
        /// line. The game's 'log' command tokenizes its input on spaces and
        /// would otherwise lose everything after the first newline.
        ///
        /// Note: The game console also collapses runs of spaces inside a
        /// single line, so don't rely on multiple consecutive spaces for
        /// alignment in your log output.
        /// </summary>
        public static void Log(string message)
        {
            if (ConsoleScript.instance == null) return;
            if (message == null) return;

            // Fast path: single-line message, no allocations.
            if (message.IndexOf('\n') < 0 && message.IndexOf('\r') < 0)
            {
                ConsoleScript.instance.ExecuteCommand("log " + message);
                return;
            }

            var lines = message.Split('\n');
            foreach (var rawLine in lines)
            {
                // Trim trailing '\r' (CRLF) but preserve internal whitespace.
                string line = rawLine.EndsWith("\r")
                    ? rawLine.Substring(0, rawLine.Length - 1)
                    : rawLine;

                // Skip purely empty lines so we don't pepper the console
                // with blank rows on accidental double newlines.
                if (line.Length == 0) continue;

                ConsoleScript.instance.ExecuteCommand("log " + line);
            }
        }

        /// <summary>
        /// Show an in-game alert popup to the player.
        /// </summary>
        /// <param name="text">Alert message.</param>
        /// <param name="important">If true, displays prominently in the center of screen.</param>
        public static void Alert(string text, bool important = false)
        {
            if (PlayerCamera.main == null) return;
            PlayerCamera.main.DoAlert(text, important);
        }

        /// <summary>
        /// Show an in-game alert AND log the same message to the console.
        /// Useful for events you want both visible to the player and recoverable
        /// from the console scrollback.
        /// </summary>
        public static void Notify(string text, bool important = false)
        {
            Alert(text, important);
            Log(text);
        }

        // UI

        /// <summary>
        /// True if the mouse is currently hovering over a game UI element.
        /// Use this in your menus to avoid intercepting clicks meant for the game.
        /// </summary>
        public static bool IsPointerOverUI()
        {
            return UIUtil.IsPointerOverUIElement();
        }
    }
}
