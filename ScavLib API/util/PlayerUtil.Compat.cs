namespace ScavLib.util
{
    /// <summary>Preserves the legacy names of player state queries for source compatibility.</summary>
    public static partial class PlayerUtil
    {
        // Appearance

        /// <summary>Alias for <see cref="IsDisfigured"/>.</summary>
        public static bool GetDisfigured() => IsDisfigured();

        /// <summary>Alias for <see cref="IsEyeGone"/>.</summary>
        public static bool GetEyeGone() => IsEyeGone();

        /// <summary>Alias for <see cref="IsBothEyesGone"/>.</summary>
        public static bool GetBothEyesGone() => IsBothEyesGone();

        // Sleep

        /// <summary>Alias for <see cref="IsSleeping"/>.</summary>
        public static bool GetSleeping() => IsSleeping();

        // Circulation

        /// <summary>Alias for <see cref="IsFibrillationForced"/>.</summary>
        public static bool GetFibrillationForced() => IsFibrillationForced();

        /// <summary>Alias for <see cref="HasPulmonaryEmbolism"/>.</summary>
        public static bool GetHasPulmonaryEmbolism() => HasPulmonaryEmbolism();

    }
}
