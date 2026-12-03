using System;
using System.Collections.Generic;
using System.Linq;
using ScavLib.assets;
using ScavLib.compat.casmp;
using ScavLib.compat.ccl;
using ScavLib.i18n;
using ScavLib.item;
using ScavLib.item.patches;
using ScavLib.liquid;
using ScavLib.recipe;
using ScavLib.world;
using UnityEngine;

namespace ScavLib.content
{
    /// <summary>Collects one revision of a mod's reloadable content on the game thread.</summary>
    public sealed class ContentReloadBatch
    {
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly HashSet<string> _ids = new HashSet<string>(StringComparer.Ordinal);
        private bool _sealed;

        internal ContentReloadBatch(string owner, ModAssets assets)
        {
            Owner = owner;
            Assets = assets;
        }

        public string Owner { get; }
        public ModAssets Assets { get; }

        public ContentReloadBatch Add(CustomItemBuilder builder)
        {
            var copy = (builder ?? throw new ArgumentNullException(nameof(builder))).CopyForBatch();
            var definition = copy.SnapshotForPreflight();
            CheckNumber(definition, nameof(ItemInfo.weight), positive: true);
            CheckNumber(definition, nameof(ItemInfo.rotSpeed));
            CheckNumber(definition, nameof(ItemInfo.value));
            return Add(definition, 1, _ => { copy.Register(); CheckResult(copy.RegistrationResult); });
        }

        public ContentReloadBatch Add(CustomLiquidBuilder builder)
        {
            var copy = (builder ?? throw new ArgumentNullException(nameof(builder))).CopyForBatch();
            copy.ValidateReloadValues();
            return Add(copy.SnapshotForPreflight(), 0, _ => { copy.Register(); CheckResult(copy.RegistrationResult); });
        }

        public ContentReloadBatch Add(RecipeBuilder builder)
        {
            var definition = (builder ?? throw new ArgumentNullException(nameof(builder))).SnapshotForPreflight();
            definition.OriginalRecipe = null;
            definition.AlreadyAccepted = false;
            return Add(definition, 2, _ => CheckResult(CustomRecipeRegistry.RegisterInBatch(definition)));
        }

        public ContentReloadBatch Add(PlaceableObjectBuilder builder)
        {
            StagePlaceable(builder);
            return this;
        }

        internal PlaceableObjectDefinition StagePlaceable(PlaceableObjectBuilder builder)
        {
            if (builder == null) throw new ArgumentNullException(nameof(builder));
            if (builder.RegistrationResult.Accepted) throw new InvalidOperationException("Use a fresh building builder in the DLL batch.");
            var definition = builder.SnapshotForPreflight();
            var candidate = builder.BuildDefinition(definition.Owner);
            definition.AlreadyAccepted = PlaceableRuntime.ContainsDefinition(candidate.Id);
            Add(definition, 3, transaction => PlaceableRuntime.PublishReload(candidate, transaction),
                () => PlaceableRuntime.CheckReload(candidate));
            return candidate;
        }

        public ContentReloadBatch AddText(string key, string fallback) => AddText(key, null, fallback);

        public ContentReloadBatch AddText(string key, IReadOnlyDictionary<string, string> translations, string fallback = "")
        {
            if (!ContentRegistrationResult.IsValidId(key)) throw new ArgumentException("Provide a locale key.", nameof(key));
            if (fallback == null) throw new ArgumentNullException(nameof(fallback));
            var copy = translations?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            var definition = new ContentPreflightDefinition("locale", key, Owner);
            return Add(definition, 4, _ =>
            {
                if (!LocaleManager.RegisterString(Owner, key, copy, fallback))
                    throw new InvalidOperationException($"locale.{key}: The key could not be registered.");
            }, () => LocaleManager.CheckReloadOwner(Owner, key));
        }

