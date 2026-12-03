using System;
using System.Collections.Generic;
using ScavLib.event_bus;
using ScavLib.event_bus.events;

namespace ScavLib.mods
{
    /// <summary>Tracks registered mods and their optional lifecycle callbacks.</summary>
    /// <remarks>Name lookups return the first registration for a given name, ignoring case.</remarks>
    public static class ModRegistry
    {
        // Keep enumeration in registration order and index sessions for name lookups.
        private static readonly List<ModSession> _orderedSessions = new List<ModSession>();
        private static readonly Dictionary<string, ModSession> _sessionsByName
            = new Dictionary<string, ModSession>(StringComparer.OrdinalIgnoreCase);

        // Registration

        /// <summary>
        /// Registers mod metadata. Reusing a name logs a warning because dependency
        /// lookups resolve the first registration.
        /// </summary>
        public static void Register(ModInfo mod)
        {
            RegisterInternal(mod, null);
        }

        /// <summary>
        /// Register a mod and attach an optional lifecycle object.
        ///
        /// The lifecycle's callbacks are automatically subscribed to
        /// the corresponding ScavLib events. You do NOT need to call
        /// EventBus.Register() manually for the lifecycle object.
        ///
        /// OnEnabled() is invoked immediately upon successful registration.
        /// </summary>
        public static void Register(ModInfo mod, IModLifecycle lifecycle)
        {
            RegisterInternal(mod, lifecycle);
        }

        private static void RegisterInternal(ModInfo mod, IModLifecycle lifecycle)
        {
            if (mod == null) return;

            if (IsRegistered(mod.Name))
            {
                ScavLibPlugin.Log.LogWarning(
                    $"[ModRegistry] A mod named '{mod.Name}' is already registered. " +
                    $"Registering again — dependency lookups may be ambiguous.");
            }

            var session = new ModSession(mod, lifecycle);
            _orderedSessions.Add(session);

            // Only the first registration under this name enters the lookup dict.
            if (!string.IsNullOrEmpty(mod.Name) && !_sessionsByName.ContainsKey(mod.Name))
                _sessionsByName[mod.Name] = session;

            if (lifecycle != null)
            {
                WireLifecycle(session);
            }

            CheckDependencies(mod);

            ScavLibPlugin.Log.LogInfo(
                $"[ModRegistry] Registered mod: {mod.Name} ({mod.Version})" +
                (lifecycle != null ? " [F]" : ""));

            // Fire OnEnabled now that everything is wired.
            if (lifecycle != null)
            {
                SafeInvoke(mod, "OnEnabled", () => lifecycle.OnEnabled());
            }
        }

        // Lifecycle wiring

        /// <summary>Subscribes the session-owned adapter to ScavLib's world events.</summary>
        private static void WireLifecycle(ModSession session)
        {
            var adapter = new LifecycleEventAdapter(session.Info, session.Lifecycle);
            session.LifecycleAdapter = adapter;
            EventBus.Register(adapter);
        }

        /// <summary>
        /// Internal adapter that translates EventBus events into
        /// IModLifecycle method calls. Uses [Subscribe] attributes so
        /// the existing EventBus dispatch logic picks it up unchanged.
        /// </summary>
        private class LifecycleEventAdapter
        {
            private readonly ModInfo _mod;
            private readonly IModLifecycle _lifecycle;

            public LifecycleEventAdapter(ModInfo mod, IModLifecycle lifecycle)
            {
                _mod = mod;
                _lifecycle = lifecycle;
            }

            [Subscribe]
            private void OnWorldLoaded(WorldLoadedEvent e)
            {
                SafeInvoke(_mod, "OnWorldLoaded", () => _lifecycle.OnWorldLoaded(e));
            }

            [Subscribe]
            private void OnLayerLoaded(LayerLoadedEvent e)
            {
                SafeInvoke(_mod, "OnLayerLoaded", () => _lifecycle.OnLayerLoaded(e));
            }

            [Subscribe]
            private void OnWorldUnloading(WorldUnloadingEvent e)
            {
                SafeInvoke(_mod, "OnWorldUnloading", () => _lifecycle.OnWorldUnloading(e));
            }

            [Subscribe]
            private void OnWorldDestroyed(WorldDestroyedEvent e)
            {
                SafeInvoke(_mod, "OnWorldDestroyed", () => _lifecycle.OnWorldDestroyed(e));
            }
        }

