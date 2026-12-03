using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using ScavLib.item;
using ScavLib.item.patches;
using UnityEngine;

namespace ScavLib.network
{
    internal sealed partial class RoomDefinition
    {
        private JObject CaptureItemProfile(CustomItem item)
        {
            var info = item.Info;
            var profile = new JObject
            {
                ["slotRotation"] = info.slotRotation, ["autoAttack"] = info.autoAttack,
                ["usableWithLmb"] = info.usableWithLMB, ["ignoreDepression"] = info.ignoreDepression,
                ["recognition"] = info.rec?.min, ["wearDurabilityLoss"] = info.wearableHitDurabilityLossMultiplier,
                ["wearVisualOffset"] = info.wearableVisualOffset, ["jumpHeightChange"] = info.jumpHeightMultChange
            };
            if (info is LiquidItemInfo liquid)
                profile["liquid"] = new JObject
                {
                    ["capacity"] = liquid.capacity, ["autoFill"] = liquid.autoFill,
                    ["contents"] = liquid.defaultContents == null ? null : new JArray(liquid.defaultContents.Select(stack =>
                        new JObject { ["id"] = stack.liquidId, ["amount"] = stack.amount })),
                    ["mask"] = RoomContent.GetPublishedImageKey(Owner, item.LiquidFillSprite)
                };
            if (info is BatteryInfo battery) profile["batteryCharge"] = battery.maxCharge;
            if (item.ContainerSettings is ItemContainerSettings container)
                profile["container"] = new JObject
                {
                    ["capacity"] = container.Capacity, ["maxWeightPerItem"] = container.MaxWeightPerItem,
                    ["encumbrance"] = container.EncumbranceMultiplier, ["itemsVisible"] = container.ItemsVisible,
                    ["tags"] = container.TagRestriction == null ? null : new JArray(container.TagRestriction)
                };
            if (item.Advanced is AdvancedItemSettings advanced) profile["advanced"] = CaptureAdvanced(advanced);
            return profile;
        }

        private (ItemContainerSettings Container, AdvancedItemSettings Advanced, Sprite Mask) ReadItemProfile(
            RoomFields fields, string template, GameObject prefab, ItemInfo info, Func<string, Sprite> image)
        {
            info.slotRotation = fields.Number("slotRotation");
            info.autoAttack = fields.Flag("autoAttack");
            info.usableWithLMB = fields.Flag("usableWithLmb");
            info.ignoreDepression = fields.Flag("ignoreDepression");
            if (fields.Has("recognition")) info.rec = new Recognition(fields.Integer("recognition", int.MinValue, int.MaxValue));
            info.wearableHitDurabilityLossMultiplier = fields.Number("wearDurabilityLoss");
            info.wearableVisualOffset = fields.Integer("wearVisualOffset", int.MinValue, int.MaxValue);
            info.jumpHeightMultChange = fields.Number("jumpHeightChange");

            Sprite mask = null;
            if (fields.Has("liquid"))
            {
                if (!(info is LiquidItemInfo liquid) || prefab.GetComponent<WaterContainerItem>() == null)
                    throw RoomFields.Invalid("profile.liquid");
                var properties = new RoomFields(fields.Object("liquid"));
                liquid.capacity = properties.Number("capacity", float.Epsilon);
                liquid.autoFill = properties.Flag("autoFill");
                liquid.defaultContents = properties.Has("contents") ? properties.Array("contents", 32).Select(ReadLiquidStack).ToList() : null;
                if (liquid.defaultContents?.Sum(stack => (double)stack.amount) > liquid.capacity)
                    throw RoomFields.Invalid("profile.liquid.contents");
                mask = ReadItemImage(properties, "mask", image);
            }
            if (fields.Has("batteryCharge"))
            {
                if (!(info is BatteryInfo battery)) throw RoomFields.Invalid("profile.batteryCharge");
                battery.maxCharge = fields.Number("batteryCharge", float.Epsilon);
            }

            ItemContainerSettings container = null;
            if (fields.Has("container"))
            {
                if (prefab.GetComponent<Container>() == null) throw RoomFields.Invalid("profile.container");
                var properties = new RoomFields(fields.Object("container"));
                container = new ItemContainerSettings
                {
                    Capacity = ReadOptionalNumber(properties, "capacity"),
                    MaxWeightPerItem = ReadOptionalNumber(properties, "maxWeightPerItem"),
                    EncumbranceMultiplier = ReadOptionalNumber(properties, "encumbrance"),
                    ItemsVisible = properties.Has("itemsVisible") ? (bool?)properties.Flag("itemsVisible") : null,
                    TagRestriction = properties.Has("tags") ? properties.Array("tags", 32)
                        .Select(tag => ReadItemString(tag, "container.tags")).ToArray() : null
                };
            }

            AdvancedItemSettings advanced = null;
            if (fields.Has("advanced"))
            {
                advanced = ReadAdvanced(new RoomFields(fields.Object("advanced")), image);
                var issue = advanced.Validate(template, prefab, info, info.wearable).FirstOrDefault();
                if (issue.Message != null)
                    throw new System.IO.InvalidDataException($"Invalid room item profile '{issue.Path}'. {issue.Message}");
                if (AdvancedItemPatches.UnavailableField(advanced) is string unavailable)
                    throw new InvalidOperationException($"The game patch for room item profile '{unavailable}' did not load.");
                advanced.ConfigureActions(info);
            }
            return (container, advanced, mask);
        }

