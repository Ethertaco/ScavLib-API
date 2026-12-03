using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.compat.ccl;
using ScavLib.i18n;
using ScavLib.item;
using ScavLib.liquid;
using ScavLib.recipe;
using ScavLib.world;
using UnityEngine;

namespace ScavLib.content
{
    /// <summary>Stages owner-scoped edits to live definitions before committing the whole file.</summary>
    internal sealed class ContentTuning
    {
        private readonly List<(Action apply, Action restore)> _changes = new List<(Action, Action)>();
        private readonly Dictionary<Recipe, (int level, JToken field)> _recipeLevels =
            new Dictionary<Recipe, (int, JToken)>();
        private bool _localeChanged;

        internal static ContentTuning Parse(string owner, byte[] bytes)
        {
            using (var input = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true)))
            using (var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None })
            {
                var root = JObject.Load(reader,
                    new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                while (reader.Read())
                    if (reader.TokenType != JsonToken.Comment) throw new JsonReaderException("Unexpected content after the tuning object.");
                var tuning = new ContentTuning();
                string guid = ContentRegistrationResult.ResolveOwner(owner);
                foreach (var section in root.Properties())
                {
                    switch (section.Name)
                    {
                        case "items": tuning.Items(guid, Object(section.Value)); break;
                        case "liquids": tuning.Liquids(guid, Object(section.Value)); break;
                        case "recipes": tuning.Recipes(guid, Object(section.Value)); break;
                        case "placeables": tuning.Placeables(guid, Object(section.Value)); break;
                        case "locale": tuning.LocaleText(guid, Object(section.Value)); break;
                        default: throw Error(section, "Unknown content section.");
                    }
                }
                tuning.CheckRecipeLevels();
                return tuning;
            }
        }

        private void Items(string owner, JObject entries)
        {
            foreach (var entry in entries.Properties())
            {
                if (!CustomItemRegistry.TryGet(entry.Name, out var item) || item.Id != entry.Name ||
                    !OwnedBy(owner, item.Owner) || !Item.GlobalItems.TryGetValue(item.Id, out var published))
                    throw Error(entry, $"Expected a published SLA item owned by '{owner}'.");
                var targets = new[] { item.Info, published, CclContentBackend.GetReloadItem(item.Id) }
                    .Where(info => info != null).Distinct().ToArray();

                foreach (var field in Object(entry.Value).Properties())
                {
                    switch (field.Name)
                    {
                        case "weight":
                            float weight = Number(field.Value, 0.0001f);
                            foreach (var target in targets) Edit(target.weight, weight, value => target.weight = value);
                            foreach (var instance in UnityEngine.Object.FindObjectsOfType<Item>(true))
                            {
                                if (instance.id != item.Id || !instance.rb) continue;
                                var rigidbody = instance.rb;
                                Edit(rigidbody.mass, weight, value => rigidbody.mass = value);
                            }
                            break;
                        case "rotSpeed":
                            float rotSpeed = Number(field.Value, 0f);
                            foreach (var target in targets) Edit(target.rotSpeed, rotSpeed, value => target.rotSpeed = value);
                            break;
                        case "value":
                            int value = Integer(field.Value);
                            foreach (var target in targets) Edit(target.value, value, next => target.value = next);
                            break;
                        default: throw Error(field, "Unknown item setting.");
                    }
                }
            }
        }

        private void Liquids(string owner, JObject entries)
        {
            foreach (var entry in entries.Properties())
            {
                if (!CustomLiquidRegistry.TryGetIdentity(entry.Name, out var identity) || identity.id != entry.Name ||
                    !OwnedBy(owner, identity.owner) || !global::Liquids.Registry.TryGetValue(entry.Name, out var liquid))
                    throw Error(entry, $"Expected a published SLA liquid owned by '{owner}'.");
                foreach (var field in Object(entry.Value).Properties())
                {
                    switch (field.Name)
                    {
                        case "valuePerLiter":
                            float value = Number(field.Value, 0f);
                            Edit(liquid.valuePerLiter, value, next => liquid.valuePerLiter = next);
                            EditCclLiquid(entry.Name, nameof(LiquidType.valuePerLiter), value);
                            break;
                        case "color":
                            if (field.Value.Type != JTokenType.String ||
                                !ColorUtility.TryParseHtmlString((string)field.Value, out var color))
                                throw Error(field, "Expected a Unity HTML color, such as '#cc8d42'.");
                            Edit(liquid.color, color, next => liquid.color = next);
                            EditCclLiquid(entry.Name, nameof(LiquidType.color), color);
                            break;
                        default: throw Error(field, "Unknown liquid setting.");
                    }
                }
            }
        }

        private void EditCclLiquid<T>(string id, string name, T value)
        {
            if (CclContentBackend.TryGetReloadLiquid(id, name, out var definition, out var field))
                Edit((T)field.GetValue(definition), value, next => field.SetValue(definition, next));
        }

        private void Recipes(string owner, JObject entries)
        {
            foreach (var entry in entries.Properties())
            {
                if (!CustomRecipeRegistry.TryGetNamed(entry.Name, out var named) || named.Id != entry.Name ||
                   !OwnedBy(owner, named.Owner) || !global::Recipes.recipes.Contains(named.Recipe))
                    throw Error(entry, $"Expected a published, named SLA recipe owned by '{owner}'.");
                var recipe = named.Recipe;
                foreach (var field in Object(entry.Value).Properties())
                {
                    switch (field.Name)
                    {
                        case "requiredInt":
                            int level = Integer(field.Value);
                            _recipeLevels.Add(recipe, (level, field));
                            foreach (var target in named.RuleTargets()) Edit(target.INT, level, value => target.INT = value);
                            break;
                        case "known":
                            if (field.Value.Type != JTokenType.Boolean) throw Error(field, "Expected true or false.");
                            foreach (var target in named.RuleTargets())
                                Edit(target.specialKnown, (bool)field.Value, next => target.specialKnown = next);
                            break;
                        default: throw Error(field, "Unknown recipe setting.");
                    }
                }
            }
        }

        private void CheckRecipeLevels()
        {
            foreach (var change in _recipeLevels)
            {
                Recipe recipe = change.Key;
                foreach (var other in global::Recipes.recipes)
                {
                    if (ReferenceEquals(recipe, other)) continue;
                    int otherLevel = _recipeLevels.TryGetValue(other, out var next) ? next.level : other.INT;
                    if (change.Value.level == otherLevel && CustomRecipeRegistry.IsEquivalent(recipe, other, compareInt: false))
                        throw Error(change.Value.field, $"The changed recipe would duplicate recipe index {other.index}.");
                }
            }
        }

        private void Placeables(string owner, JObject entries)
        {
            foreach (var entry in entries.Properties())
            {
                if (!PlaceableRuntime.TryGetDefinition(PlaceableObjectBuilder.QualifyId(owner, entry.Name), out var definition))
                    throw Error(entry, $"Expected an SLA placeable owned by '{owner}'.");
                foreach (var field in Object(entry.Value).Properties())
                {
                    switch (field.Name)
                    {
                        case "name":
                            string name = Text(field.Value);
                            if (string.IsNullOrWhiteSpace(name)) throw Error(field, "Provide a display name.");
                            Edit(definition.Name, name, next => definition.Name = next);
                            break;
                        case "contactCooldown":
                            if (definition.Contact == null) throw Error(field, "This object has no contact callback.");
                            Edit(definition.Cooldown, Number(field.Value, 0f), next => definition.Cooldown = next);
                            break;
                        case "interactionPrompt":
                            var interaction = definition.Interaction;
                            if (interaction == null) throw Error(field, "This object has no use callback.");
                            string prompt = Text(field.Value);
                            if (string.IsNullOrWhiteSpace(prompt)) throw Error(field, "Provide an interaction prompt.");
                            Edit(interaction.Prompt, prompt, next => interaction.Prompt = next);
                            break;
                        default: throw Error(field, "Unknown placeable setting.");
                    }
                }
            }
        }

        private void LocaleText(string owner, JObject entries)
        {
            foreach (var section in entries.Properties())
            {
                foreach (var entry in Object(section.Value).Properties())
                {
                    if (!LocaleManager.TryGetReloadText(owner, section.Name, entry.Name, out var current, out var apply))
                        throw Error(entry, $"Expected a locale key declared by '{owner}'.");
                    Edit(current, entry.Value.Type == JTokenType.Null ? null : Text(entry.Value), apply);
                    _localeChanged = true;
                }
            }
        }

        private static bool OwnedBy(string owner, string actual) =>
            string.Equals(owner, ContentRegistrationResult.ResolveOwner(actual), StringComparison.OrdinalIgnoreCase);

        private static JObject Object(JToken token) => token as JObject ?? throw Error(token, "Expected a JSON object.");

        private static string Text(JToken token) => token.Type == JTokenType.String
            ? (string)token : throw Error(token, "Expected text.");

        private static float Number(JToken token, float minimum)
        {
            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                throw Error(token, "Expected a number.");
            float number = (float)token;
            if (float.IsNaN(number) || float.IsInfinity(number) || number < minimum)
                throw Error(token, $"Expected a finite number at least {minimum}.");
            return number;
        }

        private static int Integer(JToken token)
        {
            if (token.Type != JTokenType.Integer || !int.TryParse(token.ToString(), out int number) || number < 0)
                throw Error(token, "Expected a non-negative 32-bit integer.");
            return number;
        }

        private static FormatException Error(JToken token, string message) => new FormatException($"{token.Path}: {message}");

        private void Edit<T>(T previous, T next, Action<T> set)
        {
            if (!EqualityComparer<T>.Default.Equals(previous, next)) _changes.Add((() => set(next), () => set(previous)));
        }

        internal void Apply()
        {
            int index = 0;
            try
            {
                for (; index < _changes.Count; index++) _changes[index].apply();
                RefreshLocale();
            }
            catch
            {
                for (int i = Math.Min(index, _changes.Count - 1); i >= 0; i--) _changes[i].restore();
                RefreshLocale();
                throw;
            }
            finally
            {
                // Once applied, the file no longer needs to hold live game objects.
                _changes.Clear();
                _recipeLevels.Clear();
            }
        }

        private void RefreshLocale()
        {
            if (!_localeChanged) return;
            LocaleManager.PerformInjection();
            LocalePatches.SyncModItemInstances();
            LocaleManager.RefreshAllUI();
        }
    }
}
