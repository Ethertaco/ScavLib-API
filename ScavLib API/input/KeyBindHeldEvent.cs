namespace ScavLib.input.events_
{
    /// <summary>
    /// Fired every frame the keybind is held down (analogous to
    /// Input.GetKey). Same focus-gate suppression as the pressed event.
    /// Use sparingly — every subscribed handler runs every frame.
    /// </summary>
    public class KeyBindHeldEvent : ScavLib.event_bus.BusEvent
    {
        public KeyBindDefinition Bind { get; }
        public string FullId => Bind?.FullId;
        public string OwnerModName => Bind?.OwnerModName;
        public string LocalId => Bind?.LocalId;

        public KeyBindHeldEvent(KeyBindDefinition bind) { Bind = bind; }
    }
}