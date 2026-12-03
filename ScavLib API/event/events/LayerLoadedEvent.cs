namespace ScavLib.event_bus.events
{
    /// <summary>
    /// Fired every time a layer (biome) has finished generating and is
    /// playable. This includes the very first layer the player enters,
    /// as well as every subsequent layer reached via descent.
    ///
    /// Triggered by LayerLoadedPatch, which watches WorldGeneration.Update()
    /// for the frame where 'generatingWorld' flips from true to false while
    /// 'worldExists' is true. This is more robust than patching the
    /// generation coroutines themselves.
    ///
    /// Subscribe via [Subscribe] or via IModLifecycle.OnLayerLoaded.
    ///
    /// Note: WorldLoadedEvent fires ONCE per game session (on first scene
    /// Start), while LayerLoadedEvent fires for every layer including the
    /// first. Use IsFirstLoad to distinguish if you need to.
    /// </summary>
    public class LayerLoadedEvent : BusEvent
    {
        /// <summary>
        /// The biome depth of the layer that just finished generating.
        /// 0 is the first/top layer. Mirrors WorldGeneration.world.biomeDepth.
        /// </summary>
        public int BiomeDepth { get; }

        /// <summary>
        /// True if this is the very first layer of the game session
        /// (i.e. the player just entered the world). False for every
        /// subsequent layer reached via descent.
        /// </summary>
        public bool IsFirstLoad { get; }

        public LayerLoadedEvent(int biomeDepth, bool isFirstLoad)
        {
            BiomeDepth = biomeDepth;
            IsFirstLoad = isFirstLoad;
        }
    }
}
