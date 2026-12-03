namespace ScavLib.util
{
    // Last-stand state and transitions.
    public static partial class PlayerUtil
    {
        // Last Stand state

        /// <summary>
        /// True if the game has already attempted a Last Stand roll this
        /// life. Once true, no further roll will occur — the player will
        /// die normally from the next critical vital event.
        ///
        /// Reset implicitly by starting a new life (the field is per-Body
        /// and a new Body is constructed on death).
        /// </summary>
        public static bool TriedRollingLastStand()
        {
            var body = GameUtil.GetBody();
            return body != null && body.triedRollingLastStand;
        }

        /// <summary>
        /// True if the player successfully survived via Last Stand this life.
        ///
        /// NOTE: the underlying game field is named
        /// <c>succesfullyRolledLastStand</c> (typo: missing one 's'). ScavLib
        /// exposes it under the corrected name <c>SuccessfullyRolledLastStand</c>
        /// to keep the public API readable. If you need to interop with raw
        /// JSON save data, use the original spelling there.
        /// </summary>
        public static bool SuccessfullyRolledLastStand()
        {
            var body = GameUtil.GetBody();
            return body != null && body.succesfullyRolledLastStand;
        }

        /// <summary>
        /// Last Stand cooldown timer. Behavior:
        ///   • Initialized to -10000 at game start (means "never triggered")
        ///   • Set to 300 when Last Stand fires successfully
        ///   • Decays at 1/s while in-game
        ///
        /// While &gt; 0, the game suppresses adrenaline drain (adrenaline
        /// decays much more slowly), giving the player a window to recover
        /// after the near-death roll.
        /// </summary>
        public static float GetLastStandTime()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.lastStandTime : 0f;
        }

        /// <summary>
        /// Antibiotic immunity timer in seconds. While &gt; 0, the player's
        /// computed immunity score is increased by +70 (effectively immune
        /// to most infections).
        ///
        /// Decays at 0.5/s. Set to 120 by Last Stand recovery; otherwise
        /// raised by antibiotic items.
        /// </summary>
        public static float GetAntibioticImmunityTime()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.antibioticImmunityTime : 0f;
        }
    }
}
