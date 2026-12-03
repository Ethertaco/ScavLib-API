using System;

namespace ScavLib.event_bus
{
    /// <summary>Marks a method as an event listener with one <see cref="BusEvent"/> parameter or a derived type.</summary>
    /// <example>
    /// Declare the method on an object registered with <see cref="EventBus"/>.
    /// <code>
    /// [Subscribe]
    /// private void OnWorldLoaded(ScavLib.event_bus.events.WorldLoadedEvent e)
    /// {
    ///     UnityEngine.Debug.Log("World loaded.");
    /// }
    /// </code>
    /// </example>
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class SubscribeAttribute : Attribute { }
}
