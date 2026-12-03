using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using BepInEx;
using ScavLib.compat.casmp;
using UnityEngine;

namespace ScavLib.content
{
    /// <summary>Loads explicitly registered development files on Unity's main thread.</summary>
    public static class HotReload
    {
        private static readonly Dictionary<string, HotReloadSource> Sources =
            new Dictionary<string, HotReloadSource>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, (BaseUnityPlugin Plugin, MethodInfo Method, Action Clear)> AwakeEntries =
            new Dictionary<string, (BaseUnityPlugin, MethodInfo, Action)>(StringComparer.OrdinalIgnoreCase);
        private static bool _replayingAwake;
        private static int _mainThread;
        private static float _nextPoll;

        internal static void Initialize() => _mainThread = Thread.CurrentThread.ManagedThreadId;

        /// <summary>Watches a file that tunes existing SLA item, liquid, recipe, placeable and locale definitions.</summary>
        public static HotReloadSource WatchContent(string owner, string path, bool automatic = true) =>
            Add(new HotReloadFile<ContentTuning>(owner, "content", path, automatic,
                bytes => ContentTuning.Parse(owner, bytes), tuning => tuning.Apply(), null,
                () => item.CustomItemRegistry.ItemsInitialized && Recipes.recipes != null));

        /// <summary>Loads a named IHotReloadContent entry from a rebuilt DLL when the single-player catalogs are ready.</summary>
        public static HotReloadSource WatchAssembly(string owner, string path, string entryType, bool automatic = true) =>
            Add(new HotReloadAssembly(ContentRegistrationResult.ResolveOwner(owner), path, entryType, automatic));

        /// <summary>Watches the content declaration in a rebuilt plugin DLL while its running plugin instance stays active.</summary>
        public static HotReloadSource WatchPlugin(BaseUnityPlugin plugin, string method, string rebuiltPath = null, bool automatic = true) =>
            WatchPluginEntry(plugin, method, rebuiltPath, automatic, replayRegistrations: false);

        /// <summary>Replays marked content registration methods from a rebuilt plugin DLL.</summary>
        /// <param name="plugin">The running plugin that owns the declarations.</param>
        /// <param name="method">Optionally selects one method by name. Omit it to discover methods marked with <see cref="HotReloadRegistrationAttribute"/>.</param>
        /// <param name="rebuiltPath">The rebuilt DLL path. Defaults to the installed plugin path.</param>
        /// <param name="automatic">Watches the file for rebuilds when the single-player catalogs are ready.</param>
        /// <remarks>All declarations are staged together as one revision.</remarks>
        public static HotReloadSource WatchPluginRegistrations(BaseUnityPlugin plugin, string method = null,
            string rebuiltPath = null, bool automatic = true) =>
            WatchPluginEntry(plugin, method, rebuiltPath, automatic, replayRegistrations: true);

        private static HotReloadSource WatchPluginEntry(BaseUnityPlugin plugin, string method, string rebuiltPath,
            bool automatic, bool replayRegistrations)
        {
            RequireMainThread();
            if (!plugin) throw new ArgumentNullException(nameof(plugin));
            var type = plugin.GetType();
            if (replayRegistrations && method == null)
                HotReloadAssembly.FindMarkedPluginEntries(type);
            else
            {
                if (string.IsNullOrWhiteSpace(method))
                    throw new ArgumentException("Provide the static content method name.", nameof(method));
                HotReloadAssembly.FindPluginEntry(type, method, replayRegistrations);
            }
            return Add(new HotReloadAssembly(plugin.Info.Metadata.GUID, rebuiltPath ?? plugin.Info.Location,
                type.FullName, automatic, method, replayRegistrations));
        }

