namespace ScavLib.util
{
    // Player appearance and eye state.
    public static partial class PlayerUtil
    {
        // Appearance & permanent damage

        /// <summary>
        /// True if the player's face has been disfigured (via the
        /// Body.Disfigure() path or equivalent damage). Disfigurement
        /// permanently caps head muscleHealth at 50 and persists across
        /// saves.
        /// </summary>
        public static bool IsDisfigured()
        {
            var body = GameUtil.GetBody();
            return body != null && body.disfigured;
        }

        /// <summary>
        /// True if the player has lost at least one eye.
        /// </summary>
        public static bool IsEyeGone()
        {
            var body = GameUtil.GetBody();
            return body != null && body.eyeGone;
        }

        /// <summary>
        /// True if the player has lost both eyes.
        ///
        /// Note: the game auto-clears <c>bothEyesGone</c> if <c>eyeGone</c>
        /// is false (defensive consistency check in Body.Update). In normal
        /// play, this only returns true when <see cref="IsEyeGone"/> is also true.
        /// </summary>
        public static bool IsBothEyesGone()
        {
            var body = GameUtil.GetBody();
            return body != null && body.bothEyesGone;
        }

        /// <summary>
        /// Current "horrified" intensity. Decays at 20/s back to 0.
        /// While &gt; 0, totalHappiness is multiplied by
        /// <c>(1 - horrifiedLevel * 0.005)</c>, so 200 horror = 0 happiness.
        /// </summary>
        public static float GetHorrifiedLevel()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.horrifiedLevel : 0f;
        }

        /// <summary>
        /// True if the player is currently mind-wiped (has an active
        /// MindwipeScript component). While true, totalHappiness is
        /// forced to 0 regardless of any positive or negative modifiers.
        ///
        /// The Body.mindWipe field is refreshed by the game every 0.5s
        /// from GetComponent&lt;MindwipeScript&gt;(); this read may lag
        /// the actual component lifetime by up to half a second.
        /// </summary>
        public static bool IsMindWiped()
        {
            var body = GameUtil.GetBody();
            return body != null && body.mindWipe != null;
        }

        /// <summary>
        /// Current claw health, 0~100. Below 20, claw-based unarmed attacks
        /// have a chance to damage the attacking limb. Regrows over time
        /// at <c>clawGrowthRate</c>.
        /// </summary>
        public static float GetClawHealth()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.clawHealth : 0f;
        }

        /// <summary>
        /// Body weight offset from baseline. Range: -80 ~ 100.
        ///
        /// Affects:
        ///   • Movement speed (via weightMovementCurve)
        ///   • Max encumberance (low weight reduces carry capacity)
        ///   • Blood pressure baseline (positive offset raises BP)
        ///   • Heart rate baseline
        ///   • Limb visual scale
        ///   • Insulation (positive offset adds slight insulation)
        ///
        /// Above |60|, has a chance to trigger fibrillation.
        /// </summary>
        public static float GetWeightOffset()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.weightOffset : 0f;
        }
    }
}