        private static LiquidStack ReadLiquidStack(JToken token)
        {
            var fields = new RoomFields(token);
            string id = fields.Id("id");
            if (!Liquids.Registry.ContainsKey(id)) throw RoomFields.Invalid("profile.liquid.contents.id");
            return new LiquidStack(id, fields.Number("amount", 0f));
        }

        private JObject CaptureAdvanced(AdvancedItemSettings settings)
        {
            var parts = new JArray();
            foreach (var part in settings.WornParts.OrderBy(entry => entry.Key))
                if (RoomContent.GetPublishedImageKey(Owner, part.Value.Sprite) is string sprite)
                    parts.Add(new JObject { ["limb"] = (int)part.Key, ["image"] = sprite, ["offset"] = WriteItemVector(part.Value.Offset) });
            var syringe = settings.Syringe;
            return new JObject
            {
                ["caliber"] = (int?)settings.Caliber, ["ammoCapacity"] = settings.AmmoCapacity,
                ["startingRounds"] = settings.StartingRounds, ["wornOffset"] = WriteItemVector(settings.WornOffset),
                ["wornParts"] = parts, ["gun"] = settings.Gun == null ? null : CaptureGun(settings.Gun),
                ["light"] = settings.Light == null ? null : CaptureLight(settings.Light),
                ["itemLight"] = settings.AttachItemLight ? (JToken)new JValue(true) : null,
                ["battery"] = settings.Battery == null ? null : new JObject
                {
                    ["preset"] = (int?)settings.Battery.Preset, ["spawn"] = settings.Battery.SpawnWithBattery,
                    ["charge"] = settings.Battery.InitialCharge
                },
                ["bandage"] = settings.Bandage == null ? null : CaptureBandage(settings.Bandage),
                ["syringe"] = syringe.HasValue ? new JObject
                {
                    ["dose"] = syringe.Value.Dose,
                    ["color"] = syringe.Value.Color is Color color ? RoomFields.WriteColor(color) : null
                } : null,
                ["tool"] = settings.Tool == null ? null : CaptureTool(settings.Tool)
            };
        }

