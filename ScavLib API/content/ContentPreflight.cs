using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using ScavLib.assets;
using ScavLib.compat.casmp;
using ScavLib.compat.ccl;
using ScavLib.item;
using ScavLib.liquid;
using ScavLib.recipe;
using ScavLib.world;
using UnityEngine;

namespace ScavLib.content
{
    /// <summary>Checks a batch of content builders against standalone SLA and the supported CUCoreLib adapter.</summary>
    /// <remarks>Call Check on the game thread. Checks that need the native catalog may be pending before game setup.</remarks>
    public sealed class ContentPreflight
    {
        private readonly List<Func<ContentPreflightDefinition>> _sources = new List<Func<ContentPreflightDefinition>>();
        private readonly HashSet<object> _builders = new HashSet<object>();
        private readonly HashSet<string> _plugins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private ContentPreflight() { }

        public static ContentPreflight Create() => new ContentPreflight();

        public ContentPreflight Add(CustomItemBuilder builder) => AddSource(builder, () => builder.SnapshotForPreflight());
        public ContentPreflight Add(ItemAdjustmentBuilder builder) => AddSource(builder, () => builder.SnapshotForPreflight());
        public ContentPreflight Add(CraftingQualityBuilder builder) => AddSource(builder, () => builder.SnapshotForPreflight());
        public ContentPreflight Add(CustomLiquidBuilder builder) => AddSource(builder, () => builder.SnapshotForPreflight());
        public ContentPreflight Add(RecipeBuilder builder) => AddSource(builder, () => builder.SnapshotForPreflight());
        public ContentPreflight Add(RecipeEditBuilder builder) => AddSource(builder, () => builder.SnapshotForPreflight());
        public ContentPreflight Add(CraftingTabBuilder builder) => AddSource(builder, () => builder.SnapshotForPreflight());
        public ContentPreflight Add(PlaceableObjectBuilder builder) => AddSource(builder, () => builder.SnapshotForPreflight());
        public ContentPreflight Add(WorldTileBuilder builder) => AddSource(builder, () => builder.SnapshotForPreflight());
        public ContentPreflight Add(WorldLiquidBuilder builder) => AddSource(builder, () => builder.SnapshotForPreflight());
        public ContentPreflight Add(ItemDistributionBuilder builder) => AddSource(builder, () => builder.SnapshotForPreflight());
        public ContentPreflight Add(WorldStructureBuilder builder) => AddSource(builder, () => builder.SnapshotForPreflight());
        public ContentPreflight Add<T>(ModAsset<T> asset) where T : UnityEngine.Object =>
            AddSource(asset, () => asset.SnapshotForPreflight());
        public ContentPreflight Add(SpriteAnimationBuilder animation) => AddSource(animation, () => animation.SnapshotForPreflight());
        public ContentPreflight Add(BodyAnimationPackBuilder pack) => AddSource(pack, () => pack.SnapshotForPreflight());

        private ContentPreflight AddSource(object builder, Func<ContentPreflightDefinition> snapshot)
        {
            if (builder == null) throw new ArgumentNullException(nameof(builder));
            if (_builders.Add(builder)) _sources.Add(snapshot);
            return this;
        }

        /// <summary>Checks that a named dependency is available for this batch.</summary>
        public ContentPreflight RequirePlugin(string guid)
        {
            if (!ContentRegistrationResult.IsValidId(guid)) throw new ArgumentException("Provide a plugin GUID.", nameof(guid));
            _plugins.Add(guid);
            return this;
        }

        public ContentPreflightReport Check()
        {
            var definitions = _sources.Select(snapshot => snapshot()).ToArray();
            return new ContentPreflightReport(CheckTarget(definitions, withCcl: false), CheckTarget(definitions, withCcl: true));
        }

        internal static ContentPreflightResult CheckRegistration(ContentPreflightDefinition[] definitions) =>
            new TargetCheck(definitions, CclContentBackend.Selected, registration: true).Run();

        private ContentPreflightResult CheckTarget(ContentPreflightDefinition[] definitions, bool withCcl)
        {
            var check = new TargetCheck(definitions, withCcl);
            foreach (string guid in _plugins) check.CheckPlugin(guid);
            return check.Run();
        }

