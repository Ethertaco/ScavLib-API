using UnityEngine;

namespace ScavLib.util
{
    // Recovery helpers and normal vital ranges.
    public static partial class PlayerUtil
    {
        // Recommended writes (respect game logic where possible)

        /// <summary>
        /// Add to hunger, clamped to 100. Negative amounts are allowed
        /// (e.g. simulating a debuff) but the result is clamped at -100.
        /// </summary>
        public static void Feed(float amount)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.hunger = Mathf.Clamp(body.hunger + amount, -100f, 100f);
        }

        /// <summary>Add to thirst, clamped to 200 (over-hydration possible above 175).</summary>
        public static void Hydrate(float amount)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.thirst = Mathf.Clamp(body.thirst + amount, 0f, 200f);
        }

        /// <summary>Add to stamina, clamped to 100.</summary>
        public static void RestoreStamina(float amount)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.stamina = Mathf.Clamp(body.stamina + amount, 0f, 100f);
        }

        /// <summary>Add to energy, clamped to 100.</summary>
        public static void RestoreEnergy(float amount)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.energy = Mathf.Clamp(body.energy + amount, 0f, 100f);
        }

        /// <summary>
        /// Reset all vitals to safe values and heal every limb. Mirrors the
        /// "last stand" recovery the game performs when the player narrowly
        /// avoids death. Does NOT regrow dismembered limbs — once a limb is
        /// gone, it stays gone.
        ///
        /// also clears any active Painkillers/Antidepressants/
        /// SleepingPills components and resets the bad-sleep timer, mirroring
        /// the full cleanup in Body.TryLastStand().
        /// </summary>
        public static void HealAll(Body body)
        {
            // Reset native recovery state.
            foreach (Limb limb in body.limbs)
            {
                limb.muscleHealth = 100f;
                limb.skinHealth = 100f;
                limb.boneHealTimer = 0f;
                limb.dislocationTimer = 0f;
                limb.infectionAmount = 0f;
                limb.bleedAmount = 0f;
                limb.pain = 0f;
                limb.shrapnel = 0;
                limb.infected = false;
            }
            body.brainHealth = 100f;
            body.bloodVolume = 100f;
            body.bloodOxygen = 100f;
            body.bloodPressure = 120f;
            body.heartRate = 70f;
            body.bloodVesselSize = 1f;
            body.bloodViscosity = 0f;
            body.respiratoryRate = 100f;
            body.strokeAmount = 0f;
            body.hasPulmonaryEmbolism = false;
            body.fibrillationProgress = 0f;
            body.hunger = 100f;
            body.thirst = 100f;
            body.septicShock = 0f;
            body.temperature = 37f;
            body.sicknessAmount = 0f;
            body.consciousness = 100f;
            body.stamina = 100f;
            body.energy = 100f;
            body.happiness = 0f;
            body.radiationSickness = 0f;
            body.internalBleeding = 0f;
            body.hemothorax = 0f;
            body.traumaAmount = 0f;
            body.dirtyness = 0f;
            body.wetness = 0f;
            body.badSleepAmount = 0f;
            body.hearingLoss = 0f;
            body.antidepressantHappiness = 0f;
            body.opiateHappiness = 0f;
            body.antibioticImmunityTime = 0f;
            body.adrenaline = 0f;
            body.curAdrenaline = 0f;
            body.venomCurrent = 0f;
            body.venomTotal = 0f;
            body.clawHealth = 100f;
            // Clear additional ScavLib state.
            body.focusedLevel = 0f;
            body.horrifiedLevel = 0f;
            body.snowAmount = 0f;

            Painkillers pk;
            if (body.TryGetComponent<Painkillers>(out pk))
                UnityEngine.Object.Destroy(pk);
            SleepingPills sp;
            if (body.TryGetComponent<SleepingPills>(out sp))
                UnityEngine.Object.Destroy(sp);
            Antidepressants ad;
            if (body.TryGetComponent<Antidepressants>(out ad))
                UnityEngine.Object.Destroy(ad);

            // Reset the remaining recovery fields.

            // Clear the Last Stand gate so TryLastStand can trigger again.
            body.triedRollingLastStand = false;
            body.succesfullyRolledLastStand = false;

            // Clear lastStandTime to prevent happiness from decaying at 5 per second.
            body.lastStandTime = -1000f;

            // Stop timed status coroutines, including leftover stimulant and sedative effects.
            CoUtils.instance.CancelAll();

            // Reset multipliers for movement speed, blood pressure and carry capacity.
            body.weightOffset = 0f;

            // Clear disfigurement so head muscle capacity is no longer capped at 50.
            body.disfigured = false;

            // Clear missing-eye flags so bothEyesGone can recalculate.
            body.eyeGone = false;
            body.bothEyesGone = false;

            // Reset rate offsets that affect heart rate and blood pressure.
            body.bloodPressureChangeFromMedicine = 0f;

            // Clear caffeine's double stamina recovery and reduced energy use.
            body.caffeinated = 0f;

            // Clear the effect immediately instead of waiting for its timer to expire.
            body.brainGrowSickness = 0f;

            // Clear the effect that triples claw growth.
            body.clawRegrowTime = 0f;
        }
    }
}
