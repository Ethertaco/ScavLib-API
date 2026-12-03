namespace ScavLib.event_bus.events
{
    /// <summary>
    /// Fired BEFORE a layer transition or save-and-exit destroys the
    /// current world. This is your last chance to safely read player /
    /// world state before WorldGeneration.Clear() runs and tears down
    /// chunks, items, and building entities.
    ///
    /// Triggered from the Prefix of WorldGeneration.ContinueRun() (normal
    /// descent) or WorldGeneration.SaveAndExit() (quit to main menu).
    ///
    /// For descent: NextBiomeDepth = CurrentBiomeDepth + 1.
    /// For save-and-exit: NextBiomeDepth = -1.
    /// </summary>
    public class WorldUnloadingEvent : BusEvent
    {
        /// <summary>The biome depth that is about to be torn down.</summary>
        public int CurrentBiomeDepth { get; }

        /// <summary>
        /// The biome depth that will be generated next, or -1 if the
        /// world is being unloaded because the player is exiting to the
        /// main menu.
        /// </summary>
        public int NextBiomeDepth { get; }

        /// <summary>Convenience: true if this unload is followed by a quit-to-menu.</summary>
        public bool IsExitToMenu => NextBiomeDepth < 0;

        public WorldUnloadingEvent(int currentBiomeDepth, int nextBiomeDepth)
        {
            CurrentBiomeDepth = currentBiomeDepth;
            NextBiomeDepth = nextBiomeDepth;
        }
    }
}