        private sealed class TargetCheck
        {
            private const ContentPreflightSeverity Error = ContentPreflightSeverity.Error;
            private const ContentPreflightSeverity Warning = ContentPreflightSeverity.Warning;
            private const ContentPreflightSeverity Pending = ContentPreflightSeverity.Pending;
            private readonly ContentPreflightDefinition[] _definitions;
            private readonly bool _withCcl;
            private readonly bool _registration;
            private readonly Dictionary<string, ContentPreflightDefinition> _batch =
                new Dictionary<string, ContentPreflightDefinition>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<(string Kind, string Id)> _worldIds = new HashSet<(string, string)>();
            private readonly HashSet<ushort> _tileIndices = new HashSet<ushort>();
            private readonly HashSet<string> _qualityIds = new HashSet<string>(StringComparer.Ordinal);
            private readonly Dictionary<(string Owner, string Id), object> _assetIds =
                new Dictionary<(string, string), object>();
            private readonly List<ContentPreflightDiagnostic> _diagnostics = new List<ContentPreflightDiagnostic>();
            private readonly List<ContentPreflightDefinition> _earlierRecipes = new List<ContentPreflightDefinition>();
            private readonly HashSet<Recipe> _replacedRecipes = new HashSet<Recipe>();
            private bool _unknownDependencies;

            private bool IsActiveTarget => CclContentBackend.Initialized && CclContentBackend.Selected == _withCcl;

            internal TargetCheck(ContentPreflightDefinition[] definitions, bool withCcl, bool registration = false)
            {
                _definitions = definitions;
                _withCcl = withCcl;
                _registration = registration;
            }

            internal ContentPreflightResult Run()
            {
                if (_withCcl && CclContentBackend.UnavailableReason is string reason)
                    _diagnostics.Add(new ContentPreflightDiagnostic("CclVersionPending", "backend",
                        CclContentBackend.PluginGuid, null, "version", Pending, reason + ". Verify the target with CUCoreLib 1.1."));

                foreach (var definition in _definitions)
                    if (definition.WorldIssues == null && definition.ItemAdjustment == null && definition.CraftingQualityIssues == null &&
                        definition.CraftingTab == null && definition.RecipeEdit == null)
                        CheckIdentity(definition);
                var ordered = _registration ? _definitions.OrderBy(x => x.PreviousRecipe == null).ToArray() : _definitions;
                foreach (var definition in ordered)
                {
                    if (definition.CraftingTab != null) CheckCraftingTab(definition);
                    else if (definition.RecipeEdit != null) CheckRecipeEdit(definition);
                    else if (definition.ItemAdjustment != null) CheckItemAdjustment(definition);
                    else if (definition.CraftingQualityIssues != null) CheckCraftingQuality(definition);
                    else if (definition.WorldIssues != null) CheckWorldContent(definition);
                    else if (definition.Kind == "item") CheckItem(definition);
                    else if (definition.Kind == "liquid") CheckLiquid(definition);
                    else CheckRecipe(definition);
                }
                return new ContentPreflightResult(_diagnostics);
            }

            private void CheckCraftingTab(ContentPreflightDefinition definition)
            {
                if (definition.AlreadyAccepted) return;
                var issue = CraftingTabs.Check(definition.CraftingTab, _definitions.Where(other => other != definition && other.CraftingTab != null)
                    .Select(other => other.CraftingTab));
                if (issue.Path != null) Add(definition, issue.Code, issue.Path, Error, issue.Message);
            }

            private bool HasCraftingTab(string id) => CraftingTabs.IsRegistered(id) || _definitions.Any(definition =>
                definition.CraftingTab != null && definition.CraftingTab.Error.Path == null &&
                string.Equals(definition.CraftingTab.Id, id, StringComparison.OrdinalIgnoreCase));

            private void CheckRecipeEdit(ContentPreflightDefinition definition)
            {
                var edit = definition.RecipeEdit;
                if ((!definition.AlreadyAccepted && CustomRecipeRegistry.GetOwner(edit.Id) != null) || _definitions.Any(other =>
                    other != definition && (other.RecipeEdit != null || other.Recipe != null) && string.Equals(other.Id, edit.Id, StringComparison.OrdinalIgnoreCase)))
                    Add(definition, "IdConflict", "id", Error, "A recipe or edit already uses this ID.");
                var issue = VanillaRecipeEdits.Check(edit, HasCraftingTab, out var recipe);
                if (issue.Path != null)
                    Add(definition, issue.Code, issue.Path, issue.Code == "RecipeCatalogPending" ? Pending : Error, issue.Message);
                if (recipe != null && ((VanillaRecipeEdits.TryGet(recipe, out var active) && active.Id != edit.Id) ||
                    _definitions.Any(other => other != definition && other.RecipeEdit != null &&
                        VanillaRecipeEdits.Check(other.RecipeEdit, HasCraftingTab, out var otherTarget).Path == null && otherTarget == recipe)))
                    Add(definition, "RecipeEditConflict", "target", Error, "Two edits target the same stock recipe.");
                foreach (var replacement in edit.Replacements)
                {
                    var item = replacement.Value;
                    if (item.specific) CheckReference(definition, item.specificId, item.isLiquid, $"ingredients[{replacement.Key}].specificId");
                    else if (!HasQuality(item.quality?.id, item.isLiquid))
                        Add(definition, "QualityProvider", $"ingredients[{replacement.Key}].quality", Warning, "Verify the provider of this quality in this installation.");
                }
            }

