using System.IO;
using System.Text;
using UnityEngine;

namespace ScavLib.input
{
    /// <summary>
    /// Centralized resolver for the ScavLib user-data tree:
    ///     <c>&lt;persistentDataPath&gt;/scavlib/mods/&lt;owner&gt;/...</c>
    ///
    /// Owner names are normalized to filesystem-safe lowercase tokens
    /// via <see cref="SafeOwnerName"/>. All path-producing methods
    /// route through this normalizer so a malformed owner string
    /// (containing slashes, colons, etc.) cannot escape the sandbox.
    ///
    /// Directories are NOT pre-created. Call <see cref="EnsureModDir"/>
    /// only at the moment you actually need to write a file.
    /// </summary>
    public static class ScavLibPaths
    {
        public static string UserDataRoot
            => Path.Combine(Application.persistentDataPath, "scavlib");

        public static string ModsRoot
            => Path.Combine(UserDataRoot, "mods");

        /// <summary>
        /// Filesystem path of a mod's private ScavLib sandbox folder.
        /// Returns null if owner cannot be safely normalized.
        /// </summary>
        public static string ModDataDir(string owner)
        {
            string safe = SafeOwnerName(owner);
            if (safe == null) return null;
            return Path.Combine(ModsRoot, safe);
        }

        /// <summary>Path to a mod's keybinds file (may not exist on disk).</summary>
        public static string KeybindsFile(string owner)
        {
            string dir = ModDataDir(owner);
            return dir == null ? null : Path.Combine(dir, "keybinds.json");
        }

        /// <summary>Create the mod sandbox folder on demand. Idempotent.</summary>
        public static string EnsureModDir(string owner)
        {
            string dir = ModDataDir(owner);
            if (dir == null) return null;
            try { Directory.CreateDirectory(dir); }
            catch (System.Exception ex)
            {
                ScavLibPlugin.Log.LogError(
                    $"[ScavLibPaths] Failed to create mod dir for '{owner}': {ex.Message}");
                return null;
            }
            return dir;
        }

        /// <summary>
        /// Lowercase + replace anything not in [a-z0-9_-] with '_'.
        /// Returns null if the result would be empty.
        /// </summary>
        public static string SafeOwnerName(string owner)
        {
            if (string.IsNullOrEmpty(owner)) return null;
            var sb = new StringBuilder(owner.Length);
            foreach (char c in owner)
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-')
                    sb.Append(c);
                else if (c >= 'A' && c <= 'Z')
                    sb.Append((char)(c + 32));
                else
                    sb.Append('_');
            }
            string s = sb.ToString();
            return s.Length == 0 ? null : s;
        }

        /// <summary>
        /// Same normalization as owner, applied to a local id. Local ids
        /// must not contain whitespace; we sanitize aggressively so
        /// FullId concatenation can never produce ambiguous strings.
        /// </summary>
        public static string SafeLocalId(string localId)
        {
            return SafeOwnerName(localId);
        }
    }
}
