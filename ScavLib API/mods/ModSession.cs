namespace ScavLib.mods
{
    /// <summary>Stores the runtime state of a registered mod and its optional lifecycle.</summary>
    public class ModSession
    {
        /// <summary>The ModInfo this session represents.</summary>
        public ModInfo Info { get; }

        /// <summary>
        /// The lifecycle object passed to ModRegistry.Register, or null
        /// if the mod was registered without one.
        /// </summary>
        public IModLifecycle Lifecycle { get; }

        /// <summary>Whether the registered mod is marked as enabled.</summary>
        public bool IsEnabled { get; internal set; } = true;

        /// <summary>
        /// The session's event-bus listener for forwarding lifecycle callbacks,
        /// or null for registrations without a lifecycle.
        /// </summary>
        internal object LifecycleAdapter { get; set; }

        internal ModSession(ModInfo info, IModLifecycle lifecycle)
        {
            Info = info;
            Lifecycle = lifecycle;
        }
    }
}