            private void CheckItemAdjustment(ContentPreflightDefinition definition)
            {
                var adjustment = definition.ItemAdjustment;
                foreach (var issue in adjustment.Issues)
                    Add(definition, issue.Code, issue.Path, Error, issue.Message);
                if (adjustment.Issues.Length != 0) return;
                int beforeReference = _diagnostics.Count;
                CheckReference(definition, adjustment.ItemId, false, "target");
                if (_diagnostics.Count != beforeReference) return;

                var peers = ItemAdjustments.Get(adjustment.ItemId).Concat(_definitions.Select(candidate => candidate.ItemAdjustment)
                    .Where(candidate => candidate != null && candidate.ItemId == adjustment.ItemId && candidate.Issues.Length == 0))
                    .Distinct().Where(other => other != adjustment).ToArray();
                if (peers.Any(peer => ItemAdjustments.SameOwner(peer.Owner, adjustment.Owner)))
                {
                    Add(definition, "DuplicateItemAdjustment", "owner", Error, "This Mod already declared an adjustment for the item.");
                    return;
                }
                foreach (var conflict in ItemAdjustments.Conflicts(peers.Append(adjustment)))
                {
                    if (conflict.Winner == adjustment || conflict.Loser == adjustment)
                        Add(definition, "ItemAdjustmentConflict", conflict.Path, Warning,
                            ItemAdjustments.DescribeConflict(conflict.Path, conflict.Winner, conflict.Loser));
                }
            }

            private void CheckCraftingQuality(ContentPreflightDefinition definition)
            {
                foreach (var issue in definition.CraftingQualityIssues)
                    Add(definition, issue.Code, issue.Path, Error, issue.Message);
                if (definition.CraftingQualityIssues.Length == 0 && !_qualityIds.Add(definition.Id))
                    Add(definition, "DuplicateCraftingQuality", "id", Error, "This crafting quality is declared more than once.");
            }

            private void CheckWorldContent(ContentPreflightDefinition definition)
            {
                foreach (var issue in definition.WorldIssues)
                    Add(definition, issue.Code, issue.Path, Error, issue.Message);
                foreach (var asset in definition.AssetReferences)
                {
                    if (!ContentRegistrationResult.IsSimpleId(asset.Owner) || !ContentRegistrationResult.IsSimpleId(asset.Id)) continue;
                    var key = (asset.Owner, asset.Id);
                    if (_assetIds.TryGetValue(key, out var first))
                    {
                        if (!ReferenceEquals(first, asset.Declaration))
                            Add(definition, "IdConflict", asset.Path, Error, $"A different declaration also uses asset '{asset.Owner}:{asset.Id}'.");
                    }
                    else _assetIds.Add(key, asset.Declaration);
                }
                if (definition.Kind == "asset") return;
                if (definition.WorldTileIndex is ushort index && TileRuntime.ValidLocalIndex(index))
                {
                    if (!_tileIndices.Add(index))
                        Add(definition, "BlockIndexConflict", "blockIndex", Error, $"Block index {index} appears more than once in the batch.");
                    else if (!definition.AlreadyAccepted && TileRuntime.TryGetSlot(index, out var tile))
                        Add(definition, "BlockIndexConflict", "blockIndex", Error, $"Block index {index} is already used by '{tile.Id}'.");
                }
                for (int i = 0; i < definition.WorldDropIds.Length; i++)
                {
                    string id = definition.WorldDropIds[i];
                    if (ContentRegistrationResult.IsValidId(id))
                        CheckReference(definition, id, false, $"drops[{i}].id");
                }
                foreach (var reference in definition.WorldReferences)
                {
                    if (reference.Kind == "item" || reference.Kind == "liquid")
                    {
                        CheckReference(definition, reference.Id, reference.Kind == "liquid", reference.Path);
                        continue;
                    }
                    bool registered = WorldIdRegistered(reference.Kind, reference.Id);
                    bool staged = _definitions.Any(entry => WorldKind(entry.Kind) == reference.Kind &&
                        entry.Owner + ":" + entry.Id == reference.Id && entry.WorldIssues?.Length == 0);
                    if (!registered && !staged)
                        Add(definition, "UnknownReference", reference.Path, Error, $"Unknown {reference.Kind} '{reference.Id}'.");
                }
                if (definition.WorldIssues.Any(issue => issue.Path == "id" || issue.Path == "owner")) return;

                // Placeables and contact traps share the same case-sensitive, owner-qualified SLA registry.
                string qualifiedId = definition.Owner + ":" + definition.Id;
                string kind = WorldKind(definition.Kind);
                if (!_worldIds.Add((kind, qualifiedId)))
                    Add(definition, "IdConflict", "id", Error, $"'{qualifiedId}' appears more than once in the batch.");
                else if (!definition.AlreadyAccepted && WorldIdRegistered(kind, qualifiedId))
                    Add(definition, "IdConflict", "id", Error, PlaceableObjectBuilder.OccupiedIdMessage(qualifiedId));
            }