        private AdvancedItemSettings ReadAdvanced(RoomFields fields, Func<string, Sprite> image)
        {
            var settings = new AdvancedItemSettings
            {
                Caliber = ReadOptionalEnum<GunScript.AmmoType>(fields, "caliber"),
                AmmoCapacity = ReadOptionalInt(fields, "ammoCapacity", 1, byte.MaxValue),
                StartingRounds = ReadOptionalInt(fields, "startingRounds", 0, byte.MaxValue),
                WornOffset = ReadOptionalVector(fields, "wornOffset"),
                Gun = fields.Has("gun") ? ReadGun(new RoomFields(fields.Object("gun")), image) : null,
                Light = fields.Has("light") ? ReadLight(new RoomFields(fields.Object("light"))) : null,
                AttachItemLight = fields.Has("itemLight") && fields.Flag("itemLight"),
                Bandage = fields.Has("bandage") ? ReadBandage(new RoomFields(fields.Object("bandage")), image) : null,
                Tool = fields.Has("tool") ? ReadTool(new RoomFields(fields.Object("tool"))) : null
            };
            if (fields.Has("battery"))
            {
                var battery = new RoomFields(fields.Object("battery"));
                settings.Battery = new DeviceBatteryOptions
                {
                    Preset = ReadOptionalEnum<BatteryItem.BatteryPreset>(battery, "preset"),
                    SpawnWithBattery = battery.Has("spawn") ? (bool?)battery.Flag("spawn") : null,
                    InitialCharge = ReadOptionalNumber(battery, "charge")
                };
            }
            if (fields.Has("syringe"))
            {
                var syringe = new RoomFields(fields.Object("syringe"));
                settings.Syringe = (syringe.Number("dose", float.Epsilon), syringe.Has("color") ? (Color?)syringe.Color("color") : null);
            }
            foreach (var entry in fields.Array("wornParts", 15))
            {
                var part = new RoomFields(entry);
                var limb = ReadItemEnum<VanillaLimb>(part, "limb");
                var sprite = ReadItemImage(part, "image", image);
                if (sprite == null || settings.WornParts.ContainsKey(limb)) throw RoomFields.Invalid("advanced.wornParts");
                settings.WornParts.Add(limb, (sprite, ReadItemVector(part, "offset")));
            }
            return settings;
        }

        private JObject CaptureGun(GunItemOptions gun) => new JObject
        {
            ["firingMode"] = (int?)gun.FiringMode, ["feedType"] = (int?)gun.FeedType,
            ["magazineCapacity"] = gun.MagazineCapacity, ["projectiles"] = gun.ProjectilesPerShot,
            ["structureDamage"] = gun.StructureDamage, ["animalDamage"] = gun.AnimalDamage,
            ["recoil"] = gun.Recoil, ["loudness"] = gun.Loudness, ["cycleTime"] = gun.CycleTime,
            ["spread"] = gun.Spread, ["conditionPerShot"] = gun.ConditionPerShot,
            ["barrel"] = WriteItemVector(gun.BarrelPosition), ["muzzle"] = WriteItemVector(gun.MuzzlePosition),
            ["readyWithMagazine"] = RoomContent.GetPublishedImageKey(Owner, gun.ReadyWithMagazine),
            ["rackedWithMagazine"] = RoomContent.GetPublishedImageKey(Owner, gun.RackedWithMagazine),
            ["readyWithoutMagazine"] = RoomContent.GetPublishedImageKey(Owner, gun.ReadyWithoutMagazine),
            ["rackedWithoutMagazine"] = RoomContent.GetPublishedImageKey(Owner, gun.RackedWithoutMagazine)
        };

        private static JObject CaptureLight(FlashlightLightOptions light) => new JObject
        {
            ["intensity"] = light.Intensity, ["color"] = light.Color is Color color ? RoomFields.WriteColor(color) : null,
            ["innerRadius"] = light.InnerRadius, ["outerRadius"] = light.OuterRadius,
            ["innerAngle"] = light.InnerAngle, ["outerAngle"] = light.OuterAngle,
            ["falloff"] = light.Falloff, ["offset"] = WriteItemVector(light.Offset), ["rotation"] = light.Rotation
        };

