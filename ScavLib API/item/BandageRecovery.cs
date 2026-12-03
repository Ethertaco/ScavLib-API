using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScavLib.compat.casmp;
using ScavLib.event_bus.patches;
using ScavLib.save;
using UnityEngine;

namespace ScavLib.item
{
    [HarmonyPatch(typeof(Body), "FixedUpdate")]
    internal static class BandageRecovery
    {
        private static readonly System.Reflection.FieldInfo Prosthetics = typeof(Limb).GetField("prostheticInfo");
        private static readonly System.Reflection.FieldInfo ProstheticFlag = Prosthetics?.FieldType.GetField("hasProsthetic");

        private sealed class Recovery
        {
            internal float Amount;
            internal float Seconds;
        }

        private static readonly ConditionalWeakTable<Limb, Recovery> Timers = new ConditionalWeakTable<Limb, Recovery>();

        internal static void Initialize() => ModSave.Register("com.kanisuko.scavlib", "bandage-recovery", ModSaveScope.Limb, 1,
            context => Timers.TryGetValue(context.Limb, out var recovery) ?
                new JObject { ["amount"] = recovery.Amount, ["seconds"] = recovery.Seconds } : null,
            (context, version, data) =>
            {
                if (version == 1 && data is JObject values)
                    Add(context.Limb, values.Value<float>("amount"), values.Value<float>("seconds"));
            });

        internal static void Add(Limb limb, float amount, float seconds)
        {
            if (!limb || !CanHeal(limb) ||
                !(amount > 0f && seconds > 0f) || float.IsInfinity(amount) || float.IsInfinity(seconds)) return;
            var recovery = Timers.GetOrCreateValue(limb);
            recovery.Amount = Mathf.Min(100f, recovery.Amount + amount);
            recovery.Seconds = Mathf.Max(recovery.Seconds, seconds);
        }

        private static void Postfix(Body __instance)
        {
            if (!__instance.alive || __instance.limbs == null || !GameplayObservation.InWorld ||
                (TogetherSession.IsRemoteClient && __instance != PlayerCamera.main?.body)) return;
            foreach (var limb in __instance.limbs)
            {
                if (!limb || !Timers.TryGetValue(limb, out var recovery)) continue;
                if (!CanHeal(limb))
                {
                    Timers.Remove(limb);
                    continue;
                }
                float elapsed = Mathf.Min(Time.fixedDeltaTime, recovery.Seconds);
                float healed = recovery.Amount * (elapsed / recovery.Seconds);
                limb.muscleHealth = Mathf.Min(100f, limb.muscleHealth + healed);
                recovery.Amount -= healed;
                recovery.Seconds -= elapsed;
                if (recovery.Amount <= 0f || recovery.Seconds <= 0f) Timers.Remove(limb);
            }
        }

        private static bool CanHeal(Limb limb) => !limb.dismembered && !(ProstheticFlag?.GetValue(Prosthetics.GetValue(limb)) is true);
    }
}
