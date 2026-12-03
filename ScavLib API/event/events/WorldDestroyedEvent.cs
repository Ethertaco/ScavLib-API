namespace ScavLib.event_bus.events
{
    /// <summary>
    /// Fired when the WorldGeneration GameObject is actually being
    /// destroyed (i.e. the scene is unloading). This is the very last
    /// point at which any teardown logic can run before the world
    /// object becomes invalid.
    ///
    /// Triggered from the Postfix of WorldGeneration.OnDestroy().
    /// At this point WorldGeneration.worldBlocks has already been
    /// nulled out, but the biomeDepth value captured here was read
    /// before destruction completed.
    ///
    /// Use this for global cleanup that must survive layer transitions
    /// (e.g. clearing static caches, disposing native resources).
    /// For per-layer cleanup, prefer WorldUnloadingEvent.
    /// </summary>
    public class WorldDestroyedEvent : BusEvent
    {
        /// <summary>
        /// The last known biome depth before destruction.
        /// May be -1 if it could not be read.
        /// </summary>
        public int LastBiomeDepth { get; }

        /// <summary>
        /// True if this destruction was triggered by SaveAndExit
        /// (quit to main menu). False for other scene unloads.
        /// </summary>
        public bool WasSaveAndExit { get; }

        public WorldDestroyedEvent(int lastBiomeDepth, bool wasSaveAndExit)
        {
            LastBiomeDepth = lastBiomeDepth;
            WasSaveAndExit = wasSaveAndExit;
        }
    }
}
