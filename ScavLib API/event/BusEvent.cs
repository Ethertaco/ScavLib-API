using UnityEngine;

namespace ScavLib.event_bus
{
    /// <summary>
    /// Base class for all ScavLib events.
    /// Inherit from this to define your own events.
    /// </summary>
    public abstract class BusEvent
    {
        /// <summary>Game time when this event was created.</summary>
        public float Timestamp { get; } = Time.realtimeSinceStartup;
    }
}
