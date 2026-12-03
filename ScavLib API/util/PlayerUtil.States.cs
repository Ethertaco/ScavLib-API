namespace ScavLib.util
{
    // Read-only queries for player states.
    public static partial class PlayerUtil
    {
        // State queries (core)

        /// <summary>Returns true if the player is alive (brainHealth > 0).</summary>
        public static bool IsAlive()
        {
            var body = GameUtil.GetBody();
            return body != null && body.alive;
        }

        /// <summary>Returns true if the player is conscious (alive AND consciousness > 30).</summary>
        public static bool IsConscious()
        {
            var body = GameUtil.GetBody();
            return body != null && body.conscious;
        }

        /// <summary>
        /// Returns true if any critical vital threshold is breached
        /// (heavy bleeding, organ failure, severe vitals, pulmonary embolism, etc.).
        /// </summary>
        public static bool IsDying()
        {
            var body = GameUtil.GetBody();
            return body != null && body.isDying;
        }

        /// <summary>
        /// Returns true if the player is in imminent risk of death — a stricter
        /// version of <see cref="IsDying"/>. The game uses this to gate the
        /// "last stand" recovery roll.
        /// </summary>
        public static bool IsCriticallyDying()
        {
            var body = GameUtil.GetBody();
            return body != null && body.isCriticallyDying;
        }

        /// <summary>Returns true if the player's heart rate is below 20 BPM.</summary>
        public static bool IsInCardiacArrest()
        {
            var body = GameUtil.GetBody();
            return body != null && body.inCardiacArrest;
        }

        /// <summary>Returns true if the player is currently asleep.</summary>
        public static bool IsSleeping()
        {
            var body = GameUtil.GetBody();
            return body != null && body.sleeping;
        }

        /// <summary>Returns true if the player is currently performing a workout (pushups/squats/plank).</summary>
        public static bool IsExercising()
        {
            var body = GameUtil.GetBody();
            return body != null && body.exercising;
        }

        // State queries (extended)
        // The following fields are defined in other partial files.
        // - IsDisfigured, IsEyeGone, IsBothEyesGone  → Appearance.cs

        /// <summary>Returns true if the player is currently breathing (alive AND respiratoryRate > 10).</summary>
        public static bool IsBreathing()
        {
            var body = GameUtil.GetBody();
            return body != null && body.breathing;
        }

        /// <summary>Returns true if the player is currently submerged in water.</summary>
        public static bool IsInWater()
        {
            var body = GameUtil.GetBody();
            return body != null && body.inWater;
        }

        /// <summary>Returns true if the player has functional scuba gear (allows breathing underwater).</summary>
        public static bool HasScubaGear()
        {
            var body = GameUtil.GetBody();
            return body != null && body.hasScubaGear;
        }

        /// <summary>Returns true if the player is currently standing (not ragdolled).</summary>
        public static bool IsStanding()
        {
            var body = GameUtil.GetBody();
            return body != null && body.standing;
        }

        /// <summary>Returns true if the player is currently crouching.</summary>
        public static bool IsCrouching()
        {
            var body = GameUtil.GetBody();
            return body != null && body.crouching;
        }

        /// <summary>Returns true if the player is under the effect of hard stimulants (low/mid/high-grade).</summary>
        public static bool IsOnHardStimulants()
        {
            var body = GameUtil.GetBody();
            return body != null && body.onHardStimulants;
        }

        /// <summary>Returns true if the player has used a neural booster (permanent flag for the run).</summary>
        public static bool UsedNeuralBooster()
        {
            var body = GameUtil.GetBody();
            return body != null && body.usedNeuralBooster;
        }

        /// <summary>Returns true if the player is currently using a sleeping bag (improves sleep quality).</summary>
        public static bool IsUsingSleepingBag()
        {
            var body = GameUtil.GetBody();
            return body != null && body.usingSleepingBag;
        }

        /// <summary>Returns true if both hands have force &lt; 0.08 (unable to grip).</summary>
        public static bool IsBothHandsUnusable()
        {
            var body = GameUtil.GetBody();
            return body != null && body.bothHandsUnusable;
        }

        /// <summary>Returns true if totalHappiness > -75 (above medical treatment cutoff).</summary>
        public static bool IsAboveMedicalCutoff()
        {
            var body = GameUtil.GetBody();
            return body != null && body.aboveMedicalCutoff;
        }

        /// <summary>
        /// Returns true if the player can take a nap.
        /// Conditions: (energy &lt; 35 AND avgPain &lt; 31 AND sickness &lt; 80) OR holding SleepingPills.
        /// </summary>
        public static bool CanTakeNap()
        {
            var body = GameUtil.GetBody();
            return body != null && body.canTakeNap;
        }

        /// <summary>
        /// Returns true if the player is allowed to use items (totalHappiness > -20, or passes depression chance roll).
        /// Severe depression can probabilistically prevent item usage even if conscious.
        /// </summary>
        public static bool AllowUseItem()
        {
            var body = GameUtil.GetBody();
            return body != null && body.allowUseItem;
        }

        /// <summary>Returns true if the player has a pulmonary embolism (caused by high blood viscosity).</summary>
        public static bool HasPulmonaryEmbolism()
        {
            var body = GameUtil.GetBody();
            return body != null && body.hasPulmonaryEmbolism;
        }

        /// <summary>Returns true if fibrillation is forced on (will not auto-recover even if vitals stabilize).</summary>
        public static bool IsFibrillationForced()
        {
            var body = GameUtil.GetBody();
            return body != null && body.fibrillationForced;
        }

        /// <summary>Returns true if the player has already attempted the "last stand" recovery roll this run.</summary>
        public static bool HasTriedLastStand()
        {
            var body = GameUtil.GetBody();
            return body != null && body.triedRollingLastStand;
        }

        /// <summary>Returns true if the player has successfully triggered "last stand" recovery this run.</summary>
        public static bool HasSuccessfullyRolledLastStand()
        {
            var body = GameUtil.GetBody();
            return body != null && body.succesfullyRolledLastStand;
        }
    }
}