        private ContentReloadBatch Add(ContentPreflightDefinition definition, int order, Action<ContentReloadTransaction> publish,
            Action validate = null)
        {
            if (_sealed) throw new InvalidOperationException("The content batch is sealed.");
            if (!ContentRegistrationResult.IsValidId(definition.Id))
                throw new InvalidOperationException($"{definition.Kind}.id: Provide a stable ID. Recipes require WithId.");
            if (!string.Equals(definition.Owner, Owner, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{definition.Kind}.{definition.Id}.owner: Expected '{Owner}'.");
            string identity = definition.Kind + "." + definition.Id;
            if (!_ids.Add(identity)) throw new InvalidOperationException($"{identity}.id: The DLL declares this ID more than once.");
            definition.Operation = ContentRegistrationMode.Overwrite;
            _entries.Add(new Entry(definition, order, publish, validate));
            return this;
        }

        internal string[] Commit(string[] previousIds, bool removeObsolete)
        {
            _sealed = true;
            if (_entries.Count == 0 && (!removeObsolete || previousIds.Length == 0))
                throw new InvalidOperationException("The DLL declared no reloadable content.");
            string[] obsolete = previousIds.Where(id => !_ids.Contains(id)).ToArray();
            if (obsolete.Length != 0 && !removeObsolete)
                throw new InvalidOperationException($"{obsolete[0]}: Keep published IDs in the reload batch.");

            var definitions = _entries.Where(entry => entry.Order != 4).Select(entry => entry.Definition).ToArray();
            var preflight = ContentPreflight.CheckRegistration(definitions);
            if (preflight.Status == ContentPreflightStatus.Failed || preflight.Status == ContentPreflightStatus.Pending)
                throw new InvalidOperationException(string.Join(Environment.NewLine, preflight.Diagnostics
                    .Where(issue => issue.Severity != ContentPreflightSeverity.Warning)
                    .Select(issue => $"{issue.Kind}.{issue.Id}.{issue.Path}: {issue.Message}")));
            foreach (var entry in _entries) entry.Validate?.Invoke();

            var transaction = new ContentReloadTransaction();
            transaction.Add(Refresh);
            transaction.Capture(Item.GlobalItems);
            transaction.Capture(Liquids.Registry);
            if (Liquids.DangerList != null) transaction.Capture(Liquids.DangerList);
            transaction.Capture(Recipes.recipes);
            CustomItemRegistry.CaptureReload(transaction);
            CustomLiquidRegistry.CaptureReload(transaction);
            CustomRecipeRegistry.CaptureReload(transaction, definitions);
            LocaleManager.CaptureReload(transaction, Owner);
            CclContentBackend.CaptureReload(transaction, Owner);

            var previousItems = definitions.Where(definition => definition.Kind == "item").ToDictionary(definition => definition.Id,
                definition => CustomItemRegistry.TryGet(definition.Id, out var item) ? item : null, StringComparer.Ordinal);
            try
            {
                foreach (var entry in _entries.OrderBy(entry => entry.Order).ThenBy(entry => entry.Definition.PreviousRecipe == null))
                    entry.Publish(transaction);
                if (obsolete.Length != 0) RetireObsolete(obsolete, transaction);
                Refresh();
                RefreshItems(transaction, previousItems);
            }
            catch (Exception ex)
            {
                transaction.Rollback(ex);
                throw;
            }
            return _ids.ToArray();
        }

        private void RetireObsolete(string[] obsolete, ContentReloadTransaction transaction)
        {
            string[] OfKind(string kind) => obsolete.Where(entry => entry.StartsWith(kind + ".", StringComparison.Ordinal))
                .Select(entry => entry.Substring(kind.Length + 1)).ToArray();
            var items = OfKind("item");
            var liquids = OfKind("liquid");
            CustomRecipeRegistry.RetireReloadRecipes(Owner, OfKind("recipe"), transaction);
            CheckUnused(items, liquids);
            CclContentBackend.PruneReloadEntries("ItemRegistry", Owner, items);
            CclContentBackend.PruneReloadEntries("LiquidRegistry", Owner, liquids);
            CclContentBackend.PruneReloadLocales(Owner, liquids);
            foreach (string id in items) CustomItemRegistry.RetireReloadItem(Owner, id);
            foreach (string id in liquids) CustomLiquidRegistry.RetireReloadLiquid(Owner, id);
            foreach (string key in OfKind("locale")) LocaleManager.RetireReloadText(Owner, "other", key);
            foreach (string id in OfKind("placeable").Concat(OfKind("trap")))
                PlaceableRuntime.RetireReloadDefinition(PlaceableObjectBuilder.QualifyId(Owner, id), transaction);
        }

        private static void CheckUnused(string[] items, string[] liquids)
        {
            if (items.Length + liquids.Length == 0) return;
            var itemIds = new HashSet<string>(items, StringComparer.Ordinal);
            var liquidIds = new HashSet<string>(liquids, StringComparer.Ordinal);
            if (items.Length != 0)
                foreach (var item in UnityEngine.Object.FindObjectsOfType<Item>(true))
                    if ((itemIds.Contains(item.id) || (item.battery && item.battery.hasBattery && itemIds.Contains(item.battery.batteryType))) &&
                        !CclContentBackend.IsParkedItemTemplate(item.transform) && !UtilsCreatePatch.IsPreview(item.transform))
                        throw new InvalidOperationException($"item.{item.id}: A live item still uses a removed definition.");
            if (liquids.Length != 0)
            {
                foreach (var vessel in UnityEngine.Object.FindObjectsOfType<WaterContainerItem>(true))
                    if (vessel.stack?.Any(row => liquidIds.Contains(row.liquidId)) == true &&
                        !CclContentBackend.IsParkedItemTemplate(vessel.transform) && !UtilsCreatePatch.IsPreview(vessel.transform))
                        throw new InvalidOperationException("liquid: A live container still holds a removed liquid.");
                foreach (var entry in Item.GlobalItems)
                    if (!itemIds.Contains(entry.Key) && entry.Value is LiquidItemInfo container &&
                        container.defaultContents?.Any(row => liquidIds.Contains(row.liquidId)) == true)
                        throw new InvalidOperationException($"item.{entry.Key}: Its default contents use a removed liquid.");
                foreach (var definition in WorldLiquidRuntime.GetDefinitions())
                    if (liquidIds.Contains(definition.LiquidId))
                        throw new InvalidOperationException($"liquid.{definition.LiquidId}: A world liquid definition still uses it.");
            }

            bool RemovedId(string id, bool liquid) => liquid ? liquidIds.Contains(id) : itemIds.Contains(id);
            foreach (var recipe in Recipes.recipes)
                foreach (var reference in CustomRecipeRegistry.ExactReferences(recipe))
                    if (RemovedId(reference.id, reference.liquid))
                        throw new InvalidOperationException($"recipe.{recipe.result.id}: The recipe still uses '{reference.id}'.");
        }

        private static void CheckNumber(ContentPreflightDefinition definition, string field, bool positive = false)
        {
            if (!definition.ItemFields.TryGetValue(field, out var value)) return;
            double number = Convert.ToDouble(value);
            if (double.IsNaN(number) || double.IsInfinity(number) || number < 0 || (positive && number == 0))
                throw new InvalidOperationException($"item.{definition.Id}.{field}: Use a finite {(positive ? "positive" : "nonnegative")} value.");
        }

        private static void CheckResult(ContentRegistrationResult result)
        {
            if (result.Status != ContentRegistrationStatus.Registered)
                throw new InvalidOperationException($"{result.Kind}.{result.Id}.{result.Path}: {result.Error ?? "Publication did not finish."}");
        }

        private static void Refresh()
        {
            NativeTogetherContent.RefreshLobbyLiquids();
            ItemLootPool.InitializePool();
            RecipeEdits.Refresh();
            LocaleManager.PerformInjection();
            LocalePatches.SyncModItemInstances();
            LocaleManager.RefreshAllUI();
        }

        private static void RefreshItems(ContentReloadTransaction transaction, IReadOnlyDictionary<string, CustomItem> previousItems)
        {
            if (previousItems.Count == 0) return;
            foreach (var instance in UnityEngine.Object.FindObjectsOfType<Item>(true))
            {
                if (!previousItems.TryGetValue(instance.id ?? "", out var oldDefinition) ||
                    !CustomItemRegistry.TryGet(instance.id, out var definition)) continue;
                if (instance.rb is Rigidbody2D body && body)
                {
                    float previous = body.mass;
                    transaction.Add(() => { if (body) body.mass = previous; });
                    body.mass = instance.Stats.weight;
                }
                if ((definition.Sprite || oldDefinition?.Sprite) && instance.TryGetComponent<SpriteRenderer>(out var renderer))
                {
                    var previous = renderer.sprite;
                    transaction.Add(() => { if (renderer) renderer.sprite = previous; });
                    renderer.sprite = definition.Sprite ? definition.Sprite :
                        (PrefabTemplateCache.Resolve(definition.TemplateId) as GameObject)?.GetComponent<SpriteRenderer>()?.sprite;
                }
                if ((definition.LiquidFillSprite || oldDefinition?.LiquidFillSprite) &&
                    instance.TryGetComponent<WaterContainerItem>(out var container))
                {
                    var previous = container.fillSprite;
                    transaction.Add(() => { if (container) container.fillSprite = previous; });
                    container.fillSprite = definition.LiquidFillSprite ? definition.LiquidFillSprite :
                        (PrefabTemplateCache.Resolve(definition.TemplateId) as GameObject)?.GetComponent<WaterContainerItem>()?.fillSprite;
                }
            }
        }

        private sealed class Entry
        {
            internal readonly ContentPreflightDefinition Definition;
            internal readonly int Order;
            internal readonly Action<ContentReloadTransaction> Publish;
            internal readonly Action Validate;

            internal Entry(ContentPreflightDefinition definition, int order, Action<ContentReloadTransaction> publish, Action validate)
            {
                Definition = definition;
                Order = order;
                Publish = publish;
                Validate = validate;
            }
        }
    }
}
