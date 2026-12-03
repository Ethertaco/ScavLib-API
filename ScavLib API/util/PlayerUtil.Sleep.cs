namespace ScavLib.util
{
    // Sleep state and sleep-related values.
    public static partial class PlayerUtil
    {
        // Sleep state

        /// <summary>
        /// Bad-sleep penalty timer in seconds. While &gt; 0, the player's
        /// max consciousness target is reduced from 100 to 70 (one of the
        /// caps inside Body's consciousness logic).
        ///
        /// Set after waking from poor-quality sleep:
        ///   • Mediocre sleep → 60s penalty
        ///   • Bad sleep      → 150s penalty
        ///   • Okay/Good sleep → no penalty
        ///
        /// Decays at 1/s.
        /// </summary>
        public static float GetBadSleepAmount()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.badSleepAmount : 0f;
        }

        /// <summary>
        /// Game time of the last good-quality sleep. Used by some moodles
        /// to fade in well-rested benefits over time.
        /// </summary>
        public static float GetGoodSleepTime()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.goodSleepTime : 0f;
        }
    }
}
