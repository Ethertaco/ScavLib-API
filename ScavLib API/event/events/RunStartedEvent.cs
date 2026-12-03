namespace ScavLib.event_bus.events
{
    /// <summary>A new or resumed run has entered its first playable layer in this process.</summary>
    public sealed class RunStartedEvent : BodyActionEvent
    {
        public WorldGeneration World { get; }

        /// <summary>The native load flag after the run's initial save handling completed.</summary>
        public bool LoadedSave { get; }

        internal RunStartedEvent(WorldGeneration world, Body body, bool loadedSave) : base(body)
        {
            World = world;
            LoadedSave = loadedSave;
        }
    }
}