            private static string WorldKind(string kind) => kind == "trap" ? "placeable" : kind;

            private static bool WorldIdRegistered(string kind, string id)
            {
                switch (kind)
                {
                    case "spriteAnimation": return SpriteAnimations.ContainsQualified(id);
                    case "bodyAnimationPack": return BodyAnimations.ContainsQualified(id);
                    case "tile": return TileRuntime.TryGetDefinition(id, out _);
                    case "worldLiquid": return WorldLiquidRuntime.TryGetDefinition(id, out _);
                    case "itemDistribution": return ItemEconomy.Contains(id);
                    case "structure": return StructureRuntime.TryGetDefinition(id, out _);
                    default: return PlaceableRuntime.ContainsDefinition(id);
                }
            }

            internal void CheckPlugin(string guid)
            {
                bool isCcl = string.Equals(guid, CclContentBackend.PluginGuid, StringComparison.OrdinalIgnoreCase);
                if (isCcl && _withCcl) return;
                if (!isCcl && Chainloader.PluginInfos.TryGetValue(guid, out var loaded))
                {
                    // Chainloader adds the metadata before calling Awake and removes it when loading fails.
                    bool requiresCcl = loaded.Dependencies?.Any(dependency =>
                        dependency.Flags.HasFlag(BepInDependency.DependencyFlags.HardDependency) &&
                        string.Equals(dependency.DependencyGUID, CclContentBackend.PluginGuid, StringComparison.OrdinalIgnoreCase)) == true;
                    if (!_withCcl && requiresCcl)
                        _diagnostics.Add(new ContentPreflightDiagnostic("PluginDependency", "dependency", guid, null, "plugin", Error,
                            $"'{guid}' requires CUCoreLib and cannot provide content in standalone SLA."));
                    return;
                }

                var severity = isCcl || IsActiveTarget ? Error : Pending;
                _unknownDependencies |= severity == Pending;
                _diagnostics.Add(new ContentPreflightDiagnostic("PluginDependency", "dependency", guid, null, "plugin", severity,
                    isCcl ? "This required plugin is only available in the CUCoreLib installation." :
                        $"Verify that '{guid}' is installed and loaded in this target."));
            }

            private void CheckIdentity(ContentPreflightDefinition definition)
            {
                if (string.IsNullOrWhiteSpace(definition.Owner))
                    Add(definition, "MissingOwner", "owner", Error, ContentRegistrationResult.MissingOwnerError);

                string id = definition.Id;
                if (id == null && definition.Kind == "recipe" && !_registration) return;
                if (!ContentRegistrationResult.IsValidId(id))
                {
                    Add(definition, "InvalidId", "id", Error, _registration && definition.Kind == "recipe" ?
                        "Use WithId to give this batch recipe an explicit ID." : "Choose a non-empty ID with no surrounding whitespace.");
                    return;
                }

                string key = Key(definition.Kind, id);
                if (_batch.TryGetValue(key, out var earlier))
                {
                    if (_registration)
                        Add(definition, "DuplicateBatchId", "id", Error, $"ID '{earlier.Id}' appears more than once in this batch.");
                    else
                        CheckOwner(definition, earlier.Id, earlier.Owner, "the batch");
                    return;
                }
                _batch.Add(key, definition);

                if (_registration)
                {
                    CheckOperation(definition);
                }
                else if (definition.Kind == "recipe")
                {
                    string owner = CustomRecipeRegistry.GetOwner(id);
                    if (owner != null && !definition.AlreadyAccepted) CheckOwner(definition, id, owner, "SLA");
                }
                else CheckExistingItemOrLiquid(definition);
            }

