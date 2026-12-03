using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using ScavLib.compat.casmp;
using ScavLib.compat.ccl;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace ScavLib.item.patches
{
    internal static class AdvancedItemPatches
    {
        private static readonly System.Reflection.MethodInfo RefreshLight = AccessTools.DeclaredMethod(typeof(Light2D), "MarkForUpdate");

        internal static string UnavailableField(AdvancedItemSettings settings)
        {
            if ((settings.Gun != null || settings.Caliber.HasValue || settings.AmmoCapacity.HasValue || settings.StartingRounds.HasValue) &&
                !IsApplied(nameof(ConfigureAdvancedItemPatch))) return "ammo";
            if (settings.Light != null && (!IsApplied(nameof(ConfigureAdvancedItemPatch)) ||
                (!settings.AttachItemLight && !IsApplied(nameof(NativeFlashlightPatch)))))
                return settings.AttachItemLight ? "itemLight" : "flashlight.light";
            if (settings.Battery != null && !IsApplied(nameof(ConfigureBatteryPatch))) return "battery";
            if (settings.Gun?.HasShotCallbacks == true && !IsApplied(nameof(AdvancedGunTriggerPatch)))
                return "gun.shotCallbacks";
            if ((settings.WornOffset.HasValue || settings.WornParts.Count > 0) && !IsApplied(nameof(AdvancedWearablePositionPatch)))
                return "wearable";
            return null;
        }

        [HarmonyPatch(typeof(BatteryItem), "Awake")]
        internal static class ConfigureBatteryPatch
        {
            private static void Prefix(BatteryItem __instance, out DeviceBatteryOptions __state)
            {
                var item = __instance.GetComponent<Item>();
                __state = CustomItemRegistry.TryGetRuntime(item.id, out var definition) ? definition.Advanced?.Battery : null;
                if (__state == null) return;
                __instance.preset = __state.Preset ?? __instance.preset;
                if (__state.SpawnWithBattery is bool install) __instance.notSpawnWithBattery = !install;
            }

            private static void Postfix(BatteryItem __instance, DeviceBatteryOptions __state)
            {
                if (__state == null) return;
                if (__instance.notSpawnWithBattery)
                {
                    __instance.batteryType = null;
                    __instance.maxCharge = 0f;
                    __instance.GetComponent<Item>().condition = 0f;
                }
                else if (__state.InitialCharge is float charge) __instance.GetComponent<Item>().condition = charge;
            }
        }

        private static bool IsApplied(string name) => ScavLibPlugin.PatchStatus.TryGetValue(name, out var applied) && applied;

        [HarmonyPatch(typeof(Item), "Awake")]
        internal static class ConfigureAdvancedItemPatch
        {
            private static void Postfix(Item __instance)
            {
                if (!CustomItemRegistry.TryGetRuntime(__instance.id, out var item) || item.Advanced == null) return;
                var definition = item.Advanced;
                if (definition.Light != null)
                {
                    var light = definition.AttachItemLight ? AttachNativeItemLight(__instance) :
                        FlashlightLightOptions.FindLight(__instance.gameObject);
                    if (light) ConfigureLight(light, definition.Light);
                }
                if (__instance.TryGetComponent<GunScript>(out var gun)) ConfigureGun(gun, definition);
                if (__instance.TryGetComponent<AmmoScript>(out var ammo))
                {
                    ammo.ammoType = definition.Caliber ?? ammo.ammoType;
                    ammo.maxRounds = definition.AmmoCapacity ?? ammo.maxRounds;
                    if (ammo.itemType == AmmoScript.AmmoItemType.Magazine)
                        ammo.rounds = Mathf.Clamp(definition.StartingRounds ?? ammo.rounds, 0, ammo.maxRounds);
                }
            }
        }

        private static Light2D AttachNativeItemLight(Item item)
        {
            var light = FlashlightLightOptions.FindItemLight(item.gameObject);
            if (!light)
            {
                var node = new GameObject("SLA item light");
                node.transform.SetParent(item.transform, false);
                light = node.AddComponent<Light2D>();
                light.lightType = Light2D.LightType.Point;
                light.intensity = FlashlightLightOptions.DefaultItemIntensity;
                light.pointLightOuterRadius = FlashlightLightOptions.DefaultItemRadius;
                light.pointLightInnerRadius = 0f;
                light.pointLightOuterAngle = light.pointLightInnerAngle = FlashlightLightOptions.FullAngle;
                light.falloffIntensity = .5f;
                ItemVisuals.LightLayers?.SetValue(light, SortingLayer.layers.Select(layer => layer.id).ToArray());
            }
            if (!item.TryGetComponent<LightItem>(out var native)) native = item.gameObject.AddComponent<LightItem>();
            native.light = light;
            return light;
        }

        private static void ConfigureLight(Light2D light, FlashlightLightOptions settings)
        {
            light.intensity = settings.Intensity ?? light.intensity;
            light.color = settings.Color ?? light.color;
            light.pointLightInnerRadius = settings.InnerRadius ?? light.pointLightInnerRadius;
            light.pointLightOuterRadius = settings.OuterRadius ?? light.pointLightOuterRadius;
            light.pointLightInnerAngle = settings.InnerAngle ?? light.pointLightInnerAngle;
            light.pointLightOuterAngle = settings.OuterAngle ?? light.pointLightOuterAngle;
            light.falloffIntensity = settings.Falloff ?? light.falloffIntensity;
            if (settings.Offset is Vector2 offset) SetPosition(light.transform, offset);
            if (settings.Rotation is float rotation)
            {
                Vector3 angles = light.transform.localEulerAngles;
                light.transform.localEulerAngles = new Vector3(angles.x, angles.y, rotation);
            }
            RefreshLight?.Invoke(light, null);
        }

        private static void ConfigureGun(GunScript gun, AdvancedItemSettings definition)
        {
            gun.ammoType = definition.Caliber ?? gun.ammoType;
            var settings = definition.Gun;
            if (settings == null) return;
            gun.firingMode = settings.FiringMode ?? gun.firingMode;
            gun.feedType = settings.FeedType ?? gun.feedType;
            gun.magCapacity = settings.MagazineCapacity ?? gun.magCapacity;
            gun.roundsInMag = Mathf.Min(gun.roundsInMag, gun.magCapacity);
            gun.shotsPerFire = settings.ProjectilesPerShot ?? gun.shotsPerFire;
            gun.structureDamage = settings.StructureDamage ?? gun.structureDamage;
            gun.animalDamage = settings.AnimalDamage ?? gun.animalDamage;
            gun.knockBack = settings.Recoil ?? gun.knockBack;
            gun.loudness = settings.Loudness ?? gun.loudness;
            gun.desiredGasTime = settings.CycleTime ?? gun.desiredGasTime;
            gun.verticalSpread = settings.Spread ?? gun.verticalSpread;
            gun.conditionLossPerShot = settings.ConditionPerShot.HasValue ? 100f * settings.ConditionPerShot.Value : gun.conditionLossPerShot;
            if (settings.FireSound) gun.fireSound = settings.FireSound;
            if (settings.RackSound) gun.customRack = settings.RackSound;
            if (settings.UnrackSound) gun.customUnrack = settings.UnrackSound;
            if (settings.ReadyWithMagazine) gun.normalSprite = settings.ReadyWithMagazine;
            if (settings.RackedWithMagazine) gun.rackedSprite = settings.RackedWithMagazine;
            if (settings.ReadyWithoutMagazine) gun.normalSpriteNoMag = settings.ReadyWithoutMagazine;
            if (settings.RackedWithoutMagazine) gun.rackedSpriteNoMag = settings.RackedWithoutMagazine;
            if (settings.BarrelPosition.HasValue && gun.barrel) SetPosition(gun.barrel, settings.BarrelPosition.Value);
            if (settings.MuzzlePosition.HasValue && gun.muzzleParticle) SetPosition(gun.muzzleParticle.transform, settings.MuzzlePosition.Value);
        }

        private static void SetPosition(Transform transform, Vector2 position) =>
            transform.localPosition = new Vector3(position.x, position.y, transform.localPosition.z);

        [HarmonyPatch(typeof(GunScript), "Update")]
        internal static class AdvancedGunTriggerPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var fire = AccessTools.DeclaredMethod(typeof(GunScript), nameof(GunScript.Fire));
                var code = instructions.ToList();
                var call = code.Single(instruction => instruction.Calls(fire));
                call.opcode = OpCodes.Call;
                call.operand = AccessTools.DeclaredMethod(typeof(AdvancedGunTriggerPatch), nameof(FireTriggerShot));
                return code;
            }

            private static void FireTriggerShot(GunScript gun, bool special)
            {
                var item = gun.GetComponent<Item>();
                var options = item && CustomItemRegistry.TryGet(item.id, out var custom) ? custom.Advanced?.Gun : null;
                var owner = gun.GetComponentInParent<Body>();
                var local = PlayerCamera.main?.body;
                // Together can enter Update again to replay the accepted shot on another peer.
                if (options?.HasShotCallbacks != true ||
                    (TogetherSession.IsRunning && (!owner || owner != local)))
                {
                    gun.Fire(special);
                    return;
                }

                var body = owner ? owner : local;
                var context = new ItemAttackContext(body, item);
                try
                {
                    if (options.BeforeShot?.Invoke(gun, body) == false ||
                        options.BeforeShotWithState?.Invoke(gun, context) == false) return;
                }
                catch (Exception ex) { ScavLibPlugin.Log.LogError($"[AdvancedItem] BeforeShot failed for '{item.id}': {ex}"); return; }
                gun.Fire(special);
                try
                {
                    options.AfterShot?.Invoke(gun, body);
                    options.AfterShotWithState?.Invoke(gun, context);
                }
                catch (Exception ex) { ScavLibPlugin.Log.LogError($"[AdvancedItem] AfterShot failed for '{item.id}': {ex}"); }
            }
        }

        internal static void PrepareWearable(GameObject instance, AdvancedItemSettings settings)
        {
            if (settings == null || (settings.WornParts.Count == 0 && !settings.WornOffset.HasValue)) return;
            var wearable = instance.GetComponent<Wearable>() ?? instance.AddComponent<Wearable>();
            var parts = new Dictionary<string, Sprite>(StringComparer.Ordinal);
            int length = Math.Min(wearable.secondaryLimbs?.Length ?? 0, wearable.secondaryLimbSprites?.Length ?? 0);
            for (int i = 0; i < length; i++)
                if (!string.IsNullOrEmpty(wearable.secondaryLimbs[i]) && wearable.secondaryLimbSprites[i])
                    parts[wearable.secondaryLimbs[i]] = wearable.secondaryLimbSprites[i];
            foreach (var part in settings.WornParts) parts[part.Key.ToName()] = part.Value.Sprite;
            wearable.secondaryLimbs = parts.Keys.ToArray();
            wearable.secondaryLimbSprites = parts.Values.ToArray();
            wearable.secondaryObjects = new GameObject[parts.Count];
        }

        [HarmonyPatch(typeof(Wearable), nameof(Wearable.CreateSprites))]
        internal static class AdvancedWearablePositionPatch
        {
            [HarmonyPriority(Priority.First)]
            private static void Prefix(Wearable __instance)
            {
                if (!CclContentBackend.Selected || __instance.secondaryObjects == null) return;
                var item = __instance.GetComponent<Item>();
                if (!item || !CustomItemRegistry.TryGet(item.id, out var custom)) return;
                // Clear existing pieces before CCL can replace the secondary-object array.
                if (custom.Advanced?.WornOffset.HasValue == true || custom.Advanced?.WornParts.Count > 0) __instance.ClearSprites();
            }

            [HarmonyPriority(Priority.Last)]
            private static void Postfix(Wearable __instance)
            {
                var item = __instance.GetComponent<Item>();
                if (!item || !CustomItemRegistry.TryGetRuntime(item.id, out var custom) || custom.Advanced == null) return;
                var settings = custom.Advanced;
                if (settings.WornOffset.HasValue) SetPosition(item.transform, settings.WornOffset.Value);
                foreach (var part in settings.WornParts)
                {
                    int index = Array.IndexOf(__instance.secondaryLimbs, part.Key.ToName());
                    if (index >= 0 && __instance.secondaryObjects[index]) SetPosition(__instance.secondaryObjects[index].transform, part.Value.Offset);
                }
            }
        }
    }
}
