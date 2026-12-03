using System;
using System.Collections.Generic;
using System.Reflection;

namespace ScavLib.event_bus
{
    /// <summary>
    /// Central event bus for ScavLib.
    /// Supports registering listeners via [Subscribe] attribute and posting events.
    /// </summary>
    public static class EventBus
    {
        // Key: event type, Value: list of (listener instance, method) pairs
        private static readonly Dictionary<Type, List<(object target, MethodInfo method)>> _handlers
            = new Dictionary<Type, List<(object, MethodInfo)>>();

        /// <summary>
        /// Register all [Subscribe]-annotated methods in the given listener object.
        /// Call this in your plugin's Awake().
        ///
        /// If this listener instance was already registered, its previous
        /// handlers are silently removed first to prevent double-dispatch when a
        /// plugin's Awake() is called more than once across scene reloads.
        /// </summary>
        public static void Register(object listener)
        {
            if (listener == null) throw new ArgumentNullException(nameof(listener));

            // Defensive dedup: strip any existing handlers for this exact instance
            // before scanning, so re-registration is always idempotent.
            UnregisterInternal(listener, silent: true);

            var methods = listener.GetType().GetMethods(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            int count = 0;
            foreach (var method in methods)
            {
                if (method.GetCustomAttribute<SubscribeAttribute>() == null) continue;

                var parameters = method.GetParameters();
                if (parameters.Length != 1 || !typeof(BusEvent).IsAssignableFrom(parameters[0].ParameterType))
                {
                    ScavLibPlugin.Log.LogWarning(
                        $"[EventBus] Method '{method.Name}' in '{listener.GetType().Name}' " +
                        $"has [Subscribe] but invalid signature. Expected exactly one BusEvent parameter.");
                    continue;
                }

                var eventType = parameters[0].ParameterType;
                if (!_handlers.ContainsKey(eventType))
                    _handlers[eventType] = new List<(object, MethodInfo)>();

                _handlers[eventType].Add((listener, method));
                count++;
            }

            ScavLibPlugin.Log.LogInfo(
                $"[EventBus] Registered {count} handler(s) from '{listener.GetType().Name}'.");
        }

        /// <summary>
        /// Unregister all handlers belonging to the given listener object.
        /// </summary>
        public static void Unregister(object listener)
        {
            UnregisterInternal(listener, silent: false);
        }

        /// <summary>
        /// Internal implementation shared by Register (silent dedup) and
        /// the public Unregister (logged).
        /// </summary>
        private static void UnregisterInternal(object listener, bool silent)
        {
            if (listener == null) return;

            int removed = 0;
            foreach (var list in _handlers.Values)
                removed += list.RemoveAll(entry => entry.target == listener);

            if (!silent)
            {
                ScavLibPlugin.Log.LogInfo(
                    $"[EventBus] Unregistered {removed} handler(s) from '{listener.GetType().Name}'.");
            }
        }

        /// <summary>
        /// Post an event to all registered listeners.
        /// Listeners subscribed to the event's actual type, OR any of its base
        /// types up to BusEvent, will all receive the event. This lets you
        /// write generic listeners that catch every event by subscribing to
        /// BusEvent itself.
        ///
        /// Listeners are called synchronously in registration order.
        /// Exceptions thrown by listeners are caught and logged so one bad
        /// handler cannot break the whole chain.
        /// </summary>
        public static void Post<T>(T busEvent) where T : BusEvent
        {
            if (busEvent == null) throw new ArgumentNullException(nameof(busEvent));

            // Walk the inheritance chain from the actual runtime type up to BusEvent,
            // dispatching to handlers registered at each level.
            var type = busEvent.GetType();
            while (type != null && typeof(BusEvent).IsAssignableFrom(type))
            {
                if (_handlers.TryGetValue(type, out var handlers))
                {
                    // Iterate over a snapshot to avoid issues if a handler
                    // modifies registration during dispatch.
                    var snapshot = new List<(object target, MethodInfo method)>(handlers);
                    foreach (var (target, method) in snapshot)
                    {
                        try
                        {
                            method.Invoke(target, new object[] { busEvent });
                        }
                        catch (Exception ex)
                        {
                            ScavLibPlugin.Log.LogError(
                                $"[EventBus] Handler '{method.Name}' in " +
                                $"'{target.GetType().Name}' threw while processing " +
                                $"'{busEvent.GetType().Name}': {ex.InnerException ?? ex}");
                        }
                    }
                }

                if (type == typeof(BusEvent)) break;
                type = type.BaseType;
            }
        }

        // diagnostics

        /// <summary>
        /// Returns the number of handlers currently registered for the
        /// given event type. Counts only direct subscriptions to that
        /// exact type — handlers subscribed to a base type are NOT
        /// counted here, since dispatch walks the inheritance chain
        /// at Post() time rather than at registration time.
        ///
        /// Useful for diagnostics output (e.g. 'scavlib check') and
        /// for mods that want to detect whether anyone is listening
        /// before doing expensive event-payload preparation.
        /// </summary>
        public static int GetHandlerCount(Type eventType)
        {
            if (eventType == null) return 0;
            return _handlers.TryGetValue(eventType, out var list) ? list.Count : 0;
        }

        /// <summary>
        /// Generic convenience overload of <see cref="GetHandlerCount(Type)"/>.
        /// </summary>
        public static int GetHandlerCount<T>() where T : BusEvent
        {
            return GetHandlerCount(typeof(T));
        }

        internal static bool IsObserved<T>() where T : BusEvent
        {
            for (var type = typeof(T); type != typeof(object); type = type.BaseType)
                if (_handlers.TryGetValue(type, out var handlers) && handlers.Count != 0) return true;
            return false;
        }
    }
}
