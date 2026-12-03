using UnityEngine;

namespace ScavLib.util
{
    // Direct writes to player body fields.
    public static partial class PlayerUtil
    {
        // Raw writes (core vitals)

        /// <summary>RAW: set hunger. Range: -50 ~ 125 (game-clamped values).</summary>
        public static void SetHungerRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.hunger = Mathf.Clamp(value, -50f, 125f);
        }

        /// <summary>RAW: set thirst. Range: -50 ~ 250 (game-clamped values).</summary>
        public static void SetThirstRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.thirst = Mathf.Clamp(value, -50f, 250f);
        }

        /// <summary>RAW: set stamina. Range: 0 ~ 100.</summary>
        public static void SetStaminaRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.stamina = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set energy. Range: 0 ~ 100.</summary>
        public static void SetEnergyRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.energy = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set blood volume. Range: -100 ~ 200.</summary>
        public static void SetBloodVolumeRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.bloodVolume = Mathf.Clamp(value, -100f, 200f);
        }

        /// <summary>RAW: set blood oxygen. Range: 0 ~ 100.</summary>
        public static void SetBloodOxygenRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.bloodOxygen = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set heart rate. Range: 0 ~ 300.</summary>
        public static void SetHeartRateRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.heartRate = Mathf.Clamp(value, 0f, 300f);
        }

        /// <summary>RAW: set blood pressure. Range: 0 ~ 250.</summary>
        public static void SetBloodPressureRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.bloodPressure = Mathf.Clamp(value, 0f, 250f);
        }

        /// <summary>RAW: set respiratory rate. Range: 0 ~ 100.</summary>
        public static void SetRespiratoryRateRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.respiratoryRate = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set body temperature in Celsius. Range: 20 ~ 50.</summary>
        public static void SetTemperatureRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.temperature = Mathf.Clamp(value, 20f, 50f);
        }

        /// <summary>RAW: set consciousness. Range: 0 ~ 100.</summary>
        public static void SetConsciousnessRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.consciousness = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set brain health. Range: 0 ~ 100. Setting to 0 kills the player.</summary>
        public static void SetBrainHealthRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.brainHealth = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set base happiness (before modifiers). Range: -100 ~ 100.</summary>
        public static void SetHappinessRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.happiness = Mathf.Clamp(value, -100f, 100f);
        }

        // Raw writes (extended vitals)

        /// <summary>RAW: set blood viscosity. Range: -100 ~ 100.</summary>
        public static void SetBloodViscosityRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.bloodViscosity = Mathf.Clamp(value, -100f, 100f);
        }

        /// <summary>RAW: set blood vessel size. Range: 0.85 ~ 1.15.</summary>
        public static void SetBloodVesselSizeRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.bloodVesselSize = Mathf.Clamp(value, 0.85f, 1.15f);
        }

        /// <summary>RAW: set fibrillation progress. Range: 0 ~ 100.</summary>
        public static void SetFibrillationProgressRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.fibrillationProgress = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set heart rate pressure offset. Range: -30 ~ 80.</summary>
        public static void SetHeartRatePressureOffsetRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.heartRatePressureOffset = Mathf.Clamp(value, -30f, 80f);
        }

        /// <summary>RAW: set adrenaline. Range: 0 ~ 100.</summary>
        public static void SetAdrenalineRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.adrenaline = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set current adrenaline. Range: 0 ~ 100.</summary>
        public static void SetCurAdrenalineRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.curAdrenaline = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set septic shock. Range: 0 ~ 100.</summary>
        public static void SetSepticShockRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.septicShock = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set sickness amount. Range: 0 ~ 100.</summary>
        public static void SetSicknessAmountRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.sicknessAmount = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set venom total. Range: 0 ~ 100.</summary>
        public static void SetVenomTotalRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.venomTotal = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set venom current. Range: 0 ~ 100.</summary>
        public static void SetVenomCurrentRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.venomCurrent = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set internal bleeding. Range: 0 ~ 100.</summary>
        public static void SetInternalBleedingRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.internalBleeding = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set hemothorax. Range: 0 ~ 100.</summary>
        public static void SetHemothoraxRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.hemothorax = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set shock. Range: 0 ~ 100.</summary>
        public static void SetShockRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.shock = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set pain shock. Range: 0 ~ 1.</summary>
        public static void SetPainShockRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.painShock = Mathf.Clamp01(value);
        }

        /// <summary>RAW: set trauma amount. Range: 0 ~ 100.</summary>
        public static void SetTraumaAmountRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.traumaAmount = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set radiation sickness. Range: 0 ~ 100.</summary>
        public static void SetRadiationSicknessRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.radiationSickness = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set stroke amount. Range: 0 ~ 100.</summary>
        public static void SetStrokeAmountRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.strokeAmount = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set focused level. Range: 0 ~ 200.</summary>
        public static void SetFocusedLevelRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.focusedLevel = Mathf.Clamp(value, 0f, 200f);
        }

        /// <summary>RAW: set horrified level. Range: 0 ~ 200.</summary>
        public static void SetHorrifiedLevelRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.horrifiedLevel = Mathf.Clamp(value, 0f, 200f);
        }

        /// <summary>RAW: set brain grow sickness. Range: 0 ~ unbounded.</summary>
        public static void SetBrainGrowSicknessRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.brainGrowSickness = Mathf.Max(0f, value);
        }

        /// <summary>RAW: set wetness. Range: 0 ~ 100.</summary>
        public static void SetWetnessRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.wetness = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set dirtyness. Range: 0 ~ 100.</summary>
        public static void SetDirtynessRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.dirtyness = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set snow amount. Range: 0 ~ 100.</summary>
        public static void SetSnowAmountRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.snowAmount = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set hearing loss. Range: 0 ~ 100.</summary>
        public static void SetHearingLossRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.hearingLoss = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set claw regrow time. Range: 0 ~ unbounded.</summary>
        public static void SetClawRegrowTimeRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.clawRegrowTime = Mathf.Max(0f, value);
        }

        /// <summary>RAW: set claw health. Range: 0 ~ 100.</summary>
        public static void SetClawHealthRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.clawHealth = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set immunity. Range: 0 ~ 200.</summary>
        public static void SetImmunityRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.immunity = Mathf.Clamp(value, 0f, 200f);
        }

        /// <summary>RAW: set antibiotic immunity time. Range: 0 ~ unbounded.</summary>
        public static void SetAntibioticImmunityTimeRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.antibioticImmunityTime = Mathf.Max(0f, value);
        }

        /// <summary>RAW: set caffeinated timer. Range: 0 ~ unbounded.</summary>
        public static void SetCaffeinatedRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.caffeinated = Mathf.Max(0f, value);
        }

        /// <summary>RAW: set weight offset. Range: -80 ~ 100.</summary>
        public static void SetWeightOffsetRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.weightOffset = Mathf.Clamp(value, -80f, 100f);
        }

        /// <summary>RAW: set bad sleep amount. Range: 0 ~ unbounded.</summary>
        public static void SetBadSleepAmountRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.badSleepAmount = Mathf.Max(0f, value);
        }

        /// <summary>RAW: set last-stand time. Range: -10000 ~ 300.</summary>
        public static void SetLastStandTimeRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.lastStandTime = Mathf.Clamp(value, -10000f, 300f);
        }

        /// <summary>RAW: set good-sleep timestamp (Time.time). No clamp.</summary>
        public static void SetGoodSleepTimeRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.goodSleepTime = value;
        }

        /// <summary>RAW: set opiate happiness modifier. No clamp (drug-driven).</summary>
        public static void SetOpiateHappinessRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.opiateHappiness = value;
        }

        /// <summary>RAW: set antidepressant happiness modifier. No clamp (drug-driven).</summary>
        public static void SetAntidepressantHappinessRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.antidepressantHappiness = value;
        }

        /// <summary>RAW: set blood pressure change from medicine. No clamp (drug-driven offset).</summary>
        public static void SetBloodPressureChangeFromMedicineRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.bloodPressureChangeFromMedicine = value;
        }

        /// <summary>RAW: set desensitization multiplier. Range: 0 ~ 1.</summary>
        public static void SetDesensitizedMultRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.desensitizedMult = Mathf.Clamp01(value);
        }

        /// <summary>RAW: set corpses-seen counter. Range: 0 ~ unbounded.</summary>
        public static void SetCorpsesSeenRaw(int value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.corpsesSeen = Mathf.Max(0, value);
        }

        // Raw writes (boolean flags)

        /// <summary>RAW: set sleeping state.</summary>
        public static void SetSleepingRaw(bool value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.sleeping = value;
        }

        /// <summary>RAW: set disfigured state.</summary>
        public static void SetDisfiguredRaw(bool value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.disfigured = value;
        }

        /// <summary>RAW: set eye gone state (single eye lost).</summary>
        public static void SetEyeGoneRaw(bool value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.eyeGone = value;
        }

        /// <summary>RAW: set both eyes gone state (full blindness). Auto-cleared if eyeGone is false.</summary>
        public static void SetBothEyesGoneRaw(bool value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.bothEyesGone = value;
        }

        /// <summary>RAW: set fibrillation forced flag (forces ongoing fibrillation regardless of vitals).</summary>
        public static void SetFibrillationForcedRaw(bool value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.fibrillationForced = value;
        }

        /// <summary>RAW: set has pulmonary embolism flag (causes immediate dying state).</summary>
        public static void SetHasPulmonaryEmbolismRaw(bool value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.hasPulmonaryEmbolism = value;
        }

        /// <summary>RAW: set used-neural-booster flag (permanent for the run).</summary>
        /// <summary>RAW: set used-neural-booster flag (permanent for the run).</summary>
        public static void SetUsedNeuralBoosterRaw(bool value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.usedNeuralBooster = value;
        }

        /// <summary>RAW: set tried-rolling-last-stand flag. Set to false to allow another last-stand attempt.</summary>
        public static void SetTriedRollingLastStandRaw(bool value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.triedRollingLastStand = value;
        }

        /// <summary>RAW: set successfully-rolled-last-stand flag (statistics tracking).</summary>
        public static void SetSuccessfullyRolledLastStandRaw(bool value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.succesfullyRolledLastStand = value;
        }

        /// <summary>RAW: set using-sleeping-bag flag (improves sleep quality and insulation).</summary>
        public static void SetUsingSleepingBagRaw(bool value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.usingSleepingBag = value;
        }

        /// <summary>RAW: set base happiness. Range: -100 ~ 100.</summary>
        public static void SetHappinessBaseRaw(float value)
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            body.happiness = Mathf.Clamp(value, -100f, 100f);
        }

    }
}