        private static FlashlightLightOptions ReadLight(RoomFields fields) => new FlashlightLightOptions
        {
            Intensity = ReadOptionalNumber(fields, "intensity", float.MaxValue),
            Color = fields.Has("color") ? (Color?)fields.Color("color") : null,
            InnerRadius = ReadOptionalNumber(fields, "innerRadius", float.MaxValue),
            OuterRadius = ReadOptionalNumber(fields, "outerRadius", float.MaxValue),
            InnerAngle = ReadOptionalNumber(fields, "innerAngle", 360f), OuterAngle = ReadOptionalNumber(fields, "outerAngle", 360f),
            Falloff = ReadOptionalNumber(fields, "falloff", 1f), Offset = ReadOptionalVector(fields, "offset"),
            Rotation = fields.Has("rotation") ? (float?)fields.Number("rotation", -float.MaxValue, float.MaxValue) : null
        };

        private GunItemOptions ReadGun(RoomFields fields, Func<string, Sprite> image) => new GunItemOptions
        {
            FiringMode = ReadOptionalEnum<GunScript.FiringMode>(fields, "firingMode"),
            FeedType = ReadOptionalEnum<GunScript.FeedType>(fields, "feedType"),
            MagazineCapacity = ReadOptionalInt(fields, "magazineCapacity", 1, byte.MaxValue),
            ProjectilesPerShot = ReadOptionalInt(fields, "projectiles", 1, byte.MaxValue),
            StructureDamage = ReadOptionalNumber(fields, "structureDamage"), AnimalDamage = ReadOptionalNumber(fields, "animalDamage"),
            Recoil = ReadOptionalNumber(fields, "recoil"), Loudness = ReadOptionalNumber(fields, "loudness"),
            CycleTime = ReadOptionalNumber(fields, "cycleTime"), Spread = ReadOptionalNumber(fields, "spread"),
            ConditionPerShot = ReadOptionalNumber(fields, "conditionPerShot", 1f),
            BarrelPosition = ReadOptionalVector(fields, "barrel"), MuzzlePosition = ReadOptionalVector(fields, "muzzle"),
            ReadyWithMagazine = ReadItemImage(fields, "readyWithMagazine", image),
            RackedWithMagazine = ReadItemImage(fields, "rackedWithMagazine", image),
            ReadyWithoutMagazine = ReadItemImage(fields, "readyWithoutMagazine", image),
            RackedWithoutMagazine = ReadItemImage(fields, "rackedWithoutMagazine", image)
        };

        private JObject CaptureBandage(BandageItemOptions bandage) => new JObject
        {
            ["conditionPerWrap"] = bandage.ConditionPerWrap, ["skinHealing"] = bandage.SkinHealing,
            ["bleedSlowdown"] = bandage.BleedSlowdown, ["painRelief"] = bandage.PainRelief,
            ["boneTimerReduction"] = bandage.BoneTimerReduction, ["dislocationTimerReduction"] = bandage.DislocationTimerReduction,
            ["minigameColor"] = RoomFields.WriteColor(bandage.MinigameColor), ["showWrap"] = bandage.ShowWrap,
            ["wrapImage"] = RoomContent.GetPublishedImageKey(Owner, bandage.WrapSprite),
            ["wrapColor"] = RoomFields.WriteColor(bandage.WrapColor)
        };

        private BandageItemOptions ReadBandage(RoomFields fields, Func<string, Sprite> image) => new BandageItemOptions
        {
            ConditionPerWrap = fields.Number("conditionPerWrap", 0f, 1f), SkinHealing = fields.Number("skinHealing", 0f),
            BleedSlowdown = fields.Number("bleedSlowdown", 0f), PainRelief = fields.Number("painRelief", 0f),
            BoneTimerReduction = fields.Number("boneTimerReduction", 0f), DislocationTimerReduction = fields.Number("dislocationTimerReduction", 0f),
            MinigameColor = fields.Color("minigameColor"), ShowWrap = fields.Flag("showWrap"),
            WrapSprite = ReadItemImage(fields, "wrapImage", image), WrapColor = fields.Color("wrapColor")
        };

