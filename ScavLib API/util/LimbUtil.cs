using System.Collections.Generic;
using UnityEngine;

namespace ScavLib.util
{
    /// <summary>
    /// Identifies a limb on the player's body by semantic name. The values
    /// match the indices used internally by <c>Body.limbs[]</c> and the
    /// game's moodle system.
    ///
    /// Indices were derived from MoodleManager's hardcoded references:
    ///   limbs[0] = head/neck (jaw, brain, concussion checks)
    ///   limbs[1] = thorax/chest (ribs, breathing, hemothorax)
    ///   limbs[2] = pelvis/spine (referenced as the "base" limb for posture)
    /// Remaining indices are arms and legs in body-defined order.
    /// </summary>
    public enum LimbSlot
    {
        Head = 0,
        Thorax = 1,
        Pelvis = 2,
    }

    /// <summary>
    /// Safe wrappers around <c>Body.limbs[]</c>. All methods return safe
    /// defaults when no world is loaded or the requested limb does not exist.
    /// </summary>
    public static class LimbUtil
    {
        // Limb access

        /// <summary>
        /// Get the limb at the given index, or null if out of range / not in game.
        /// </summary>
        public static Limb GetLimb(int index)
        {
            var body = GameUtil.GetBody();
            if (body == null || body.limbs == null) return null;
            if (index < 0 || index >= body.limbs.Length) return null;
            return body.limbs[index];
        }

        /// <summary>
        /// Get a named limb (head, thorax, pelvis).
        /// </summary>
        public static Limb GetLimb(LimbSlot slot)
        {
            return GetLimb((int)slot);
        }

        /// <summary>
        /// Find a limb by its <c>GameObject.name</c>. Returns null if not found.
        /// </summary>
        public static Limb GetLimbByName(string name)
        {
            var body = GameUtil.GetBody();
            return body != null ? body.LimbByName(name) : null;
        }

        /// <summary>
        /// Get all limbs on the player's body. Returns an empty list if not in game.
        /// </summary>
        public static List<Limb> GetAllLimbs()
        {
            var body = GameUtil.GetBody();
            if (body == null || body.limbs == null) return new List<Limb>();
            return new List<Limb>(body.limbs);
        }

        // Aggregate state queries

        /// <summary>Returns true if any non-dismembered limb is broken.</summary>
        public static bool HasBrokenBone()
        {
            var body = GameUtil.GetBody();
            if (body == null || body.limbs == null) return false;
            foreach (var limb in body.limbs)
                if (limb != null && !limb.dismembered && limb.broken) return true;
            return false;
        }

        /// <summary>Returns true if any non-dismembered limb is dislocated.</summary>
        public static bool HasDislocation()
        {
            var body = GameUtil.GetBody();
            if (body == null || body.limbs == null) return false;
            foreach (var limb in body.limbs)
                if (limb != null && !limb.dismembered && limb.dislocated) return true;
            return false;
        }

        /// <summary>Returns true if any non-dismembered limb has an active infection.</summary>
        public static bool HasInfection()
        {
            var body = GameUtil.GetBody();
            if (body == null || body.limbs == null) return false;
            foreach (var limb in body.limbs)
                if (limb != null && !limb.dismembered && limb.infected) return true;
            return false;
        }

        /// <summary>Returns true if any limb has been dismembered.</summary>
        public static bool HasDismemberment()
        {
            var body = GameUtil.GetBody();
            if (body == null || body.limbs == null) return false;
            foreach (var limb in body.limbs)
                if (limb != null && limb.dismembered) return true;
            return false;
        }

        /// <summary>
        /// The highest infection amount across all non-dismembered limbs.
        /// 0~100. Returns 0 if not in game.
        /// </summary>
        public static float GetMaxInfection()
        {
            var body = GameUtil.GetBody();
            if (body == null || body.limbs == null) return 0f;
            float max = 0f;
            foreach (var limb in body.limbs)
            {
                if (limb == null || limb.dismembered) continue;
                if (limb.infectionAmount > max) max = limb.infectionAmount;
            }
            return max;
        }

        /// <summary>
        /// Average pain across all non-dismembered limbs. Mirrors the game's
        /// own <c>Body.averagePain</c>.
        /// </summary>
        public static float GetAveragePain()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.averagePain : 0f;
        }

        /// <summary>
        /// Total bleed speed summed across all limbs (game uses this for
        /// the "bleeding" moodle thresholds — see <see cref="PlayerUtil.Thresholds.BLEED_SPEED_CRITICAL"/>).
        /// </summary>
        public static float GetTotalBleedSpeed()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.totalBleedSpeed : 0f;
        }

        // Per-limb manipulation (recommended path)

        /// <summary>Heal a single limb to full skin and muscle health, clear bleeding and infection.</summary>
        public static void HealLimb(Limb limb)
        {
            if (limb == null || limb.dismembered) return;
            limb.skinHealth = 100f;
            limb.muscleHealth = 100f;
            limb.bleedAmount = 0f;
            limb.pain = 0f;
            limb.infectionAmount = 0f;
            limb.infected = false;
            limb.shrapnel = 0;
            if (limb.broken) limb.MendBone();
            if (limb.dislocated) limb.UnDislocate();
        }

        /// <summary>Heal the limb at the given index. See <see cref="HealLimb(Limb)"/>.</summary>
        public static void HealLimb(int index) => HealLimb(GetLimb(index));

        /// <summary>Apply damage to a limb's skin (clamped 0~100).</summary>
        public static void DamageSkin(Limb limb, float amount)
        {
            if (limb == null) return;
            limb.skinHealth = Mathf.Clamp(limb.skinHealth - amount, 0f, 100f);
        }

        /// <summary>Apply damage to a limb's muscle (clamped 0~100).</summary>
        public static void DamageMuscle(Limb limb, float amount)
        {
            if (limb == null) return;
            limb.muscleHealth = Mathf.Clamp(limb.muscleHealth - amount, 0f, 100f);
        }

        // Per-limb raw writes

        /// <summary>RAW: set skin health on a limb. Range: 0 ~ 100.</summary>
        public static void SetSkinHealthRaw(Limb limb, float value)
        {
            if (limb == null) return;
            limb.skinHealth = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set muscle health on a limb. Range: 0 ~ 100.</summary>
        public static void SetMuscleHealthRaw(Limb limb, float value)
        {
            if (limb == null) return;
            limb.muscleHealth = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set bleed amount on a limb. Range: 0 ~ 100.</summary>
        public static void SetBleedRaw(Limb limb, float value)
        {
            if (limb == null) return;
            limb.bleedAmount = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set pain on a limb. Range: 0 ~ 100.</summary>
        public static void SetPainRaw(Limb limb, float value)
        {
            if (limb == null) return;
            limb.pain = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>RAW: set infection amount on a limb. Range: 0 ~ 100. Auto-clears infected flag at 0.</summary>
        public static void SetInfectionRaw(Limb limb, float value)
        {
            if (limb == null) return;
            limb.infectionAmount = Mathf.Clamp(value, 0f, 100f);
            if (value <= 0f) limb.infected = false;
            else if (value > 0f) limb.infected = true;
        }
    }
}