        /// <summary>
        /// Invoke a lifecycle callback under a try/catch so one mod's
        /// exception cannot poison the dispatch for other mods.
        /// </summary>
        private static void SafeInvoke(ModInfo mod, string callbackName, Action body)
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogError(
                    $"[ModRegistry] '{mod.Name}'.{callbackName}() threw: {ex}");
            }
        }

        // Dependency check (advisory only)

        private static void CheckDependencies(ModInfo mod)
        {
            var deps = mod.VersionedDependencies;
            if (deps == null || deps.Length == 0) return;

            foreach (var dep in deps)
            {
                if (string.IsNullOrEmpty(dep.Name)) continue;

                ModSession depSession;
                if (!_sessionsByName.TryGetValue(dep.Name, out depSession))
                {
                    ScavLibPlugin.Log.LogWarning(
                        $"[ModRegistry] '{mod.Name}' declares dependency on " +
                        $"'{dep}', but no such mod is registered yet. If load " +
                        $"order matters, use BepInEx [BepInDependency] to enforce it.");
                    continue;
                }

                // version range check (advisory only).
                if (!dep.IsSatisfiedBy(depSession.Info.Version))
                {
                    ScavLibPlugin.Log.LogWarning(
                        $"[ModRegistry] '{mod.Name}' requires {dep}, but the " +
                        $"installed version of '{dep.Name}' is " +
                        $"'{depSession.Info.Version}'. The mod will continue " +
                        $"to load, but compatibility is not guaranteed.");
                }
            }
        }

        // Queries

        /// <summary>Get all registered mods as a read-only list.</summary>
        public static IReadOnlyList<ModInfo> GetAll()
        {
            var result = new List<ModInfo>(_orderedSessions.Count);
            foreach (var session in _orderedSessions)
                result.Add(session.Info);
            return result.AsReadOnly();
        }

        /// <summary>
        /// Try to find a registered mod by name (case-insensitive).
        /// Returns the first-registered mod if multiple mods share the name.
        ///
        /// O(1) dictionary lookup, no longer a linear scan.
        /// </summary>
        public static bool TryFind(string name, out ModInfo info)
        {
            if (string.IsNullOrEmpty(name))
            {
                info = null;
                return false;
            }
            ModSession session;
            if (_sessionsByName.TryGetValue(name, out session))
            {
                info = session.Info;
                return true;
            }
            info = null;
            return false;
        }

        /// <summary>
        /// Quick check whether a mod with the given name is registered.
        ///
        /// O(1) dictionary lookup.
        /// </summary>
        public static bool IsRegistered(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return _sessionsByName.ContainsKey(name);
        }

        /// <summary>
        /// Return the lifecycle object attached to a mod, or null if
        /// the mod was registered without one.
        /// </summary>
        public static IModLifecycle GetLifecycle(ModInfo mod)
        {
            if (mod == null) return null;
            var session = FindSession(mod);
            return session != null ? session.Lifecycle : null;
        }

        /// <summary>True if the given mod was registered with a lifecycle.</summary>
        public static bool HasLifecycle(ModInfo mod)
        {
            if (mod == null) return false;
            var session = FindSession(mod);
            return session != null && session.Lifecycle != null;
        }

        /// <summary>Returns the first runtime session for the given mod name, or null if the name is unknown.</summary>
        public static ModSession GetSession(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            ModSession session;
            return _sessionsByName.TryGetValue(name, out session) ? session : null;
        }

        // Internals

        private static ModSession FindSession(ModInfo mod)
        {
            // First-registered ModSession with the matching name wins;
            // duplicate-name registrations are still in _orderedSessions
            // but only the first lives in _sessionsByName.
            if (mod == null || string.IsNullOrEmpty(mod.Name)) return null;

            ModSession session;
            if (_sessionsByName.TryGetValue(mod.Name, out session))
            {
                // Confirm the session actually wraps this exact ModInfo —
                // protects against the duplicate-name case where the caller
                // holds a reference to the second-registered ModInfo.
                if (ReferenceEquals(session.Info, mod)) return session;
            }

            // Fallback: linear scan in case the caller has a duplicate
            // ModInfo not in the name dict.
            foreach (var s in _orderedSessions)
            {
                if (ReferenceEquals(s.Info, mod)) return s;
            }
            return null;
        }
    }
}