            private void CheckOperation(ContentPreflightDefinition definition)
            {
                string id = definition.Id;
                string existingId = null;
                string existingOwner = null;
                CustomItem item = null;
                CustomRecipeRegistry.NamedRecipe recipe = null;
                switch (definition.Kind)
                {
                    case "item":
                        if (CustomItemRegistry.TryGet(id, out item)) { existingId = item.Id; existingOwner = item.Owner; }
                        break;
                    case "liquid":
                        if (CustomLiquidRegistry.TryGetIdentity(id, out var liquid)) { existingId = liquid.id; existingOwner = liquid.owner; }
                        break;
                    case "recipe":
                        if (CustomRecipeRegistry.TryGetNamed(id, out recipe)) { existingId = recipe.Id; existingOwner = recipe.Owner; }
                        break;
                }

                if (existingId == null)
                {
                    if (definition.Kind != "recipe") CheckExistingItemOrLiquid(definition);
                    if (definition.Operation == ContentRegistrationMode.Update)
                        Add(definition, "MissingUpdateTarget", "id", Error, "Update requires an existing SLA definition owned by this mod.");
                    return;
                }
                if (!string.Equals(definition.Owner, existingOwner, StringComparison.OrdinalIgnoreCase))
                {
                    Add(definition, "IdConflict", "id", Error, $"ID '{existingId}' belongs to '{existingOwner ?? "<unknown>"}'.");
                    return;
                }
                if (definition.Operation == ContentRegistrationMode.Create || id != existingId)
                {
                    Add(definition, "IdConflict", "id", Error, id != existingId ? $"Use the original ID casing '{existingId}'." :
                        $"ID '{id}' already exists. Use Update or Overwrite to replace your definition.");
                    return;
                }
                if (item != null && item.TemplateId != definition.TemplateId)
                    Add(definition, "ChangedItemTemplate", "template", Error, $"Use the published template '{item.TemplateId}' for this ID.");
                if (recipe == null) return;
                if (Recipes.recipes?.Contains(recipe.Recipe) != true)
                {
                    Add(definition, "MissingUpdateTarget", "id", Error, "The named recipe is unavailable in the current game list.");
                    return;
                }
                if (TogetherSession.IsRunning)
                    Add(definition, "RecipeUpdateDuringSession", "id", Error, "Update the recipe before starting a Together session.");
                if (!CustomRecipeRegistry.IsEquivalent(definition.Recipe, recipe.Recipe, compareRules: false))
                    Add(definition, "ChangedRecipeFormula", "formula", Error,
                        "Keep the published result and materials for this ID. Use a new ID for a different formula.");
                definition.PreviousRecipe = recipe.Recipe;
                _replacedRecipes.Add(recipe.Recipe);
            }

            private void CheckOwner(ContentPreflightDefinition definition, string existingId, string existingOwner, string source)
            {
                if (definition.Kind == "recipe" || !string.Equals(definition.Owner, existingOwner, StringComparison.OrdinalIgnoreCase))
                    Add(definition, "IdConflict", "id", Error, $"ID '{existingId}' in {source} belongs to '{existingOwner ?? "<unknown>"}'. Choose a unique ID.");
                else if (definition.Id != existingId)
                    Add(definition, "IdConflict", "id", Error, $"Use the original ID casing '{existingId}'.");
                else
                    Add(definition, "OwnerReplacement", "id", Warning, $"This definition updates an earlier entry in {source} for the same owner.");
            }

            private void CheckExistingItemOrLiquid(ContentPreflightDefinition definition)
            {
                string id = definition.Id;
                bool liquid = definition.Kind == "liquid";
                if (!liquid && CustomItemRegistry.TryGet(id, out var item))
                {
                    CheckOwner(definition, item.Id, item.Owner, "SLA");
                    return;
                }
                if (liquid && CustomLiquidRegistry.TryGetIdentity(id, out var identity))
                {
                    CheckOwner(definition, identity.id, identity.owner, "SLA");
                    return;
                }
                if (CclContentBackend.TryGetContentOwner(id, liquid, out var cclOwner))
                {
                    if (_withCcl)
                        Add(definition, "IdConflict", "id", Error, $"CUCoreLib already has ID '{id}' for '{cclOwner ?? "<unknown>"}'. Choose a unique ID.");
                    return;
                }

                bool native = liquid ? ContentPreflightCatalog.StartupLiquids?.Contains(id) == true :
                    ContentPreflightCatalog.Items?.ContainsKey(id) == true;
                bool occupied = liquid ? Liquids.Registry?.ContainsKey(id) == true : Item.GlobalItems?.ContainsKey(id) == true;
                if (native || (occupied && IsActiveTarget))
                    Add(definition, "IdConflict", "id", Error, $"The game already has ID '{id}'. Choose a unique ID.");
                else if (occupied)
                    Add(definition, "IdOwnershipPending", "id", Pending, $"Verify whether '{id}' belongs to an external mod in this installation.");
            }

