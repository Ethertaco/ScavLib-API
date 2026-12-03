namespace ScavLib.item
{
    /// <summary>Indicates whether a builder definition has been published to the selected backend.</summary>
    public enum ItemRegistrationStatus
    {
        /// <summary>No registration has been requested.</summary>
        NotRequested,
        /// <summary>The game has yet to initialize the required template registry.</summary>
        Pending,
        /// <summary>The selected backend has accepted the definition.</summary>
        Registered,
        /// <summary>The selected backend or the builder rejected the definition.</summary>
        Failed
    }
}
