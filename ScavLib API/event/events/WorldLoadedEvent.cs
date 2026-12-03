namespace ScavLib.event_bus.events
{
    /// <summary>Fires when the game world and local player are ready.</summary>
    /// <remarks>
    /// The event is published after <c>ConsoleScript.Start</c>. A listener can access
    /// <c>PlayerCamera.main</c> and the player's body at this point.
    /// </remarks>
    /// <example>
    /// <code>
    /// [Subscribe]
    /// private void OnWorldLoaded(WorldLoadedEvent e)
    /// {
    ///     PlayerUtil.Feed(50f);
    /// }
    /// </code>
    /// </example>
    public class WorldLoadedEvent : BusEvent
    {
        // No payload — the event itself signals "world is now ready".
    }
}
