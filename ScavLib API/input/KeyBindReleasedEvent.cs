namespace ScavLib.input.events_
{
    /// <summary>
    /// Fired exactly once on the frame a registered keybind transitions
    /// from down to up (analogous to Input.GetKeyUp). Same focus-gate
    /// suppression as the pressed event.
    /// </summary>
    public class KeyBindReleasedEvent : ScavLib.event_bus.BusEvent
    {
        public KeyBindDefinition Bind { get; }
        public string FullId => Bind?.FullId;
        public string OwnerModName => Bind?.OwnerModName;
        public string LocalId => Bind?.LocalId;

        public KeyBindReleasedEvent(KeyBindDefinition bind) { Bind = bind; }
    }
}
