using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScavLib.compat.ccl;
using ScavLib.item;
using ScavLib.liquid;
using ScavLib.recipe;
using UnityEngine;

namespace ScavLib.network
{
    internal sealed partial class RoomDefinition
    {
        private static readonly FieldInfo Untradeable = AccessTools.Field(typeof(ItemInfo), "untradeable");
        private static readonly FieldInfo NoMaxCondition = AccessTools.Field(typeof(RecipeItem), "noMaxCondition");

        private JObject CaptureItem()
        {
            if (!CustomItemRegistry.TryGet(Id, out var item) || !SameOwner(item.Owner)) return null;
            var info = item.Info;
            return new JObject
            {
                ["template"] = item.TemplateId, ["name"] = info.fullName ?? Id, ["description"] = info.description ?? "",
                ["category"] = info.category, ["weight"] = info.weight, ["value"] = info.value,
                ["combineable"] = info.combineable, ["rotSpeed"] = info.rotSpeed, ["decayInfo"] = info.decayInfo,
                ["decayMinutes"] = info.decayMinutes, ["destroyAtZero"] = info.destroyAtZeroCondition,
                ["scaleWeight"] = info.scaleWeightWithCondition, ["onlyHands"] = info.onlyHoldInHands,
                ["untradeable"] = Untradeable?.GetValue(info) is true, ["wearable"] = info.wearable, ["holdWearable"] = info.wearableCanBeHeld,
                ["wearLimb"] = info.desiredWearLimb, ["wearSlot"] = info.wearSlotId, ["armor"] = info.wearableArmor,
                ["insulation"] = info.wearableIsolation, ["tags"] = info.tags ?? "", ["qualities"] = WriteQualities(info.qualities),
                ["profile"] = CaptureItemProfile(item), ["art"] = CaptureItemArt(item.Art),
                ["useEffects"] = item.UseEffects == null ? null : new JArray(item.UseEffects.Select(effect => effect.Encode())),
                ["limbEffects"] = item.LimbUseEffects == null ? null : new JArray(item.LimbUseEffects.Select(effect => effect.Encode())),
                ["useWithLmb"] = item.UseEffects == null ? null : new JValue(info.usableWithLMB)
            };
        }

        private Action InstallItem(RoomFields fields, Sprite sprite, Func<string, Sprite> image)
        {
            if (CustomItemRegistry.Contains(Id) || RoomContent.TryGetItem(Id, out _)) return null;
            if (Item.GlobalItems.TryGetValue(Id, out var existing) &&
                (!CclContentBackend.TryGetSharedItemSnapshot(Id, out var fallback, out var owner) ||
                    !ReferenceEquals(fallback, existing) || !SameOwner(owner))) return null;
            string template = fields.Id("template");
            if (!Item.GlobalItems.TryGetValue(template, out var stock) || CustomItemRegistry.Contains(template) ||
                !(PrefabTemplateCache.Resolve(template) is GameObject prefab) || prefab.GetComponent<Item>() == null)
                throw RoomFields.Invalid("template");
            var info = CustomItemBuilder.CloneItemInfo(stock);
            info.fullName = fields.Text("name", 200);
            info.description = fields.Text("description", 1000, empty: true);
            info.category = fields.Text("category", 100, optional: true, empty: true);
            info.weight = fields.Number("weight", 0f, 1000f);
            info.value = fields.Integer("value", 0, int.MaxValue);
            info.combineable = fields.Flag("combineable");
            info.rotSpeed = fields.Number("rotSpeed");
            info.decayInfo = (byte)fields.Integer("decayInfo", 0, byte.MaxValue);
            info.decayMinutes = fields.Number("decayMinutes");
            info.destroyAtZeroCondition = fields.Flag("destroyAtZero");
            info.scaleWeightWithCondition = fields.Flag("scaleWeight");
            info.onlyHoldInHands = fields.Flag("onlyHands");
            Untradeable?.SetValue(info, fields.Flag("untradeable"));
            info.wearable = fields.Flag("wearable");
            info.wearableCanBeHeld = fields.Flag("holdWearable");
            info.desiredWearLimb = fields.Text("wearLimb", 100, optional: true, empty: true);
            info.wearSlotId = fields.Text("wearSlot", 100, optional: true, empty: true);
            info.wearableArmor = fields.Number("armor");
            info.wearableIsolation = fields.Number("insulation");
            info.tags = fields.Text("tags", 500, empty: true);
            info.qualities = fields.Array("qualities", 32).Select(ReadQuality).ToList();
            var (container, advanced, mask) = fields.Has("profile") ?
                ReadItemProfile(new RoomFields(fields.Object("profile")), template, prefab, info, image) : default;
            var art = ReadItemArt(fields, image);
            if (mask == null) mask = art?.LiquidMask?.Frames[0].Sprite;
            var effects = ReadUseEffects(fields, "useEffects", limb: false);
            var treatment = ReadUseEffects(fields, "limbEffects", limb: true);
            if (effects != null) info.usableWithLMB = fields.Flag("useWithLmb");
            ItemUseEffect.Install(info, Owner, effects, treatment);
            info.SetTags();
            Action<GameObject> initializeContainer = container == null ? (Action<GameObject>)null :
                instance => container.Apply(instance.GetComponent<Container>());
            var item = new CustomItem(Id, Owner, info, sprite, template, mask, initializeContainer, null, null,
                container, advanced: advanced, itemArt: art, useEffects: effects, limbUseEffects: treatment);
            RoomContent.InstallSharedItem(item);
            return () => RoomContent.RemoveSharedItem(Id);
        }

