using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using ScavLib.compat.casmp;
using ScavLib.event_bus.events;
using UnityEngine;

namespace ScavLib.event_bus.patches
{
    internal static class GameplayObservation
    {
        internal static bool InWorld => WorldGeneration.world && WorldGeneration.world.worldExists &&
            !WorldGeneration.world.generatingWorld;
    }

    [HarmonyPatch]
    internal static class BodyActionEvents
    {
        private sealed class LimbSample
        {
            internal WorldGeneration World;
            internal int Layer;
            internal float Time, Skin, Muscle;
        }

        private static readonly ConditionalWeakTable<Limb, LimbSample> Samples = new ConditionalWeakTable<Limb, LimbSample>();

        [HarmonyPatch(typeof(Body), "FixedUpdate")]
        [HarmonyPostfix]
        private static void WatchInjury(Body __instance)
        {
            if (!EventBus.IsObserved<LimbDamagedEvent>() || !GameplayObservation.InWorld || __instance.limbs == null ||
                (TogetherSession.IsRemoteClient && __instance != PlayerCamera.main?.body)) return;

            var world = WorldGeneration.world;
            float time = Time.fixedTime;
            foreach (var limb in __instance.limbs)
            {
                if (!limb) continue;
                var sample = Samples.GetOrCreateValue(limb);
                bool continuous = sample.World == world && sample.Layer == world.biomeDepth &&
                    time - sample.Time <= Time.fixedDeltaTime * 1.5f;
                float skin = Mathf.Max(0f, sample.Skin - limb.skinHealth);
                float muscle = Mathf.Max(0f, sample.Muscle - limb.muscleHealth);
                sample.World = world;
                sample.Layer = world.biomeDepth;
                sample.Time = time;
                sample.Skin = limb.skinHealth;
                sample.Muscle = limb.muscleHealth;
                if (continuous && skin + muscle > 0f)
                    EventBus.Post(new LimbDamagedEvent(__instance, limb, skin, muscle));
            }
        }

        [HarmonyPatch(typeof(Skills), nameof(Skills.AddExp))]
        [HarmonyPrefix]
        private static void BeforeExperience(Skills __instance, int stat, out int __state) =>
            __state = EventBus.IsObserved<SkillLeveledUpEvent>() ? Level(__instance, stat) : -1;

        [HarmonyPatch(typeof(Skills), nameof(Skills.AddExp))]
        [HarmonyPostfix]
        private static void AfterExperience(Skills __instance, int stat, int __state)
        {
            if (__state < 0) return;
            int level = Level(__instance, stat);
            if (level <= __state) return;

            var local = PlayerCamera.main?.body;
            if (local && local.skills == __instance)
            {
                EventBus.Post(new SkillLeveledUpEvent(local, Skill(stat), __state, level));
                return;
            }
            foreach (var body in UnityEngine.Object.FindObjectsOfType<Body>())
            {
                if (body.skills != __instance) continue;
                EventBus.Post(new SkillLeveledUpEvent(body, Skill(stat), __state, level));
                return;
            }
        }

        private static PlayerSkill Skill(int stat) =>
            stat == 0 ? PlayerSkill.Strength : stat == 1 ? PlayerSkill.Resilience : PlayerSkill.Intelligence;

        private static int Level(Skills skills, int stat) => stat == 0 ? skills.STR : stat == 1 ? skills.RES : skills.INT;

        [HarmonyPatch(typeof(Body), nameof(Body.TryLastStand))]
        [HarmonyPrefix]
        private static void BeforeLastStand(Body __instance, out (bool Rolled, float Time) __state) =>
            __state = (__instance.succesfullyRolledLastStand, __instance.lastStandTime);

        [HarmonyPatch(typeof(Body), nameof(Body.TryLastStand))]
        [HarmonyPostfix]
        private static void AfterLastStand(Body __instance, bool __runOriginal, (bool Rolled, float Time) __state)
        {
            if (__runOriginal && __instance.succesfullyRolledLastStand &&
                (!__state.Rolled || __instance.lastStandTime != __state.Time) && EventBus.IsObserved<LastStandEvent>())
                EventBus.Post(new LastStandEvent(__instance));
        }
    }

    [HarmonyPatch]
    internal static class BodyHealedPatch
    {
        // The supported demo has no full-body heal entry point.
        private static bool Prepare() => TargetMethod() != null;
        private static MethodBase TargetMethod() => AccessTools.DeclaredMethod(typeof(Body), "Heal");

        [HarmonyPostfix]
        private static void Postfix(Body __instance, bool __runOriginal)
        {
            if (__runOriginal && EventBus.IsObserved<BodyHealedEvent>()) EventBus.Post(new BodyHealedEvent(__instance));
        }
    }

    [HarmonyPatch]
    internal static class LimbTreatmentEvents
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(PlayerCamera), nameof(PlayerCamera.ApplyWoundItem));
            var type = TogetherSession.Assembly?.GetType("Together.PlayerCamera_ApplyWoundItem_MultiplayerPatch");
            if (type != null && AccessTools.DeclaredMethod(type, "ForceApplyWoundItem",
                    new[] { typeof(Body), typeof(Limb), typeof(Item) }) is MethodInfo force)
                yield return force;
        }

        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> ObserveApplications(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var invoke = AccessTools.DeclaredMethod(typeof(ItemInfo.UseLimb), "Invoke");
            var liquid = AccessTools.DeclaredMethod(typeof(WaterContainerItem), nameof(WaterContainerItem.ApplyToLimb));
            var cameraBody = AccessTools.Field(typeof(PlayerCamera), nameof(PlayerCamera.body));
            foreach (var instruction in instructions)
            {
                string replacement = instruction.Calls(invoke) ? nameof(ApplyItem) :
                    instruction.Calls(liquid) ? nameof(ApplyLiquid) : null;
                if (replacement != null)
                {
                    var actor = new CodeInstruction(OpCodes.Ldarg_0);
                    actor.labels.AddRange(instruction.labels);
                    instruction.labels.Clear();
                    yield return actor;
                    if (__originalMethod.DeclaringType == typeof(PlayerCamera))
                        yield return new CodeInstruction(OpCodes.Ldfld, cameraBody);
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.DeclaredMethod(typeof(LimbTreatmentEvents), replacement);
                }
                yield return instruction;
            }
        }

        private static void ApplyItem(ItemInfo.UseLimb action, Limb limb, Item item, Body actor)
        {
            string id = item.id;
            action(limb, item);
            if (EventBus.IsObserved<LimbTreatedEvent>())
                EventBus.Post(new LimbTreatedEvent(actor, limb, item, id));
        }

        private static void ApplyLiquid(WaterContainerItem container, Limb limb, float volume, Body actor)
        {
            bool observe = EventBus.IsObserved<LimbTreatedEvent>();
            float before = observe ? container.CurrentTotal : 0f;
            var item = observe ? container.GetComponent<Item>() : null;
            string id = item ? item.id : null;
            container.ApplyToLimb(limb, volume);
            if (observe && container && before > container.CurrentTotal)
                EventBus.Post(new LimbTreatedEvent(actor, limb, item, id));
        }
    }
}
