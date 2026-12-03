using UnityEngine;

namespace ScavLib.util
{
    // Drug effects and stimulant state.
    public static partial class PlayerUtil
    {
        // Drug component queries

        /// <summary>
        /// True if the player currently has the <see cref="Painkillers"/>
        /// component active. Painkillers is added when the player uses
        /// opiates and is destroyed when the effect wears off.
        /// </summary>
        public static bool HasPainkillers()
        {
            var body = GameUtil.GetBody();
            return body != null && body.GetComponent<Painkillers>() != null;
        }

        /// <summary>
        /// True if the player currently has the <see cref="Antidepressants"/>
        /// component active.
        /// </summary>
        public static bool HasAntidepressants()
        {
            var body = GameUtil.GetBody();
            return body != null && body.GetComponent<Antidepressants>() != null;
        }

        /// <summary>
        /// True if the player currently has the <see cref="SleepingPills"/>
        /// component active.
        /// </summary>
        public static bool HasSleepingPills()
        {
            var body = GameUtil.GetBody();
            return body != null && body.GetComponent<SleepingPills>() != null;
        }

        // Drug component removal

        /// <summary>
        /// Remove the <see cref="Painkillers"/> component from the player,
        /// if present. This immediately ends opiate effects (opiateHappiness
        /// will decay back to 0 as the field is no longer being driven).
        ///
        /// Mirrors the cleanup the game itself does in TryLastStand().
        /// Safe to call when not in game or when no Painkillers component
        /// exists — no-op in those cases.
        /// </summary>
        public static void RemovePainkillers()
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            Painkillers pk;
            if (body.TryGetComponent<Painkillers>(out pk))
                Object.Destroy(pk);
        }

        /// <summary>
        /// Remove the <see cref="Antidepressants"/> component from the player,
        /// if present. See <see cref="RemovePainkillers"/> for behavior.
        /// </summary>
        public static void RemoveAntidepressants()
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            Antidepressants ad;
            if (body.TryGetComponent<Antidepressants>(out ad))
                Object.Destroy(ad);
        }

        /// <summary>
        /// Remove the <see cref="SleepingPills"/> component from the player,
        /// if present. See <see cref="RemovePainkillers"/> for behavior.
        /// </summary>
        public static void RemoveSleepingPills()
        {
            var body = GameUtil.GetBody();
            if (body == null) return;
            SleepingPills sp;
            if (body.TryGetComponent<SleepingPills>(out sp))
                Object.Destroy(sp);
        }

        // Drug-driven happiness modifiers

        /// <summary>
        /// Opiate-derived happiness bonus. Added directly to the
        /// <c>totalHappiness</c> calculation. Normally driven by the
        /// Painkillers component; reads as 0 when no opiates are active.
        /// </summary>
        public static float GetOpiateHappiness()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.opiateHappiness : 0f;
        }

        /// <summary>
        /// Antidepressant-derived happiness bonus. Added directly to the
        /// <c>totalHappiness</c> calculation. Normally driven by the
        /// Antidepressants component; reads as 0 when no antidepressants
        /// are active.
        /// </summary>
        public static float GetAntidepressantHappiness()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.antidepressantHappiness : 0f;
        }

        /// <summary>
        /// Caffeine timer in seconds. While &gt; 0:
        ///   • Stamina regen ×2
        ///   • Energy drain ×0.55
        ///   • Stamina drain while exercising ×0.25
        /// Decays at 1/s. Set to 200 by Last Stand recovery and 180+ on
        /// good-quality sleep.
        /// </summary>
        public static float GetCaffeinated()
        {
            var body = GameUtil.GetBody();
            return body != null ? body.caffeinated : 0f;
        }
    }
}
