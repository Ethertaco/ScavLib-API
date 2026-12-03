using ScavLib.event_bus.events;

namespace ScavLib.mods
{
    /// <summary>Receives registration and world lifecycle callbacks for a mod.</summary>
    /// <remarks>
    /// Pass the lifecycle instance to <see cref="ModRegistry.Register(ModInfo, IModLifecycle)"/>
    /// so the registry subscribes its world callbacks. Derive from <see cref="ModLifecycleBase"/>
    /// to override individual callbacks.
    /// </remarks>
    public interface IModLifecycle
    {
        /// <summary>
        /// Called immediately after the mod is successfully registered.
        /// Use this for one-time initialization that depends on ScavLib
        /// being available (e.g. registering commands, menus, items).
        ///
        /// Note: at this point the game world may not yet exist. Do
        /// not touch PlayerCamera.main or WorldGeneration.world here —
        /// wait for OnWorldLoaded or OnLayerLoaded.
        /// </summary>
        void OnEnabled();

        /// <summary>Reserved for mod disable handling.</summary>
        /// <remarks>Use <see cref="OnWorldDestroyed"/> to release world-scoped resources on scene unload.</remarks>
        void OnDisabled();

        /// <summary>
        /// Called once per game session, when the world has finished
        /// its initial load and the player Body is safe to access.
        /// Equivalent to subscribing to WorldLoadedEvent.
        /// </summary>
        void OnWorldLoaded(WorldLoadedEvent e);

        /// <summary>
        /// Called every time a layer has finished generating, including
        /// the very first layer. Check e.IsFirstLoad to distinguish.
        /// </summary>
        void OnLayerLoaded(LayerLoadedEvent e);

        /// <summary>
        /// Called BEFORE a layer transition or save-and-exit tears down
        /// the world. Last chance to read live player/world state.
        /// </summary>
        void OnWorldUnloading(WorldUnloadingEvent e);

        /// <summary>
        /// Called when WorldGeneration.OnDestroy runs (scene unload).
        /// World state is no longer valid at this point.
        /// </summary>
        void OnWorldDestroyed(WorldDestroyedEvent e);
    }
}
