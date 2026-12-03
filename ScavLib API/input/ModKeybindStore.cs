using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace ScavLib.input
{
    /// <summary>
    /// Per-mod keybinds.json read/write helper.
    ///
    /// File schema:
    ///     {
    ///       "dash": "G",
    ///       "hookshot": "H"
    ///     }
    ///
    /// Keys are LocalIds (not FullIds — the mod folder name already
    /// disambiguates by owner). Values are <see cref="KeyCode"/> names
    /// as produced by KeyCode.ToString(); parsing tolerates unknown
    /// names by falling back to KeyCode.None.
    ///
    /// Writes are atomic: data goes to a sibling .tmp file first, then
    /// replaces the live file. If parsing the existing file fails the
    /// store treats it as empty and a subsequent write rewrites it.
    /// </summary>
    internal static class ModKeybindStore
    {
        // owner (lowercased) → (localId → KeyCode)
        private static readonly Dictionary<string, Dictionary<string, KeyCode>> _cache
            = new Dictionary<string, Dictionary<string, KeyCode>>();

        /// <summary>
        /// Read all keybinds for the given owner. First call loads from
        /// disk and caches; subsequent calls return cached state.
        /// </summary>
        internal static Dictionary<string, KeyCode> Load(string owner)
        {
            string safe = ScavLibPaths.SafeOwnerName(owner);
            if (safe == null) return new Dictionary<string, KeyCode>();

            if (_cache.TryGetValue(safe, out var cached)) return cached;

            var dict = new Dictionary<string, KeyCode>();
            string path = ScavLibPaths.KeybindsFile(owner);
            if (path != null && File.Exists(path))
            {
                try
                {
                    string json = File.ReadAllText(path);
                    var parsed = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
                    if (parsed != null)
                    {
                        foreach (var kv in parsed)
                        {
                            if (System.Enum.TryParse<KeyCode>(kv.Value, out var kc))
                                dict[kv.Key] = kc;
                            else
                                dict[kv.Key] = KeyCode.None;
                        }
                    }
                }
                catch (System.Exception ex)
                {
                    ScavLibPlugin.Log.LogError(
                        $"[ModKeybindStore] Failed to parse '{path}': {ex.Message}. " +
                        $"Treating as empty; next save will rewrite.");
                }
            }

            _cache[safe] = dict;
            return dict;
        }

        /// <summary>
        /// Try to read a single localId. Returns true and outputs the
        /// stored KeyCode if present.
        /// </summary>
        internal static bool TryGet(string owner, string localId, out KeyCode value)
        {
            value = KeyCode.None;
            string safeLocal = ScavLibPaths.SafeLocalId(localId);
            if (safeLocal == null) return false;

            var dict = Load(owner);
            return dict.TryGetValue(safeLocal, out value);
        }

        /// <summary>
        /// Persist a single localId → KeyCode pair. Atomic. Creates the
        /// mod folder on demand. Silently logs and returns on IO error.
        /// </summary>
        internal static void Save(string owner, string localId, KeyCode value)
        {
            string safeLocal = ScavLibPaths.SafeLocalId(localId);
            if (safeLocal == null) return;

            var dict = Load(owner);
            dict[safeLocal] = value;

            string dir = ScavLibPaths.EnsureModDir(owner);
            if (dir == null) return;
            string path = ScavLibPaths.KeybindsFile(owner);
            if (path == null) return;

            // Serialize as string-name dict for human readability.
            var serializable = new Dictionary<string, string>(dict.Count);
            foreach (var kv in dict) serializable[kv.Key] = kv.Value.ToString();

            try
            {
                string json = JsonConvert.SerializeObject(serializable, Formatting.Indented);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, json);

                if (File.Exists(path))
                    File.Replace(tmp, path, null);
                else
                    File.Move(tmp, path);
            }
            catch (System.Exception ex)
            {
                ScavLibPlugin.Log.LogError(
                    $"[ModKeybindStore] Failed to write '{path}': {ex.Message}");
            }
        }
    }
}
