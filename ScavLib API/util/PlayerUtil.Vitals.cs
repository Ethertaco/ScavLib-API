using UnityEngine;

namespace ScavLib.util
{
    // Player vitals and derived body measurements.
    public static partial class PlayerUtil
    {
        // Vital sign reads (core)

        /// <summary>Blood oxygen saturation, 0~100. Normal: ~98.</summary>
        public static float GetBloodOxygen()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.bloodOxygen : 0f;
        }

        /// <summary>Blood volume. Normal: 100, max: 200, can go negative on heavy bleeding.</summary>
        public static float GetBloodVolume()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.bloodVolume : 0f;
        }

        /// <summary>Heart rate in BPM. Normal: ~70. Below 20 = cardiac arrest.</summary>
        public static float GetHeartRate()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.heartRate : 0f;
        }

        /// <summary>Systolic blood pressure. Normal: ~120.</summary>
        public static float GetBloodPressure()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.bloodPressure : 0f;
        }

        /// <summary>Respiratory rate, 0~100. Normal: ~100.</summary>
        public static float GetRespiratoryRate()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.respiratoryRate : 0f;
        }

        /// <summary>Body temperature in Celsius. Normal: 36.6 ~ 37.</summary>
        public static float GetTemperature()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.temperature : 0f;
        }

        /// <summary>Hunger value. Normal: 100, max: 125. Below 0 = starving (muscle loss).</summary>
        public static float GetHunger()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.hunger : 0f;
        }

        /// <summary>Thirst value. Normal: 100, max: 250. Above 175 = over-hydration. Below 0 = blood viscosity rising.</summary>
        public static float GetThirst()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.thirst : 0f;
        }

        /// <summary>Stamina, 0~100.</summary>
        public static float GetStamina()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.stamina : 0f;
        }

        /// <summary>Energy (sleep), 0~100. Below 7 = exhausted.</summary>
        public static float GetEnergy()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.energy : 0f;
        }

        /// <summary>Consciousness, 0~100. Below 30 = incapacitated.</summary>
        public static float GetConsciousness()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.consciousness : 0f;
        }

        /// <summary>Brain health, 0~100. At 0 = dead.</summary>
        public static float GetBrainHealth()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.brainHealth : 0f;
        }

        /// <summary>
        /// Composite happiness score, -100~100. This is the game's <c>totalHappiness</c>
        /// property which factors in pain, hunger, sickness, drugs, and many other
        /// modifiers. The raw <c>happiness</c> field is the base value before modifiers.
        /// </summary>
        public static float GetHappiness()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.totalHappiness : 0f;
        }

        // Vital sign reads (extended)
        // The following fields are defined in other partial files.
        // - GetClawHealth, GetWeightOffset, GetHorrifiedLevel  → Appearance.cs
        // - GetOpiateHappiness, GetAntidepressantHappiness, GetCaffeinated → Drugs.cs
        // - GetBadSleepAmount, GetGoodSleepTime  → Sleep.cs
        // - GetLastStandTime, GetAntibioticImmunityTime  → LastStand.cs

        /// <summary>Blood viscosity, -100~100. Affects circulation efficiency. Above 90 may trigger pulmonary embolism.</summary>
        public static float GetBloodViscosity()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.bloodViscosity : 0f;
        }

        /// <summary>Blood vessel size multiplier, 0.85~1.15. Affects blood pressure inversely.</summary>
        public static float GetBloodVesselSize()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.bloodVesselSize : 1f;
        }

        /// <summary>Fibrillation progress, 0~100. At 100 = cardiac arrest.</summary>
        public static float GetFibrillationProgress()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.fibrillationProgress : 0f;
        }

        /// <summary>Heart rate pressure offset, -30~80. Internal circulation tuning value.</summary>
        public static float GetHeartRatePressureOffset()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.heartRatePressureOffset : 0f;
        }

        /// <summary>Adrenaline level, 0~100. Suppresses pain and increases heart rate.</summary>
        public static float GetAdrenaline()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.adrenaline : 0f;
        }

        /// <summary>Current adrenaline (active effect), 0~100. Lerps toward <c>adrenaline</c>.</summary>
        public static float GetCurAdrenaline()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.curAdrenaline : 0f;
        }

        /// <summary>Septic shock level, 0~100. Above 75 = dying.</summary>
        public static float GetSepticShock()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.septicShock : 0f;
        }

        /// <summary>Sickness amount, 0~100. Above 80 = can't sleep naturally.</summary>
        public static float GetSicknessAmount()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.sicknessAmount : 0f;
        }

        /// <summary>Total venom load, 0~100. From venomous creatures. Decays over time.</summary>
        public static float GetVenomTotal()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.venomTotal : 0f;
        }

        /// <summary>Current venom effect, 0~100. Lerps toward venomTotal.</summary>
        public static float GetVenomCurrent()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.venomCurrent : 0f;
        }

        /// <summary>Internal bleeding severity, 0~100. Causes hemothorax over time.</summary>
        public static float GetInternalBleeding()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.internalBleeding : 0f;
        }

        /// <summary>Hemothorax (blood in chest cavity), 0~100. Causes chest pain and breathing issues.</summary>
        public static float GetHemothorax()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.hemothorax : 0f;
        }

        /// <summary>Shock level, 0~100. At 100 = forced ragdoll.</summary>
        public static float GetShock()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.shock : 0f;
        }

        /// <summary>Pain-induced shock, 0~1. At 0.66+ = unconscious.</summary>
        public static float GetPainShock()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.painShock : 0f;
        }

        /// <summary>Trauma accumulation, 0~100. From sustained high pain.</summary>
        public static float GetTraumaAmount()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.traumaAmount : 0f;
        }

        /// <summary>Radiation sickness, 0~100. Above 60 = dying.</summary>
        public static float GetRadiationSickness()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.radiationSickness : 0f;
        }

        /// <summary>Stroke severity, 0~100. Above 50 = dying. Auto-increments once started.</summary>
        public static float GetStrokeAmount()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.strokeAmount : 0f;
        }

        /// <summary>Focused level, 0~200. Opposite of horrified; improves performance. Decays at 20/sec.</summary>
        public static float GetFocusedLevel()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.focusedLevel : 0f;
        }

        /// <summary>Brain growth sickness (from certain mutations), 0~unbounded. Decays at 1/sec.</summary>
        public static float GetBrainGrowSickness()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.brainGrowSickness : 0f;
        }

        /// <summary>Base happiness (before modifiers), -100~100. For composite value, use <see cref="GetHappiness"/>.</summary>
        public static float GetHappinessBase()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.happiness : 0f;
        }

        /// <summary>Wetness level, 0~100. Causes temperature loss; triggers dog-shake when cold.</summary>
        public static float GetWetness()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.wetness : 0f;
        }

        /// <summary>Dirtiness level, 0~100. Increases infection risk and affects food sickness chance.</summary>
        public static float GetDirtyness()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.dirtyness : 0f;
        }

        /// <summary>Snow accumulation on body, 0~100. From cold environments.</summary>
        public static float GetSnowAmount()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.snowAmount : 0f;
        }

        /// <summary>Hearing loss severity, 0~100. Decays at 0.05/sec.</summary>
        public static float GetHearingLoss()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.hearingLoss : 0f;
        }

        /// <summary>Claw regrow timer, 0~unbounded. Counts down before regrowth boost ends.</summary>
        public static float GetClawRegrowTime()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.clawRegrowTime : 0f;
        }

        /// <summary>Immunity score, 0~200. Fights off infections.</summary>
        public static float GetImmunity()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.immunity : 0f;
        }

        /// <summary>Average pain across all non-dismembered limbs, 0~100. Computed per-frame.</summary>
        public static float GetAveragePain()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.averagePain : 0f;
        }

        /// <summary>Total bleed speed summed across all limbs. Computed per-frame.</summary>
        public static float GetTotalBleedSpeed()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.totalBleedSpeed : 0f;
        }

        /// <summary>Temperature difference from normal (37°C). Computed per-frame: temperature - 37.</summary>
        public static float GetTempDiffFromNormal()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.tempDiffFromNormal : 0f;
        }

        // Computed read-only properties

        /// <summary>Blood volume as percentage, 0~1.5. Normal: 0.5~1.0. Computed: 0.5 + bloodVolume/200.</summary>
        public static float GetBloodVolumePercentage()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.bloodVolumePercentage : 0.5f;
        }

        /// <summary>True if fibrillation is actively rising (worsening due to low oxygen, low BP, high HR, etc.).</summary>
        public static bool IsFibrillationRising()
        {
            var body = GameUtil.GetBody();
            return body != null && body.fibrillationRising;
        }

        /// <summary>True if brain is dying (BP &lt; 10 AND consciousness &lt; 5).</summary>
        public static bool IsBrainDying()
        {
            var body = GameUtil.GetBody();
            return body != null && body.brainDying;
        }

        /// <summary>Current weight movement multiplier (private set, updated per-second). Affected by weightOffset.</summary>
        public static float GetCurrentWeightMovementMult()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.currentWeightMovementMult : 1f;
        }

        /// <summary>Current temperature movement multiplier (private set, updated per-second). Affected by cold/heat.</summary>
        public static float GetCurrentTemperatureMovementMult()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.currentTemperatureMovementMult : 1f;
        }

        /// <summary>Blood clotting speed multiplier (private set). Affected by viscosity and venom.</summary>
        public static float GetBleedClottingSpeed()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.bleedClottingSpeed : 0.025f;
        }

        /// <summary>Bleeding speed multiplier (private set). Affected by viscosity.</summary>
        public static float GetBleedingSpeedMultiplier()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.bleedingSpeedMultiplier : 0.01f;
        }

        /// <summary>Thirst-driven blood pressure multiplier (private set). Computed per-second from thirstBloodPressureCurve.</summary>
        public static float GetThirstBloodPressure()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.thirstBloodPressure : 1f;
        }

        /// <summary>Current hunger-driven limb heal rate (private set). Computed per-frame from hungerLimbHeal curve.</summary>
        public static float GetHungerLimbHealCurrent()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.hungerLimbHealCurrent : 0f;
        }

        /// <summary>Current immunity-to-infection-speed multiplier. Updated per-second from immunityInfectionSpeed curve.</summary>
        public static float GetCurImmunityMult()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.curImmunityMult : 1f;
        }

        /// <summary>Desensitization multiplier, 0~1. 1 = fully sensitive, lower = desensitized to gore/horror.</summary>
        public static float GetDesensitizedMult()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.desensitizedMult : 1f;
        }

        /// <summary>Number of corpses seen this run. Drives desensitization.</summary>
        public static int GetCorpsesSeen()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.corpsesSeen : 0;
        }

        /// <summary>Formatted blood pressure readout for UI, e.g. "120/80".</summary>
        public static string GetBloodPressureReadout()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.bloodPressureReadout : "120/80";
        }

        /// <summary>Formatted respiratory rate readout for UI, e.g. "25/m".</summary>
        public static string GetRespiratoryRateReadout()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.respiratoryRateReadout : "25/m";
        }
    }
}