        /// <summary>Allows replaying this plugin's Awake. The supplied action releases its previous runtime subscriptions and objects.</summary>
        public static void EnableAwakeReplay(BaseUnityPlugin plugin, Action beforeReplay)
        {
            RequireMainThread();
            if (!plugin) throw new ArgumentNullException(nameof(plugin));
            if (beforeReplay == null) throw new ArgumentNullException(nameof(beforeReplay));
            var method = plugin.GetType().GetMethod("Awake", BindingFlags.Instance | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
            if (method == null || method.IsGenericMethod || method.ReturnType != typeof(void))
                throw new ArgumentException("Declare a parameterless Awake method on the plugin.", nameof(plugin));
            string owner = plugin.Info.Metadata.GUID;
            AwakeEntries[owner] = (plugin, method, beforeReplay);
        }

        /// <summary>Runs the cleanup and Awake code of an opted-in plugin on the game thread in single-player.</summary>
        public static bool TryReplayAwake(string owner, out string error)
        {
            RequireMainThread();
            ContentReloadTransaction.RequirePublication();
            error = null;
            if (InMultiplayer) error = "Awake replay is available in single-player.";
            else if (_replayingAwake) error = "An Awake replay is already running.";
            if (error != null) return false;
            if (string.IsNullOrWhiteSpace(owner) || !AwakeEntries.TryGetValue(owner, out var entry) || !entry.Plugin)
            {
                error = $"'{owner}' has not enabled Awake replay.";
                return false;
            }
            _replayingAwake = true;
            try
            {
                entry.Clear();
                entry.Method.Invoke(entry.Plugin, null);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetBaseException().Message;
                ScavLibPlugin.Log.LogError($"[ScavLib] Awake replay for '{owner}' failed: {ex.GetBaseException()}");
                return false;
            }
            finally { _replayingAwake = false; }
        }

        /// <summary>
        /// Watches an asset or data file. The reader creates a replacement from the file bytes.
        /// Subscribers receive the new value before the optional release callback runs on the old one.
        /// </summary>
        public static HotReloadFile<T> WatchFile<T>(string owner, string name, string path, Func<byte[], T> read,
            bool automatic = true, Action<T> release = null) =>
            Add(new HotReloadFile<T>(owner, name, path, automatic, read, null, release, null));

        private static T Add<T>(T source) where T : HotReloadSource
        {
            ContentReloadTransaction.RequirePublication();
            RequireMainThread();
            string key = Key(source.Owner, source.Name);
            if (Sources.ContainsKey(key))
                throw new InvalidOperationException($"Reload source '{source.Name}' is already registered by '{source.Owner}'.");
            Sources.Add(key, source);
            return source;
        }

        private static string Key(string owner, string name) => owner + "\0" + name;

        internal static void Remove(HotReloadSource source) => Sources.Remove(Key(source.Owner, source.Name));

        internal static HotReloadSource Find(string owner, string name) =>
            Sources.TryGetValue(Key(owner, name), out var source) ? source : null;

        internal static bool InMultiplayer => TogetherSession.IsRunning ||
            (TogetherSession.IsLoaded && !TogetherSession.IsAvailable);

        internal static void RequireMainThread()
        {
            if (Thread.CurrentThread.ManagedThreadId != _mainThread)
                throw new InvalidOperationException("Hot reload must run on the Unity main thread.");
        }

        internal static void Tick()
        {
            if (Sources.Count == 0 || InMultiplayer || Time.realtimeSinceStartup < _nextPoll) return;
            _nextPoll = Time.realtimeSinceStartup + 0.5f;
            foreach (var source in Sources.Values.ToArray()) source.Poll();
        }
    }

    /// <summary>An owned reload source that can be refreshed explicitly or tracked automatically.</summary>
    public abstract class HotReloadSource : IDisposable
    {
        private (long time, long length)? _observed;
        private (long time, long length)? _attempted;
        private bool _busy;
        private bool _disposed;

        internal HotReloadSource(string owner, string name, string path, bool automatic)
        {
            if (!ContentRegistrationResult.IsValidId(owner)) throw new ArgumentException("Provide a Mod owner ID.", nameof(owner));
            if (!ContentRegistrationResult.IsValidId(name)) throw new ArgumentException("Provide a reload source ID.", nameof(name));
            Owner = owner;
            Name = name;
            FilePath = Path.GetFullPath(path);
            Automatic = automatic;
        }

        public string Owner { get; }
        public string Name { get; }
        public string FilePath { get; }
        public bool Automatic { get; set; }
        public int Revision { get; private set; }
        public string LastError { get; private set; }

