using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ScavLib.item
{
    internal sealed class AdvancedItemSettings
    {
        internal GunItemOptions Gun;
        internal FlashlightLightOptions Light;
        internal bool AttachItemLight;
        internal DeviceBatteryOptions Battery;
        internal GunScript.AmmoType? Caliber;
        internal int? AmmoCapacity;
        internal int? StartingRounds;
        internal Vector2? WornOffset;
        internal Dictionary<VanillaLimb, (Sprite Sprite, Vector2 Offset)> WornParts =
            new Dictionary<VanillaLimb, (Sprite, Vector2)>();
        internal BandageItemOptions Bandage;
        internal (float Dose, Color? Color)? Syringe;
        internal ToolAttackOptions Tool;

        internal AdvancedItemSettings Snapshot()
        {
            var copy = (AdvancedItemSettings)MemberwiseClone();
            copy.Gun = Gun?.Snapshot();
            copy.Light = Light?.Snapshot();
            copy.Battery = Battery?.Snapshot();
            copy.Bandage = Bandage?.Snapshot();
            copy.Tool = Tool?.Snapshot();
            copy.WornParts = new Dictionary<VanillaLimb, (Sprite, Vector2)>(WornParts);
            return copy;
        }

        internal IEnumerable<(string Path, string Message)> Validate(string template, GameObject prefab, ItemInfo info, bool wearable)
        {
            if (Light != null)
                foreach (var issue in Light.Validate(template, prefab, AttachItemLight)) yield return issue;
            if (Battery != null)
            {
                if (!prefab.GetComponent<BatteryItem>()) yield return ("battery", "Choose a template with a native battery holder.");
                if (Battery.Preset.HasValue && !Enum.IsDefined(typeof(BatteryItem.BatteryPreset), Battery.Preset.Value))
                    yield return ("battery.preset", "Choose a native battery preset.");
                if (Battery.InitialCharge is float charge && !(charge >= 0f && charge <= 1f))
                    yield return ("battery.initialCharge", "Set a charge fraction between zero and one.");
            }
            var gun = prefab.GetComponent<GunScript>();
            var ammo = prefab.GetComponent<AmmoScript>();
            if (Gun != null && gun == null) yield return ("gun", "Choose a template with a native firearm component.");
            if (Caliber.HasValue && (gun == null && ammo == null || !Enum.IsDefined(typeof(GunScript.AmmoType), Caliber.Value)))
                yield return ("ammo.type", "Choose a supported native caliber and a firearm or ammunition template.");
            if (AmmoCapacity.HasValue || StartingRounds.HasValue)
            {
                if (ammo == null || ammo.itemType != AmmoScript.AmmoItemType.Magazine)
                    yield return ("ammo", "Set capacity and starting rounds on a magazine template.");
                else if ((AmmoCapacity ?? ammo.maxRounds) <= 0 || (AmmoCapacity ?? ammo.maxRounds) > byte.MaxValue)
                    yield return ("ammo.capacity", "Magazine capacity must be between 1 and 255 rounds for Together.");
                else if (StartingRounds < 0 || StartingRounds > (AmmoCapacity ?? ammo.maxRounds))
                    yield return ("ammo.startingRounds", "Starting rounds must fit within the magazine capacity.");
            }
            if (Gun != null)
            {
                if (Gun.MagazineCapacity <= 0 || Gun.MagazineCapacity > byte.MaxValue)
                    yield return ("gun.magazineCapacity", "Magazine capacity must be between 1 and 255 rounds for Together.");
                if (Gun.ProjectilesPerShot <= 0) yield return ("gun.projectilesPerShot", "A shot must have at least one projectile.");
                if (Gun.FiringMode.HasValue && !Enum.IsDefined(typeof(GunScript.FiringMode), Gun.FiringMode.Value))
                    yield return ("gun.firingMode", "Choose a native firing mode.");
                if (Gun.FeedType.HasValue && !Enum.IsDefined(typeof(GunScript.FeedType), Gun.FeedType.Value))
                    yield return ("gun.feedType", "Choose a native feed type.");
                foreach (var field in new[] { ("structureDamage", Gun.StructureDamage), ("animalDamage", Gun.AnimalDamage),
                    ("recoil", Gun.Recoil), ("loudness", Gun.Loudness), ("cycleTime", Gun.CycleTime), ("spread", Gun.Spread),
                    ("conditionPerShot", Gun.ConditionPerShot) })
                    if (field.Item2 is float value && (!Nonnegative(value) || (field.Item1 == "conditionPerShot" && value > 1f)))
                        yield return ($"gun.{field.Item1}", "Provide a finite, nonnegative value within the field's range.");
                if (Gun.BarrelPosition is Vector2 barrel && !Finite(barrel)) yield return ("gun.barrelPosition", "Provide a finite position.");
                if (Gun.MuzzlePosition is Vector2 muzzle && !Finite(muzzle)) yield return ("gun.muzzlePosition", "Provide a finite position.");
            }
            if (gun != null && (Gun?.FeedType ?? gun.feedType) == GunScript.FeedType.Mag &&
                (Caliber ?? gun.ammoType) == GunScript.AmmoType.Shotgun)
                yield return ("gun.feedType", "The native shotgun caliber has no detachable magazine. Select direct feed.");
            if ((WornParts.Count > 0 || WornOffset.HasValue) && !wearable)
                yield return ("wearable", "Select a wear slot and limb for this item.");
            if (WornOffset is Vector2 worn && !Finite(worn)) yield return ("wearable.offset", "Provide a finite position.");
            foreach (var part in WornParts)
            {
                string path = $"wearable.parts[{part.Key}]";
                if (!Enum.IsDefined(typeof(VanillaLimb), part.Key)) yield return ($"{path}.limb", "Choose a native limb.");
                if (part.Value.Sprite == null) yield return ($"{path}.sprite", "Provide a surviving sprite for this limb.");
                if (!Finite(part.Value.Offset)) yield return ($"{path}.offset", "Provide a finite position.");
            }
            if (Syringe.HasValue)
            {
                if (!(info is LiquidItemInfo) || prefab.GetComponent<WaterContainerItem>() == null)
                    yield return ("syringe", "Choose a liquid container template for the injection minigame.");
                if (!Nonnegative(Syringe.Value.Dose) || Syringe.Value.Dose == 0f)
                    yield return ("syringe.dose", "Provide a positive finite dose in milliliters.");
            }
            if (Bandage != null)
            {
                if (Syringe.HasValue) yield return ("bandage", "Use one medical minigame per item.");
                if (!Nonnegative(Bandage.ConditionPerWrap) || Bandage.ConditionPerWrap > 1f)
                    yield return ("bandage.conditionPerWrap", "Specify a finite condition cost between zero and one.");
                foreach (var field in new[] { ("skinHealing", Bandage.SkinHealing), ("muscleHealing", Bandage.MuscleHealing),
                    ("bleedSlowdown", Bandage.BleedSlowdown),
                    ("painRelief", Bandage.PainRelief), ("boneTimerReduction", Bandage.BoneTimerReduction),
                    ("dislocationTimerReduction", Bandage.DislocationTimerReduction) })
                    if (!Nonnegative(field.Item2)) yield return ($"bandage.{field.Item1}", "Provide a finite, nonnegative effect.");
                if (Bandage.MuscleHealing > 0f && !(Bandage.MuscleHealingSeconds > 0f && !float.IsInfinity(Bandage.MuscleHealingSeconds)))
                    yield return ("bandage.muscleHealingSeconds", "Provide a finite positive recovery time.");
            }
            if (Tool != null)
            {
                if (gun != null) yield return ("tool", "Choose a non-firearm template for a tool swing.");
                foreach (var field in new[] { ("damage", Tool.Damage), ("structureDamage", Tool.StructureDamage),
                    ("reach", Tool.Reach), ("recoil", Tool.Recoil), ("cooldown", Tool.Cooldown),
                    ("cooldownMultiplier", Tool.CooldownMultiplier), ("stamina", Tool.Stamina), ("volume", Tool.Volume),
                    ("conditionPerHit", Tool.ConditionPerHit) })
                    if (!Nonnegative(field.Item2)) yield return ($"tool.{field.Item1}", "Provide a finite, nonnegative value.");
                if (Tool.Sounds == null || Tool.Sounds.Length == 0 || Tool.Sounds.Any(string.IsNullOrWhiteSpace))
                    yield return ("tool.sounds", "Provide at least one native swing sound ID.");
                if (float.IsNaN(Tool.Rotation) || float.IsInfinity(Tool.Rotation))
                    yield return ("tool.rotation", "Provide a finite rotation.");
            }
        }

        private static bool Finite(Vector2 value) => !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
            !float.IsNaN(value.y) && !float.IsInfinity(value.y);

        private static bool Nonnegative(float value) => value >= 0f && !float.IsInfinity(value);

        internal void ConfigureActions(ItemInfo info)
        {
            if (Bandage != null || Syringe.HasValue)
            {
                info.usableOnLimb = true;
                info.useLimbAction = Bandage != null ? (ItemInfo.UseLimb)StartBandage : StartSyringe;
            }
            if (Tool != null)
            {
                info.autoAttack = true;
                info.usable = true;
                info.usableWithLMB = true;
                info.useAction = SwingTool;
            }
        }

        private void StartBandage(Limb limb, Item item)
        {
            if (!limb || !item) return;
            var options = Bandage;
            var minigame = new BandageMinigame(fraction =>
            {
                if (!limb || !item || item.condition <= 0f || fraction <= 0f) return;
                if (options.ConditionPerWrap > 0f) fraction = Mathf.Min(fraction, item.condition / options.ConditionPerWrap);
                item.condition = Mathf.Max(0f, item.condition - fraction * options.ConditionPerWrap);
                limb.skinHealAmount += fraction * options.SkinHealing;
                BandageRecovery.Add(limb, fraction * options.MuscleHealing, options.MuscleHealingSeconds);
                limb.bandageSlowAmount += fraction * options.BleedSlowdown;
                limb.pain -= fraction * options.PainRelief;
                limb.boneHealTimer -= fraction * options.BoneTimerReduction;
                limb.dislocationTimer -= fraction * options.DislocationTimerReduction;
            }, options.MinigameColor, limb);
            MinigameBase.main.StartMinigame(minigame, item);
            if (options.ShowWrap && ReferenceEquals(MinigameBase.main.currentMinigame, minigame))
            {
                var sprite = options.WrapSprite ? options.WrapSprite : Resources.Load<Sprite>("Special/bandageWrap");
                if (sprite) limb.CreateTemporarySprite(sprite, clr: options.WrapColor, scaleLimb: true);
            }
        }

        private void StartSyringe(Limb limb, Item item)
        {
            if (!limb || !item || !item.TryGetComponent<WaterContainerItem>(out var container)) return;
            var (dose, color) = Syringe.Value;
            var minigame = new SyringeMinigame(fraction => container.Inject(limb, dose * fraction), limb, color ?? container.AverageColor());
            MinigameBase.main.StartMinigame(minigame, item);
        }

        private void SwingTool(Body body, Item item)
        {
            if (!body || !item) return;
            var settings = Tool;
            var attack = new AttackInfo
            {
                distance = settings.Reach, cooldown = settings.Cooldown, attackCooldownMult = settings.CooldownMultiplier,
                damage = settings.Damage, structuralDamage = settings.StructureDamage, knockBack = settings.Recoil,
                staminaUse = settings.Stamina, attackAnim = settings.Effect, swingSounds = (string[])settings.Sounds.Clone(),
                volume = settings.Volume, rotateAmount = settings.Rotation, piercing = settings.Piercing,
                physicalSwing = settings.PhysicalSwing, doAttackAnim = settings.Animate, metalMoreDamage = settings.ExtraDamageToMetal
            };
            var context = new ItemAttackContext(body, item);
            try
            {
                if (settings.BeforeAttack?.Invoke(body, item, attack) == false ||
                    settings.BeforeAttackWithState?.Invoke(context, attack) == false) return;
            }
            catch (Exception ex) { ScavLibPlugin.Log.LogError($"[AdvancedItem] BeforeAttack failed for '{item.id}': {ex}"); return; }
            bool hit = body.Attack(attack, body.handSlot);
            if (hit) item.condition -= settings.ConditionPerHit;
            try
            {
                settings.AfterAttack?.Invoke(body, item, attack, hit);
                settings.AfterAttackWithState?.Invoke(context, attack, hit);
            }
            catch (Exception ex) { ScavLibPlugin.Log.LogError($"[AdvancedItem] AfterAttack failed for '{item.id}': {ex}"); }
        }
    }
}
