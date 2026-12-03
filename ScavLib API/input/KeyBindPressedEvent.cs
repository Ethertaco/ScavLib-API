namespace ScavLib.input.events_
{
    /// <summary>
    /// Fired exactly once on the frame a registered keybind transitions
    /// from up to down (analogous to Input.GetKeyDown). Suppressed when
    /// the focus gate is closed (settings menu open, console open,
    /// text field focused, etc.).
    /// </summary>
    public class KeyBindPressedEvent : ScavLib.event_bus.BusEvent
    {
        public KeyBindDefinition Bind { get; }
        public string FullId => Bind?.FullId;
        public string OwnerModName => Bind?.OwnerModName;
        public string LocalId => Bind?.LocalId;

        public KeyBindPressedEvent(KeyBindDefinition bind) { Bind = bind; }
    }
}