            private void CheckItem(ContentPreflightDefinition definition)
            {
                string template = definition.TemplateId;
                if (!ContentRegistrationResult.IsValidId(template))
                    Add(definition, "InvalidTemplate", "template", Error, "Provide a non-empty template ID with no surrounding whitespace.");
                else
                    CheckItemTemplate(definition, template);

                CheckSprite(definition, definition.Sprite, "sprite");
                CheckSprite(definition, definition.LiquidFillSprite, "liquidFillSprite");
                for (int i = 0; i < definition.DefaultLiquids.Length; i++)
                    CheckReference(definition, definition.DefaultLiquids[i], true, $"defaultContents[{i}].liquidId");

                if (_withCcl && CclContentBackend.GetInstalledItemHookError(definition.SpawnHook, definition.SpawnComponents) is string error)
                    Add(definition, "CclSpawnCapability", definition.SpawnHook ? "OnSpawn" : "components", Error, error);
                else if (_withCcl && definition.SpawnHook)
                    Add(definition, "CclSpawnTiming", "OnSpawn", Warning, "CUCoreLib runs this callback on the item's first Start. Standalone SLA runs it in the item factory.");
            }

            private void CheckItemTemplate(ContentPreflightDefinition definition, string template)
            {
                var prefab = Resources.Load<GameObject>(template);
                if (prefab == null || prefab.GetComponent<Item>() == null)
                {
                    Add(definition, "UnknownTemplate", "template", Error, $"No game item prefab was found for '{template}'. Choose an item template.");
                    return;
                }

                var items = _registration ? Item.GlobalItems : ContentPreflightCatalog.Items;
                if (items == null)
                {
                    Add(definition, "ItemCatalogPending", "template", Pending, "Check again after the game builds its item catalog.");
                    return;
                }
                if (!items.TryGetValue(template, out var info) && IsActiveTarget)
                    Item.GlobalItems?.TryGetValue(template, out info);
                if (info == null)
                {
                    if (Item.GlobalItems?.ContainsKey(template) == true)
                        Add(definition, "ExternalTemplatePending", "template", Pending, $"Verify the provider of template '{template}' in this target.");
                    else
                        Add(definition, "UnknownTemplate", "template", Error, $"No ItemInfo was found for '{template}' in this target.");
                    return;
                }

                foreach (string field in definition.ItemFields.Keys)
                {
                    if (info.GetType().GetField(field, BindingFlags.Instance | BindingFlags.Public) == null)
                        Add(definition, "TemplateField", field, _registration ? Error : Warning,
                            $"Template '{template}' does not have this field. Choose a matching template.");
                }
                if (definition.ContainerSettings && prefab.GetComponent<Container>() == null)
                    Add(definition, "ContainerTemplate", "container", _withCcl || _registration ? Error : Warning, $"Template '{template}' has no container for these settings.");
                float capacity = definition.ItemFields.TryGetValue(nameof(LiquidItemInfo.capacity), out var configuredCapacity) &&
                    configuredCapacity is float value ? value : (info as LiquidItemInfo)?.capacity ?? 0f;
                bool wearable = definition.ItemFields.TryGetValue(nameof(ItemInfo.wearable), out var configuredWearable) &&
                    configuredWearable is bool wear ? wear : info.wearable;
                if (definition.AdvancedItem != null)
                    foreach (var issue in definition.AdvancedItem.Validate(template, prefab, info, wearable))
                        Add(definition, "AdvancedItemField", issue.Path, Error, issue.Message);
                if (definition.ItemArt != null)
                    foreach (var issue in definition.ItemArt.Validate(prefab, wearable))
                        Add(definition, "ItemAnimationField", issue.Path, Error, issue.Message);
                if (_withCcl && CclContentBackend.GetItemTemplateError(template, info, prefab, wearable, capacity, false, definition.AdvancedItem) is string error)
                    Add(definition, "CclTemplate", "template", Error, error + " Choose a template supported by the SLA adapter.");
            }