        private static ItemUseEffect[] ReadUseEffects(RoomFields fields, string name, bool limb, bool liquid = false)
        {
            if (!fields.Has(name)) return null;
            string path = liquid ? "effects." + name : name;
            var effects = fields.Array(name, ItemUseEffect.MaxEffects);
            if (effects.Count == 0) throw RoomFields.Invalid(path);
            try { return ItemUseEffect.Validate(effects.Select(row => ItemUseEffect.Decode(row, path, limb, liquid)).ToArray(), limb, liquid); }
            catch (ArgumentException) { throw RoomFields.Invalid(path); }
        }

        private JObject CaptureLiquid()
        {
            if (!CustomLiquidRegistry.TryGetIdentity(Id, out var identity) || !SameOwner(identity.owner) ||
                !Liquids.Registry.TryGetValue(Id, out var liquid)) return null;
            return new JObject
            {
                ["name"] = LocaleManagerFallback(Id), ["description"] = Locale.GetOther(Id + "dsc") ?? "",
                ["color"] = RoomFields.WriteColor(liquid.color), ["value"] = liquid.valuePerLiter,
                ["healthUsable"] = liquid.healthUsable, ["injectable"] = liquid.injectable,
                ["sickness"] = liquid.injectionSickness, ["danger"] = identity.danger, ["qualities"] = WriteQualities(liquid.qualities),
                ["effects"] = identity.effects?.Encode()
            };
        }

        private string LocaleManagerFallback(string id) =>
            (string)i18n.LocaleManager.CaptureRoomText(Owner, id)?["EN"] ?? id;

        private Action InstallLiquid(RoomFields fields)
        {
            bool existing = Liquids.Registry.ContainsKey(Id);
            if (existing && !CclContentBackend.IsSnapshotLiquid(Id)) return null;
            LiquidUseProfile profile = null;
            if (fields.Has("effects"))
            {
                var effects = new RoomFields(fields.Object("effects"));
                profile = new LiquidUseProfile(ReadUseEffects(effects, "drink", limb: false, liquid: true),
                    ReadUseEffects(effects, "health", limb: true, liquid: true),
                    ReadUseEffects(effects, "apply", limb: true, liquid: true),
                    ReadUseEffects(effects, "inject", limb: true, liquid: true));
            }
            if (existing) return ContainerLiquidPatches.InstallRoomEffects(Id, Owner, null, profile);
            var type = new LiquidType
            {
                localeName = Id,
                color = fields.Color("color"),
                valuePerLiter = fields.Number("value"),
                healthUsable = fields.Flag("healthUsable"),
                injectable = fields.Flag("injectable"),
                injectionSickness = fields.Number("sickness"),
                qualities = fields.Array("qualities", 32).Select(ReadQuality).ToList(),
                onDrink = delegate { },
                onHealthUse = delegate { }
            };
            string name = fields.Text("name", 200);
            string description = fields.Text("description", 1000, empty: true);
            bool danger = fields.Flag("danger");
            CustomLiquidRegistry.InstallRoom(Id, Owner, type, danger);
            var undoEffects = ContainerLiquidPatches.InstallRoomEffects(Id, Owner, type, profile);
            var undoName = i18n.LocaleManager.InstallRoomText(Owner, Id, name);
            var undoDescription = i18n.LocaleManager.InstallRoomText(Owner, Id + "dsc", description);
            return () =>
            {
                undoDescription();
                undoName();
                undoEffects?.Invoke();
                CustomLiquidRegistry.RemoveRoom(Id, type, danger);
            };
        }

        private JObject CaptureRecipe()
        {
            if (!CustomRecipeRegistry.TryGetNamed(Id, out var entry) || !SameOwner(entry.Owner)) return null;
            var recipe = entry.Recipe;
            var definition = new JObject
            {
                ["category"] = (int)recipe.category, ["intelligence"] = recipe.INT,
                ["repair"] = recipe.isRepair, ["known"] = recipe.specialKnown,
                ["result"] = new JObject
                {
                    ["id"] = recipe.result.id, ["liquid"] = recipe.result.isLiquid, ["count"] = recipe.result.amount,
                    ["condition"] = recipe.result.resultCondition, ["keepLiquid"] = recipe.result.dontDrainResultLiquid
                },
                ["ingredients"] = new JArray(recipe.items.Select(ingredient => new JObject
                {
                    ["specific"] = ingredient.specific, ["id"] = ingredient.specificId, ["liquid"] = ingredient.isLiquid,
                    ["condition"] = ingredient.minimumCondition, ["destroy"] = ingredient.destroyItem,
                    ["noMaxCondition"] = NoMaxCondition?.GetValue(ingredient) is true,
                    ["quality"] = ingredient.quality == null ? null : WriteQuality(ingredient.quality)
                }))
            };
            if (RecipeAccess.Get(recipe)?.TabId is string tab) definition["craftingTab"] = tab;
            return definition;
        }

