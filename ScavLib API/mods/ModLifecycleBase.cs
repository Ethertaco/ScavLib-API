using ScavLib.event_bus.events;

namespace ScavLib.mods
{
    /// <summary>Provides empty implementations of <see cref="IModLifecycle"/> so mods can override individual callbacks.</summary>
    /// <example>
    /// <code>
    /// public class MyPlugin : BaseUnityPlugin
    /// {
    ///     private class MyLifecycle : ModLifecycleBase
    ///     {
    ///         public override void OnLayerLoaded(LayerLoadedEvent e)
    ///         {
    ///             UnityEngine.Debug.Log($"Layer {e.BiomeDepth} is ready.");
    ///         }
    ///     }
    ///
    ///     private void Awake()
    ///     {
    ///         ModRegistry.Register(
    ///             new ModInfo("MyMod", "1.0.0", "Logs when a layer is ready."),
    ///             new MyLifecycle());
    ///     }
    /// }
    /// </code>
    /// </example>
    public abstract class ModLifecycleBase : IModLifecycle
    {
        public virtual void OnEnabled() { }
        public virtual void OnDisabled() { }
        public virtual void OnWorldLoaded(WorldLoadedEvent e) { }
        public virtual void OnLayerLoaded(LayerLoadedEvent e) { }
        public virtual void OnWorldUnloading(WorldUnloadingEvent e) { }
        public virtual void OnWorldDestroyed(WorldDestroyedEvent e) { }
    }
}
