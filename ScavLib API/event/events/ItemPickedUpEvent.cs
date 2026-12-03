namespace ScavLib.event_bus.events
{
    /// <summary>
    /// Reports an item entering a body's possession through a native inventory action.
    /// Moving it between locations on the same body does not count as a new pickup.
    /// </summary>
    public class ItemPickedUpEvent : BusEvent
    {
        /// <summary>The item that was picked up.</summary>
        public Item Item { get; }

        /// <summary>The direct inventory slot, or -1 for equipment and container contents.</summary>
        public int Slot { get; }

        /// <summary>The direct wear slot, when the item was equipped from outside the inventory.</summary>
        public string WearSlotId { get; }

        /// <summary>The immediate container that received the item, if any.</summary>
        public Container Container { get; }

        /// <summary>The Body that picked up the item.</summary>
        public Body Body { get; }

        /// <summary>Convenience accessor for the item's resource ID.</summary>
        public string ItemId => Item != null ? Item.id : null;

        public ItemPickedUpEvent(Item item, int slot, Body body) : this(item, slot, body, null, null) { }

        internal ItemPickedUpEvent(Item item, int slot, Body body, string wearSlotId, Container container)
        {
            Item = item;
            Slot = slot;
            Body = body;
            WearSlotId = wearSlotId;
            Container = container;
        }
    }
}