        private Action InstallRecipe(RoomFields fields)
        {
            if (CustomRecipeRegistry.TryGetNamed(Id, out _)) return null;
            var result = new RoomFields(fields.Object("result"));
            var recipe = new Recipe
            {
                category = (Recipes.RecipeCategory)fields.Integer("category", 0, 100),
                INT = fields.Integer("intelligence", -100, 100),
                isRepair = fields.Flag("repair"),
                specialKnown = fields.Flag("known"),
                result = new RecipeResult
                {
                    id = result.Id("id"), isLiquid = result.Flag("liquid"), amount = result.Integer("count", 1, 100),
                    resultCondition = result.Number("condition", 0, 100000), dontDrainResultLiquid = result.Flag("keepLiquid")
                },
                items = fields.Array("ingredients", 32).Select(ReadIngredient).ToList()
            };
            if (!Enum.IsDefined(typeof(Recipes.RecipeCategory), recipe.category)) throw RoomFields.Invalid("category");
            string tab = fields.Text("craftingTab", 200, optional: true);
            if (tab != null && !CraftingTabs.IsValidId(tab)) throw RoomFields.Invalid("craftingTab");
            if (tab != null) RecipeAccess.Set(recipe, new RecipeAccess.Rules(tab, null, null));
            return CustomRecipeRegistry.InstallRoom(Id, Owner, recipe);
        }

        private static RecipeItem ReadIngredient(JToken value)
        {
            var fields = new RoomFields(value);
            bool specific = fields.Flag("specific");
            var ingredient = new RecipeItem(fields.Number("condition", 0f, 100000f))
            {
                specific = specific, specificId = specific ? fields.Id("id") : null, isLiquid = fields.Flag("liquid"),
                destroyItem = fields.Flag("destroy"),
                quality = specific ? null : ReadQuality(fields.Object("quality"))
            };
            NoMaxCondition?.SetValue(ingredient, fields.Flag("noMaxCondition"));
            return ingredient;
        }

        private JObject CaptureLoot()
        {
            if (!ItemEconomy.TryGetRule(Id, out var rule) || rule.Loot.Length == 0) return null;
            return new JObject
            {
                ["item"] = rule.ItemId, ["layers"] = new JArray(rule.Layers),
                ["pools"] = new JArray(rule.Loot.Select(pool => new JObject
                {
                    ["category"] = pool.Category,
                    ["weight"] = pool.Weight == (int)pool.Weight ? new JValue((int)pool.Weight) : new JValue(pool.Weight),
                    ["sources"] = new JArray(pool.Sources)
                }))
            };
        }

        private Action InstallLoot(RoomFields fields)
        {
            if (ItemEconomy.Contains(Id)) return null;
            string item = fields.Id("item");
            if (!ItemEconomy.TryItem(item, out _)) throw RoomFields.Invalid("item");
            var layers = fields.Array("layers", 64).Select(layer => RoomFields.IntegerValue(layer, "layers", 0, 10000)).ToArray();
            var pools = fields.Array("pools", 32).Select(value =>
            {
                var pool = new RoomFields(value);
                var sources = pool.Array("sources", 32).Select(source =>
                    source.Type == JTokenType.String && RoomModCompatibility.ValidGuid((string)source)
                        ? (string)source : throw RoomFields.Invalid("sources")).ToArray();
                return new LootPlacement(pool.Text("category", 100), pool.Number("weight", float.Epsilon, 1000f), sources);
            }).ToArray();
            var rule = new ItemDistribution(Id, item, layers, pools, Array.Empty<TraderListing>(), 0f, 1f, 1f);
            if (ItemEconomy.Register(rule) is string error) throw new InvalidOperationException(error);
            return () => ItemEconomy.RemoveRoomRule(rule);
        }

        private bool SameOwner(string candidate) => string.Equals(Owner, candidate, StringComparison.OrdinalIgnoreCase);

        private static JArray WriteQualities(System.Collections.Generic.IEnumerable<CraftingQuality> qualities) =>
            new JArray(qualities?.Select(WriteQuality) ?? Enumerable.Empty<JObject>());

        private static JObject WriteQuality(CraftingQuality value) => new JObject { ["id"] = value.id, ["amount"] = value.amount };

        private static CraftingQuality ReadQuality(JToken value)
        {
            var fields = new RoomFields(value);
            return new CraftingQuality(fields.Id("id"), fields.Number("amount", 0f, 100000f));
        }
    }
}
