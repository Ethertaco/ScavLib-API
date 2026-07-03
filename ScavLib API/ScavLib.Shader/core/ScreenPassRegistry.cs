using System.Collections.Generic;

namespace ScavLib.shader.core
{
    /// <summary>
    /// Global, ordered set of registered <see cref="ScreenPass"/>es. The per-frame
    /// driver ticks it to push uniforms; the render feature reads it to know what to
    /// blit. Keeping this static matches the library's other registries and lets any
    /// consumer mod register from anywhere without a handle to the module.
    /// </summary>
    public static class ScreenPassRegistry
    {
        private static readonly List<ScreenPass> Passes = new List<ScreenPass>();
        private static readonly List<ScreenPass> OrderedCache = new List<ScreenPass>();
        private static bool _dirty = true;

        /// <summary>Raised whenever the pass set changes, so the injector can react.</summary>
        public static event System.Action Changed;

        /// <summary>Adds a pass, replacing any existing one with the same id.</summary>
        public static void Register(ScreenPass pass)
        {
            if (pass == null)
                return;

            Passes.RemoveAll(p => p.Id == pass.Id);
            Passes.Add(pass);
            _dirty = true;
            Changed?.Invoke();
        }

        /// <summary>Removes a pass by id. Returns whether anything was removed.</summary>
        public static bool Unregister(string id)
        {
            int removed = Passes.RemoveAll(p => p.Id == id);
            if (removed > 0)
            {
                _dirty = true;
                Changed?.Invoke();
            }
            return removed > 0;
        }

        /// <summary>Whether at least one enabled pass exists this frame.</summary>
        public static bool HasEnabledPasses
        {
            get
            {
                for (int i = 0; i < Passes.Count; i++)
                    if (Passes[i].Enabled && Passes[i].Material != null)
                        return true;
                return false;
            }
        }

        /// <summary>Applies uniforms for every pass. Called once per frame by the driver.</summary>
        public static void TickAll(float deltaTime)
        {
            for (int i = 0; i < Passes.Count; i++)
                Passes[i].Apply(deltaTime);
        }

        /// <summary>
        /// Returns the enabled passes in ascending order, rebuilding the cache only
        /// when the set changed. The returned list is reused; callers must not retain it.
        /// </summary>
        public static IReadOnlyList<ScreenPass> OrderedEnabled()
        {
            if (_dirty)
            {
                OrderedCache.Clear();
                OrderedCache.AddRange(Passes);
                OrderedCache.Sort((a, b) =>
                {
                    int byOrder = a.Order.CompareTo(b.Order);
                    return byOrder != 0 ? byOrder : string.CompareOrdinal(a.Id, b.Id);
                });
                _dirty = false;
            }

            // Enabled filtering is cheap and must stay live, so it is not cached.
            var live = new List<ScreenPass>(OrderedCache.Count);
            for (int i = 0; i < OrderedCache.Count; i++)
                if (OrderedCache[i].Enabled && OrderedCache[i].Material != null)
                    live.Add(OrderedCache[i]);
            return live;
        }
    }
}
