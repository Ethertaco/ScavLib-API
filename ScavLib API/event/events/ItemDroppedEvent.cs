namespace ScavLib.event_bus.events
{
    /// <summary>
    /// Reports a live item leaving a body's possession through a native inventory action.
    /// </summary>
    public class ItemDroppedEvent : BusEvent
    {
        /// <summary>The item that was dropped. Still exists in the world.</summary>
        public Item Item { get; }

        /// <summary>The former direct inventory slot, or -1 for equipment and container contents.</summary>
        public int Slot { get; }

        /// <summary>The former direct wear slot, if any.</summary>
        public string WearSlotId { get; }

        /// <summary>The immediate container the item left, if any.</summary>
        public Container Container { get; }

        /// <summary>The Body that dropped the item.</summary>
        public Body Body { get; }

        /// <summary>Convenience accessor for the item's resource ID.</summary>
        public string ItemId => Item != null ? Item.id : null;

        public ItemDroppedEvent(Item item, int slot, Body body) : this(item, slot, body, null, null) { }

        internal ItemDroppedEvent(Item item, int slot, Body body, string wearSlotId, Container container)
        {
            Item = item;
            Slot = slot;
            Body = body;
            WearSlotId = wearSlotId;
            Container = container;
        }
    }
}