            private void CheckSprite(ContentPreflightDefinition definition, Sprite sprite, string path)
            {
                if (!ReferenceEquals(sprite, null) && sprite == null)
                    Add(definition, "UnavailableResource", path, Error, "The assigned sprite is no longer available. Reload or replace it.");
            }

            private void CheckLiquid(ContentPreflightDefinition definition)
            {
                if (definition.Dangerous && Liquids.DangerList == null)
                    Add(definition, "LiquidDangerListPending", "danger", Pending, "Check again when the game's local danger list is ready.");
            }

            private void CheckRecipe(ContentPreflightDefinition definition)
            {
                var recipe = definition.Recipe;
                var access = RecipeAccess.Check(RecipeAccess.Get(recipe), definition.Id, HasCraftingTab);
                if (access.Path != null) Add(definition, access.Code, access.Path, Error, access.Message);
                foreach (var (id, liquid, path, _) in CustomRecipeRegistry.ExactReferences(recipe))
                    CheckReference(definition, id, liquid, path);
                for (int i = 0; i < recipe.items.Count; i++)
                {
                    var ingredient = recipe.items[i];
                    if (!ingredient.specific && !HasQuality(ingredient.quality?.id, ingredient.isLiquid))
                        Add(definition, "QualityProvider", $"ingredients[{i}].quality", Warning,
                            $"Verify which content supplies quality '{ingredient.quality?.id}' in this installation.");
                }

                bool Match(Recipe existing) => !ReferenceEquals(existing, definition.OriginalRecipe) &&
                    CustomRecipeRegistry.IsEquivalent(recipe, existing, compareRules: !_withCcl);
                var catalog = IsActiveTarget ? Recipes.recipes?.Where(x => !_replacedRecipes.Contains(x)).ToArray() :
                    ContentPreflightCatalog.Recipes;
                if (definition.PreviousRecipe != null)
                {
                    if (catalog?.Any(x => CustomRecipeRegistry.IsEquivalent(recipe, x)) == true ||
                        _earlierRecipes.Any(x => CustomRecipeRegistry.IsEquivalent(recipe, x.Recipe)))
                        Add(definition, "RecipeConflict", "formula", Error, "An equivalent recipe would remain after this update.");
                    _earlierRecipes.Add(definition);
                    return;
                }
                var earlier = _earlierRecipes.FirstOrDefault(entry => Match(entry.Recipe));
                bool catalogConflict = catalog?.Any(Match) == true ||
                    (_withCcl && !definition.AlreadyAccepted && CclContentBackend.TryGetRecipeOwner(recipe, out _));
                if (earlier != null || catalogConflict)
                {
                    bool exactDuplicate = _earlierRecipes.Any(entry => CustomRecipeRegistry.IsEquivalent(recipe, entry.Recipe)) ||
                        catalog?.Any(entry => !ReferenceEquals(entry, definition.OriginalRecipe) && CustomRecipeRegistry.IsEquivalent(recipe, entry)) == true;
                    bool EarlierCanAnchor(ContentPreflightDefinition entry) => entry != null &&
                        CustomRecipeRegistry.CanShareCclFormula(recipe, definition.Id, definition.Owner, entry.Recipe, entry.Id, entry.Owner);
                    bool variant = _withCcl && !exactDuplicate && (catalogConflict
                        ? CustomRecipeRegistry.FindCclVariantAnchor(recipe, definition.Id, definition.Owner) != null ||
                            (_registration && _earlierRecipes.Any(EarlierCanAnchor))
                        : EarlierCanAnchor(earlier));
                    if (variant && TogetherRecipeVariants.Available)
                        Add(definition, "SlaRecipeVariant", "result", Warning, "SLA publishes this named variant alongside the CUCoreLib recipe.");
                    else
                        Add(definition, "RecipeConflict", "result", Error, variant
                            ? "The Together recipe variant adapter is unavailable for this installation."
                            : _withCcl ? "CUCoreLib already has this formula. Use distinct SLA IDs for variants of a recipe registered by the same mod."
                            : "An equivalent recipe already exists. Change the result or requirements.");
                }
                else if (catalog == null)
                    Add(definition, "RecipeCatalogPending", "result", Pending, "Check for existing formulas after the game builds its recipe list.");
                _earlierRecipes.Add(definition);
            }