        internal abstract bool Ready { get; }
        internal abstract bool Reload(byte[] bytes);
        internal abstract void Release();

        /// <summary>Reloads now, including when an editor preserved the file metadata.</summary>
        public bool TryReload(out string error)
        {
            ContentReloadTransaction.RequirePublication();
            HotReload.RequireMainThread();
            if (_disposed || _busy || HotReload.InMultiplayer || !Ready)
            {
                error = _disposed ? "The reload source is disposed." :
                    _busy ? "The reload source is already loading." :
                    HotReload.InMultiplayer ? "Hot reload is available in single-player." : "Game content is still loading.";
                return false;
            }

            _busy = true;
            try
            {
                var stamp = Stamp();
                _attempted = stamp;
                var bytes = File.ReadAllBytes(FilePath);
                if (stamp != Stamp())
                {
                    _attempted = null;
                    throw new IOException("The file changed while it was being read.");
                }
                if (Reload(bytes)) Revision++;
                LastError = error = null;
                return true;
            }
            catch (Exception ex)
            {
                LastError = error = ex.GetBaseException().Message;
                return false;
            }
            finally { _busy = false; }
        }

        internal void Poll()
        {
            if (_disposed || !Automatic || !Ready) return;
            try
            {
                var stamp = Stamp();
                // Give editors that save in several writes two stable observations.
                bool stable = _observed == stamp;
                _observed = stamp;
                if (!stable || _attempted == stamp) return;
                if (!TryReload(out var error))
                    ScavLibPlugin.Log.LogWarning($"[ScavLib] Reload '{Owner}/{Name}' ({FilePath}): {error}");
            }
            catch (IOException ex) { LastError = ex.Message; }
            catch (UnauthorizedAccessException ex) { LastError = ex.Message; }
        }

        private (long time, long length) Stamp()
        {
            var file = new FileInfo(FilePath);
            return file.Exists ? (file.LastWriteTimeUtc.Ticks, file.Length) : (0L, -1L);
        }

        public void Dispose()
        {
            HotReload.RequireMainThread();
            if (_busy) throw new InvalidOperationException("The reload source is already loading.");
            if (_disposed) return;
            _disposed = true;
            HotReload.Remove(this);
            Release();
        }
    }

    /// <summary>The last successfully read value of a watched development file.</summary>
    public sealed class HotReloadFile<T> : HotReloadSource
    {
        private readonly Func<byte[], T> _read;
        private readonly Action<T> _apply;
        private readonly Action<T> _release;
        private readonly Func<bool> _ready;

        internal HotReloadFile(string owner, string name, string path, bool automatic, Func<byte[], T> read,
            Action<T> apply, Action<T> release, Func<bool> ready) : base(owner, name, path, automatic)
        {
            _read = read ?? throw new ArgumentNullException(nameof(read));
            _apply = apply;
            _release = release;
            _ready = ready;
        }

        public bool HasValue { get; private set; }
        public T Value { get; private set; }
        public event Action<T> Updated;

        internal override bool Ready => _ready?.Invoke() ?? true;

        internal override bool Reload(byte[] bytes)
        {
            T candidate = _read(bytes);
            try { _apply?.Invoke(candidate); }
            catch { ReleaseValue(candidate); throw; }
            T previous = Value;
            bool hadValue = HasValue;
            Value = candidate;
            HasValue = true;
            try { Updated?.Invoke(candidate); }
            catch (Exception ex) { ScavLibPlugin.Log.LogError($"[ScavLib] Reload listener '{Owner}/{Name}': {ex}"); }
            if (hadValue && !ReferenceEquals(previous, candidate)) ReleaseValue(previous);
            return true;
        }

        internal override void Release()
        {
            if (HasValue) ReleaseValue(Value);
            HasValue = false;
            Value = default;
        }

        private void ReleaseValue(T value)
        {
            try { _release?.Invoke(value); }
            catch (Exception ex) { ScavLibPlugin.Log.LogError($"[ScavLib] Releasing reload value '{Owner}/{Name}': {ex}"); }
        }
    }
}