        private static JObject CaptureTool(ToolAttackOptions tool) => new JObject
        {
            ["damage"] = tool.Damage, ["structureDamage"] = tool.StructureDamage, ["reach"] = tool.Reach,
            ["recoil"] = tool.Recoil, ["cooldown"] = tool.Cooldown, ["cooldownMultiplier"] = tool.CooldownMultiplier,
            ["stamina"] = tool.Stamina, ["volume"] = tool.Volume, ["rotation"] = tool.Rotation, ["piercing"] = tool.Piercing,
            ["physicalSwing"] = tool.PhysicalSwing, ["animate"] = tool.Animate, ["extraDamageToMetal"] = tool.ExtraDamageToMetal,
            ["sounds"] = new JArray(tool.Sounds), ["conditionPerHit"] = tool.ConditionPerHit
        };

        private static ToolAttackOptions ReadTool(RoomFields fields) => new ToolAttackOptions
        {
            Damage = fields.Number("damage", 0f), StructureDamage = fields.Number("structureDamage", 0f),
            Reach = fields.Number("reach", 0f), Recoil = fields.Number("recoil", 0f), Cooldown = fields.Number("cooldown", 0f),
            CooldownMultiplier = fields.Number("cooldownMultiplier", 0f), Stamina = fields.Number("stamina", 0f),
            Volume = fields.Number("volume", 0f), Rotation = fields.Number("rotation"), Piercing = fields.Flag("piercing"),
            PhysicalSwing = fields.Flag("physicalSwing"), Animate = fields.Flag("animate"), ExtraDamageToMetal = fields.Flag("extraDamageToMetal"),
            Sounds = fields.Array("sounds", 32).Select(sound => ReadItemString(sound, "tool.sounds")).ToArray(),
            ConditionPerHit = fields.Number("conditionPerHit", 0f)
        };

        private Sprite ReadItemImage(RoomFields fields, string key, Func<string, Sprite> image)
        {
            string id = fields.Id(key, optional: true);
            if (id == null) return null;
            var sprite = image(ModData.Address(Owner, id));
            return sprite ? sprite : throw RoomFields.Invalid(key);
        }

        private static string ReadItemString(JToken token, string key) =>
            token.Type == JTokenType.String && (string)token is string value && value.Length <= 100 && !string.IsNullOrWhiteSpace(value)
                ? value : throw RoomFields.Invalid(key);

        private static JArray WriteItemVector(Vector2? value) =>
            value is Vector2 vector ? new JArray(vector.x, vector.y) : null;

        private static Vector2 ReadItemVector(RoomFields fields, string key)
        {
            var values = fields.Array(key, 2);
            if (values.Count != 2) throw RoomFields.Invalid(key);
            return new Vector2(RoomFields.NumberValue(values[0], key, -100000f, 100000f),
                RoomFields.NumberValue(values[1], key, -100000f, 100000f));
        }

        private static Vector2? ReadOptionalVector(RoomFields fields, string key) =>
            fields.Has(key) ? (Vector2?)ReadItemVector(fields, key) : null;

        private static int? ReadOptionalInt(RoomFields fields, string key, int min, int max) =>
            fields.Has(key) ? (int?)fields.Integer(key, min, max) : null;

        private static float? ReadOptionalNumber(RoomFields fields, string key, float max = 100000f) =>
            fields.Has(key) ? (float?)fields.Number(key, 0f, max) : null;

        private static T ReadItemEnum<T>(RoomFields fields, string key) where T : struct, Enum
        {
            var value = (T)Enum.ToObject(typeof(T), fields.Integer(key, 0, 255));
            return Enum.IsDefined(typeof(T), value) ? value : throw RoomFields.Invalid(key);
        }

        private static T? ReadOptionalEnum<T>(RoomFields fields, string key) where T : struct, Enum =>
            fields.Has(key) ? (T?)ReadItemEnum<T>(fields, key) : null;
    }
}