            private bool HasQuality(string id, bool liquid)
            {
                if (string.IsNullOrEmpty(id)) return false;
                if (_definitions.Any(x => x.Kind == (liquid ? "liquid" : "item") && x.Qualities.Contains(id))) return true;
                if (!liquid && _definitions.Any(x => x.ItemAdjustment is ItemAdjustment edit && edit.Issues.Length == 0 &&
                    edit.Qualities.ContainsKey(id) && CanSupplyQuality(edit.ItemId))) return true;
                bool Matches(IEnumerable<CraftingQuality> qualities) => qualities?.Any(x => x?.id == id) == true;
                if (liquid)
                    return Liquids.Registry?.Any(x => Matches(x.Value?.qualities) &&
                        (IsActiveTarget || ContentPreflightCatalog.StartupLiquids?.Contains(x.Key) == true ||
                         CustomLiquidRegistry.Contains(x.Key))) == true;
                var items = IsActiveTarget ? Item.GlobalItems : ContentPreflightCatalog.Items;
                return items?.Values.Any(info => Matches(info?.qualities)) == true;
            }

            private bool CanSupplyQuality(string itemId) => _batch.ContainsKey(Key("item", itemId)) ||
                CustomItemRegistry.Contains(itemId) || ContentPreflightCatalog.Items?.ContainsKey(itemId) == true ||
                (IsActiveTarget && Item.GlobalItems?.ContainsKey(itemId) == true) ||
                (_withCcl && CclContentBackend.ContainsRecipeReference(itemId, false));

            private void CheckReference(ContentPreflightDefinition definition, string id, bool liquid, string path)
            {
                string kind = liquid ? "liquid" : "item";
                if (!ContentRegistrationResult.IsValidId(id))
                {
                    Add(definition, "InvalidReference", path, Error, $"Provide a valid {kind} ID.");
                    return;
                }
                if (_batch.TryGetValue(Key(kind, id), out var staged))
                {
                    if (staged.Id != id)
                        Add(definition, "ReferenceCase", path, Error, $"Use the exact {kind} ID '{staged.Id}'.");
                    return;
                }

                if (liquid && CustomLiquidRegistry.TryGetIdentity(id, out var liquidIdentity))
                {
                    if (liquidIdentity.id != id) Add(definition, "ReferenceCase", path, Error, $"Use the exact liquid ID '{liquidIdentity.id}'.");
                    return;
                }
                if (!liquid && CustomItemRegistry.TryGet(id, out var item))
                {
                    if (item.Id != id) Add(definition, "ReferenceCase", path, Error, $"Use the exact item ID '{item.Id}'.");
                    else if (_withCcl && !IsActiveTarget && CclContentBackend.GetItemTemplateError(item.TemplateId,
                        item.Info, Resources.Load<GameObject>(item.TemplateId), item.Info.wearable,
                        (item.Info as LiquidItemInfo)?.capacity ?? 0f, item.ContainerSettings != null, item.Advanced) is string error)
                        Add(definition, "ReferenceBackend", path, Error, $"Item '{id}' cannot be provided in this target. {error}");
                    return;
                }
                if (CclContentBackend.ContainsRecipeReference(id, liquid))
                {
                    if (!_withCcl)
                        Add(definition, "ExternalReferencePending", path, Pending, $"'{id}' is currently supplied by CUCoreLib. Verify a standalone provider.");
                    return;
                }
                bool native = liquid ? ContentPreflightCatalog.StartupLiquids?.Contains(id) == true :
                    ContentPreflightCatalog.Items?.ContainsKey(id) == true ||
                    (Resources.Load<GameObject>(id)?.GetComponent<Item>() != null);
                if (native) return;

                bool catalogReady = liquid ? Liquids.Registry != null :
                    (_registration ? Item.GlobalItems != null : ContentPreflightCatalog.Items != null);
                bool observed = liquid ? Liquids.Registry?.ContainsKey(id) == true : Item.GlobalItems?.ContainsKey(id) == true;
                if (observed && IsActiveTarget) return;
                if (!catalogReady || observed || _unknownDependencies)
                    Add(definition, "ExternalReferencePending", path, Pending, $"Verify the provider of {kind} '{id}' when this target's content is ready.");
                else
                    Add(definition, "UnknownReference", path, Error, $"Unknown {kind} '{id}'. Check the ID or include its definition in the batch.");
            }

            private void Add(ContentPreflightDefinition definition, string code, string path, ContentPreflightSeverity severity, string message) =>
                _diagnostics.Add(new ContentPreflightDiagnostic(code, definition.Kind, definition.Id ?? definition.Recipe?.result.id,
                    definition.Owner, path, severity, message));

            private static string Key(string kind, string id) => kind + "\0" + id;
        }
    }
}
