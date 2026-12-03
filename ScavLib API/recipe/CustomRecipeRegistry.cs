using System;
using System.Collections.Generic;
using System.Linq;
using ScavLib.compat.casmp;
using ScavLib.compat.ccl;
using ScavLib.content;
using ScavLib.item;
using UnityEngine;

namespace ScavLib.recipe
{
    /// <summary>Publishes recipes after their content and the native recipe list are available.</summary>
    public static class CustomRecipeRegistry
    {
        private static readonly List<(RecipeBuilder builder, Recipe recipe, string id, string owner)> _pending
            = new List<(RecipeBuilder, Recipe, string, string)>();
        private static readonly List<Recipe> _standaloneRecipes = new List<Recipe>();
        private static readonly Dictionary<Recipe, NamedRecipe> _nativeNamed = new Dictionary<Recipe, NamedRecipe>();
        private static readonly Dictionary<string, NamedRecipe> _nativeNamedById =
            new Dictionary<string, NamedRecipe>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<RecipeResult> _nativeResultsWithCcl = new HashSet<RecipeResult>();
        private static readonly HashSet<Recipe> _cclTemplates = new HashSet<Recipe>();
        private static readonly Dictionary<string, string> _owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, NamedRecipe> _namedCclRecipes =
            new Dictionary<string, NamedRecipe>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<Recipe, NamedRecipe> _variantGroup = new Dictionary<Recipe, NamedRecipe>();
        private static readonly List<NamedRecipe> _variants = new List<NamedRecipe>();
        private static readonly Dictionary<Recipe, NamedRecipe> _roomNamed = new Dictionary<Recipe, NamedRecipe>();
        private static readonly Dictionary<string, NamedRecipe> _roomNamedById =
            new Dictionary<string, NamedRecipe>(StringComparer.OrdinalIgnoreCase);

        internal sealed class NamedRecipe
        {
            internal readonly string Id;
            internal readonly string Owner;
            internal readonly Recipe Template;
            internal readonly NamedRecipe Anchor;
            internal Recipe Recipe => CclContentBackend.ResolveRecipe(Template);

            internal NamedRecipe(string id, string owner, Recipe recipe, NamedRecipe anchor = null)
            {
                Id = id;
                Owner = owner;
                Template = recipe;
                Anchor = anchor;
            }

            internal IEnumerable<Recipe> RuleTargets()
            {
                yield return Template;
                var published = Recipe;
                if (!ReferenceEquals(published, Template)) yield return published;
            }
        }

        internal static bool IsReady => CustomItemRegistry.ItemsInitialized && Item.GlobalItems != null &&
            Liquids.Registry != null && Recipes.recipes != null;

        internal static void RetireReloadRecipes(string owner, string[] ids, ContentReloadTransaction transaction)
        {
            if (ids.Length == 0) return;
            var names = CclContentBackend.Selected ? _namedCclRecipes : _nativeNamedById;
            var retiring = ids.Select(id => names.TryGetValue(id, out var entry) &&
                string.Equals(entry.Owner, owner, StringComparison.OrdinalIgnoreCase) ? entry : null)
                .Where(entry => entry != null).ToArray();
            var removed = new HashSet<NamedRecipe>(retiring);
            if (removed.Count == 0) return;
            foreach (var variant in _variants)
                if (removed.Contains(variant.Anchor) && !removed.Contains(variant))
                    throw new InvalidOperationException($"recipe.{variant.Id}: Its original formula is being retired.");

            var recipes = Recipes.recipes;
            var originalOrder = recipes.ToArray();
            var replacements = new Dictionary<Recipe, Recipe>();
            var live = retiring.ToDictionary(entry => entry, entry => entry.Recipe);
            if (CclContentBackend.Selected)
            {
                var retiredTemplates = new HashSet<Recipe>(retiring.Where(entry => entry.Anchor == null).Select(entry => entry.Template));
                var retained = _cclTemplates.Where(recipe => !retiredTemplates.Contains(recipe))
                    .ToDictionary(template => template, CclContentBackend.ResolveRecipe);
                CclContentBackend.PruneReloadRecipes(owner, retiredTemplates);
                foreach (var entry in retained)
                {
                    var current = CclContentBackend.ResolveRecipe(entry.Key);
                    if (ReferenceEquals(current, entry.Value)) continue;
                    current.hasMadeBefore = entry.Value.hasMadeBefore;
                    replacements[entry.Value] = current;
                }
            }
            foreach (var entry in retiring)
            {
                recipes.Remove(live[entry]);
                _owners.Remove(entry.Id);
                names.Remove(entry.Id);
                _nativeNamed.Remove(entry.Template);
                _standaloneRecipes.Remove(entry.Template);
                _cclTemplates.Remove(entry.Template);
                _variantGroup.Remove(live[entry]);
                _variants.Remove(entry);
                _nativeResultsWithCcl.Remove(live[entry].result);
            }
            OnRecipeListReady();

            Recipe Resolve(Recipe recipe) => replacements.TryGetValue(recipe, out var next) ? next : recipe;
            var currentRecipes = new HashSet<Recipe>(recipes);
            var order = originalOrder.Select(Resolve).Where(currentRecipes.Remove)
                .Concat(recipes.Where(currentRecipes.Contains)).ToArray();
            recipes.Clear();
            recipes.AddRange(order);
            for (int i = 0; i < recipes.Count; i++) recipes[i].index = i;

            var camera = PlayerCamera.main;
            if (camera)
            {
                int selected = camera.selectedRecipe;
                int? pinned = camera.pinnedRecipe;
                var pin = HarmonyLib.AccessTools.PropertySetter(typeof(PlayerCamera), nameof(PlayerCamera.pinnedRecipe));
                int Remap(int index) => index >= 0 && index < originalOrder.Length ? recipes.IndexOf(Resolve(originalOrder[index])) : -1;
                transaction.Add(() =>
                {
                    if (!camera) return;
                    camera.selectedRecipe = selected;
                    pin?.Invoke(camera, new object[] { pinned });
                });
                camera.selectedRecipe = Math.Max(0, Remap(selected));
                int remapped = pinned.HasValue ? Remap(pinned.Value) : -1;
                pin?.Invoke(camera, new object[] { remapped >= 0 ? (int?)remapped : null });
            }
        }

        internal static void CaptureReload(ContentReloadTransaction transaction, IEnumerable<ContentPreflightDefinition> entries)
        {
            transaction.Capture(_standaloneRecipes);
            transaction.Capture(_owners);
            transaction.Capture(_nativeNamed);
            transaction.Capture(_nativeNamedById);
            transaction.Capture(_namedCclRecipes);
            transaction.Capture(_variantGroup);
            transaction.Capture(_variants);
            transaction.Capture(_nativeResultsWithCcl);
            transaction.Capture(_cclTemplates);
            CclContentBackend.CaptureRecipeCopies(transaction, _cclTemplates);
            foreach (var recipe in Recipes.recipes)
            {
                int index = recipe.index;
                transaction.Add(() => recipe.index = index);
            }
            foreach (var recipe in entries.Where(entry => entry.PreviousRecipe != null)
                .SelectMany(entry => TryGetNamed(entry.Id, out var named) ? named.RuleTargets() : new[] { entry.PreviousRecipe }))
            {
                var rules = (recipe.INT, recipe.category, recipe.specialKnown, recipe.isRepair, recipe.result.dontDrainResultLiquid);
                var ignoredIds = recipe.items.Select(item => item.ignoredId).ToArray();
                var access = RecipeAccess.Get(recipe);
                transaction.Add(() =>
                {
                    (recipe.INT, recipe.category, recipe.specialKnown, recipe.isRepair, recipe.result.dontDrainResultLiquid) = rules;
                    for (int i = 0; i < ignoredIds.Length; i++) recipe.items[i].ignoredId = ignoredIds[i];
                    RecipeAccess.Set(recipe, access);
                });
            }
        }

        internal static ContentRegistrationResult Register(RecipeBuilder builder, Recipe recipe, string id, string owner)
        {
            if (id != null)
            {
                if (GetOwner(id) is string existing)
                    return ContentRegistrationResult.Failed("recipe", id, owner,
                        $"Recipe ID is already registered or pending for '{existing ?? "<unknown>"}'.", "id", "IdConflict");
                _owners.Add(id, owner);
            }

            if (IsReady)
                return Publish(recipe, id, owner);

            _pending.Add((builder, recipe, id, owner));
            return ContentRegistrationResult.Pending.ForContent("recipe", id ?? recipe.result.id, owner);
        }

        internal static ContentRegistrationResult RegisterInBatch(ContentPreflightDefinition definition)
        {
            var recipe = definition.Recipe;
            string id = definition.Id;
            string owner = definition.Owner;
            if (definition.PreviousRecipe == null)
            {
                if (GetOwner(id) is string existing)
                    return ContentRegistrationResult.Failed("recipe", id, owner, $"The ID is now reserved by '{existing}'.", "id", "IdConflict");
                _owners.Add(id, owner);
                return Publish(recipe, id, owner);
            }

            if (!TryGetNamed(id, out var published) || !ReferenceEquals(published.Recipe, definition.PreviousRecipe) ||
                !Recipes.recipes.Contains(published.Recipe))
                return ContentRegistrationResult.Failed("recipe", id, owner, "The original recipe is unavailable.", "id", "MissingUpdateTarget");

            // Keep the current progress and carry updated rules into future CCL copies.
            foreach (var target in published.RuleTargets())
            {
                target.INT = recipe.INT;
                target.category = recipe.category;
                target.specialKnown = recipe.specialKnown;
                target.isRepair = recipe.isRepair;
                target.result.dontDrainResultLiquid = recipe.result.dontDrainResultLiquid;
                if (RecipeAccess.Get(recipe) != null) RecipeAccess.Copy(recipe, target);
                foreach (var ingredient in target.items)
                    ingredient.ignoredId = target.isRepair ? "" : target.result.id;
            }
            if (RecipeAccess.Get(recipe) != null) TogetherRecipeVariants.PublishChanges();
            return ContentRegistrationResult.Registered.ForContent("recipe", id, owner);
        }

        internal static ContentRegistrationResult Publish(Recipe recipe, string id, string owner)
        {
            string error;
            string path = "backend";
            string code = "BackendUnavailable";
            try
            {
                var access = RecipeAccess.Check(RecipeAccess.Get(recipe), id, CraftingTabs.IsRegistered);
                if (access.Path != null)
                {
                    if (id != null) _owners.Remove(id);
                    return ContentRegistrationResult.Failed("recipe", id ?? recipe.result.id, owner, access.Message, access.Path, access.Code);
                }
                error = CclContentBackend.UnavailableReason;
                if (error == null)
                {
                    error = ValidateReferences(recipe, out path);
                    code = "UnknownReference";
                }
                if (error == null && Recipes.recipes.Any(existing => IsEquivalent(recipe, existing)))
                {
                    error = "An equivalent recipe is already in the game list.";
                    path = "formula";
                    code = "RecipeConflict";
                }
                if (error == null)
                {
                    if (CclContentBackend.Selected)
                    {
                        error = PublishWithCcl(recipe, id, owner);
                        path = "backend";
                        code = "BackendRejected";
                    }
                    else
                    {
                        AddToGameList(recipe);
                        _standaloneRecipes.Add(recipe);
                        if (id != null)
                        {
                            var named = new NamedRecipe(id, owner, recipe);
                            _nativeNamed.Add(recipe, named);
                            _nativeNamedById.Add(id, named);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex.GetBaseException().Message;
                path = "registration";
                code = "RegistrationFailed";
            }

            if (error != null)
            {
                if (id != null) _owners.Remove(id);
                return ContentRegistrationResult.Failed("recipe", id ?? recipe.result.id, owner, error, path, code);
            }

            ScavLibPlugin.Log?.LogInfo($"[CustomRecipeRegistry] Registered recipe '{id ?? recipe.result.id}' " +
                $"(owner: {owner ?? "<none>"}, output: {recipe.result.id}, index: {CclContentBackend.ResolveRecipe(recipe).index}).");
            if (RecipeEdits.Apply(CclContentBackend.ResolveRecipe(recipe))) RecipeEdits.Refresh();
            if (RecipeAccess.Get(recipe) != null) TogetherRecipeVariants.PublishChanges();
            return ContentRegistrationResult.Registered.ForContent("recipe", id ?? recipe.result.id, owner);
        }

        internal static bool UsesNativeResultRules(RecipeResult result) => _nativeResultsWithCcl.Contains(result);

        private static string PublishWithCcl(Recipe recipe, string id, string owner)
        {
            var anchor = FindCclVariantAnchor(recipe, id, owner);
            if (anchor != null)
            {
                if (!TogetherRecipeVariants.Available)
                    return "The Together recipe variant adapter could not start. Use a supported Together version.";
                var variant = new NamedRecipe(id, owner, recipe, anchor);
                _namedCclRecipes.Add(id, variant);
                _variants.Add(variant);
                _variantGroup[anchor.Recipe] = anchor;
                _variantGroup.Add(recipe, variant);
                AddToGameList(recipe);
                TogetherRecipeVariants.PublishChanges();
                ScavLibPlugin.Log?.LogInfo($"[CustomRecipeRegistry] SLA published variant '{id}' after CUCoreLib recipe '{anchor.Id}'.");
            }
            else
            {
                if (!CclContentBackend.TryRegisterRecipe(recipe, owner, out var error)) return error;
                if (CclContentBackend.UsesRecipeCopies) _cclTemplates.Add(recipe);
                if (id != null) _namedCclRecipes.Add(id, new NamedRecipe(id, owner, recipe));
            }
            _nativeResultsWithCcl.Add(CclContentBackend.ResolveRecipe(recipe).result);
            return null;
        }

        internal static NamedRecipe FindCclVariantAnchor(Recipe recipe, string id, string owner)
        {
            if (id == null || !CclContentBackend.TryGetRecipeOwner(recipe, out var cclOwner) ||
                !string.Equals(owner, cclOwner, StringComparison.OrdinalIgnoreCase)) return null;
            return _namedCclRecipes.Values.FirstOrDefault(known => known.Anchor == null &&
                Recipes.recipes?.Contains(known.Recipe) == true &&
                CanShareCclFormula(recipe, id, owner, known.Template, known.Id, known.Owner));
        }

        internal static bool CanShareCclFormula(Recipe recipe, string id, string owner,
            Recipe earlier, string earlierId, string earlierOwner) =>
            ContentRegistrationResult.IsValidId(id) && ContentRegistrationResult.IsValidId(earlierId) &&
            !string.Equals(id, earlierId, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(owner) &&
            string.Equals(owner, earlierOwner, StringComparison.OrdinalIgnoreCase) &&
            IsEquivalent(recipe, earlier, compareRules: false) && !IsEquivalent(recipe, earlier);

        internal static IEnumerable<NamedRecipe> TogetherRecipes => (CclContentBackend.Selected
            ? _namedCclRecipes.Values.Where(entry => _variantGroup.ContainsKey(entry.Recipe) ||
                network.RoomContent.SharesRecipe(entry.Id) || RecipeAccess.Get(entry.Recipe) != null)
            : _nativeNamed.Values).Concat(VanillaRecipeEdits.TogetherRecipes);

        internal static bool TryGetTogetherRecipe(Recipe recipe, out NamedRecipe entry) =>
            _roomNamed.TryGetValue(recipe, out entry) ||
            VanillaRecipeEdits.TryGet(recipe, out entry) ||
            (CclContentBackend.Selected ? _variantGroup : _nativeNamed).TryGetValue(recipe, out entry) ||
            (CclContentBackend.Selected && RecipeAccess.Get(recipe) != null && TryGetByRecipe(recipe, out entry));

        internal static bool TryGetTogetherRecipe(string id, out NamedRecipe entry) => VanillaRecipeEdits.TryGet(id, out entry) ||
            (CclContentBackend.Selected
                ? _namedCclRecipes.TryGetValue(id, out entry) &&
                    (_variantGroup.ContainsKey(entry.Recipe) || network.RoomContent.SharesRecipe(id) || RecipeAccess.Get(entry.Recipe) != null)
                : _nativeNamedById.TryGetValue(id, out entry));

        private static bool TryGetByRecipe(Recipe recipe, out NamedRecipe entry)
        {
            entry = _namedCclRecipes.Values.FirstOrDefault(candidate => ReferenceEquals(candidate.Recipe, recipe));
            return entry != null;
        }

        internal static bool TryGetNamed(string id, out NamedRecipe entry) =>
            (CclContentBackend.Selected ? _namedCclRecipes : _nativeNamedById).TryGetValue(id, out entry) ||
            _roomNamedById.TryGetValue(id, out entry);

        internal static Action InstallRoom(string id, string owner, Recipe recipe)
        {
            if (GetOwner(id) != null ||
                Recipes.recipes.Any(existing => IsEquivalent(recipe, existing))) return null;
            string issue = ValidateReferences(recipe, out string path);
            if (issue != null) throw new InvalidOperationException($"{path}: {issue}");
            var entry = new NamedRecipe(id, owner, recipe);
            AddToGameList(recipe);
            _roomNamed.Add(recipe, entry);
            _roomNamedById.Add(id, entry);
            if (CclContentBackend.Selected) _nativeResultsWithCcl.Add(recipe.result);
            return () =>
            {
                _roomNamed.Remove(recipe);
                _roomNamedById.Remove(id);
                _nativeResultsWithCcl.Remove(recipe.result);
                var recipes = Recipes.recipes;
                if (recipes == null) return;
                int index = recipes.IndexOf(recipe);
                if (index < 0) return;
                recipes.RemoveAt(index);
                for (int i = index; i < recipes.Count; i++) recipes[i].index = i;
            };
        }

        internal static string ValidateReferences(Recipe recipe, out string path)
        {
            foreach (var (id, isLiquid, field, result) in ExactReferences(recipe))
            {
                if (!ContainsReference(id, isLiquid))
                {
                    path = field;
                    return $"Unknown {(isLiquid ? "liquid" : "item")} {(result ? "result" : "ingredient")} '{id}'.";
                }
            }
            path = null;
            return null;
        }

        internal static IEnumerable<(string id, bool liquid, string path, bool result)> ExactReferences(Recipe recipe)
        {
            yield return (recipe.result.id, recipe.result.isLiquid, "result.id", true);
            for (int i = 0; i < recipe.items.Count; i++)
            {
                var ingredient = recipe.items[i];
                if (ingredient.specific)
                    yield return (ingredient.specificId, ingredient.isLiquid, $"ingredients[{i}].specificId", false);
            }
        }

        internal static bool ContainsReference(string id, bool liquid) => !string.IsNullOrEmpty(id) &&
            (CclContentBackend.ContainsRecipeReference(id, liquid) || (liquid
                ? Liquids.Registry.ContainsKey(id)
                : Item.GlobalItems.ContainsKey(id) || PrefabTemplateCache.Resolve(id) is GameObject));

        internal static bool IsEquivalent(Recipe requested, Recipe existing, bool compareRules = true, bool compareInt = true)
        {
            var a = requested.result;
            var b = existing?.result;
            var comparison = compareRules ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (b == null || !string.Equals(a.id, b.id, comparison) || a.amount != b.amount || a.isLiquid != b.isLiquid ||
                !a.resultCondition.Equals(b.resultCondition) ||
                (compareRules && (a.dontDrainResultLiquid != b.dontDrainResultLiquid ||
                    requested.isRepair != existing.isRepair || (compareInt && requested.INT != existing.INT))) ||
                requested.items.Count != existing.items?.Count)
                return false;

            return requested.items.Zip(existing.items, (first, second) => IngredientsMatch(first, second, comparison)).All(match => match);
        }

        private static bool IngredientsMatch(RecipeItem a, RecipeItem b, StringComparison comparison)
        {
            if (b == null || a.specific != b.specific || a.isLiquid != b.isLiquid ||
                a.destroyItem != b.destroyItem || !a.minimumCondition.Equals(b.minimumCondition))
                return false;

            return a.specific ? string.Equals(a.specificId, b.specificId, comparison) :
                string.Equals(a.quality?.id, b.quality?.id, comparison) && a.quality?.amount == b.quality?.amount;
        }

        internal static void OnRecipeListReady()
        {
            if (Recipes.recipes == null) return;
            bool rebindCopies = CclContentBackend.UsesRecipeCopies;
            if (rebindCopies)
            {
                _variantGroup.Clear();
                _nativeResultsWithCcl.Clear();
                foreach (var template in _cclTemplates)
                {
                    var published = CclContentBackend.ResolveRecipe(template);
                    if (Recipes.recipes.Contains(published)) _nativeResultsWithCcl.Add(published.result);
                }
            }
            foreach (var recipe in _standaloneRecipes)
            {
                if (!Recipes.recipes.Contains(recipe)) AddToGameList(recipe);
            }
            foreach (var variant in _variants)
            {
                var anchor = variant.Anchor.Recipe;
                if (!Recipes.recipes.Contains(anchor)) continue;
                var recipe = variant.Recipe;
                if (!Recipes.recipes.Contains(recipe))
                {
                    if (rebindCopies) recipe.hasMadeBefore = false;
                    AddToGameList(recipe);
                }
                if (rebindCopies)
                {
                    _variantGroup[anchor] = variant.Anchor;
                    _variantGroup[recipe] = variant;
                    _nativeResultsWithCcl.Add(recipe.result);
                }
            }
            FlushPending();
            foreach (var recipe in _roomNamed.Keys)
            {
                if (!Recipes.recipes.Contains(recipe) && !Recipes.recipes.Any(existing => IsEquivalent(recipe, existing)))
                    AddToGameList(recipe);
                if (rebindCopies && Recipes.recipes.Contains(recipe)) _nativeResultsWithCcl.Add(recipe.result);
            }
        }

        internal static void FlushPending()
        {
            if (!IsReady) return;
            if (_pending.Count != 0)
            {
                var pending = _pending.ToArray();
                _pending.Clear();
                foreach (var (builder, recipe, id, owner) in pending)
                    builder.Publish(recipe, id, owner);
            }
            ContentBatch.FlushPending();
            VanillaRecipeEdits.ApplyPending();
            RecipeEdits.ApplyCatalog();
        }

        private static void AddToGameList(Recipe recipe)
        {
            recipe.index = Recipes.recipes.Count;
            foreach (var ingredient in recipe.items)
                ingredient.ignoredId = recipe.isRepair ? "" : recipe.result.id;
            Recipes.recipes.Add(recipe);
        }

        public static int PendingCount => _pending.Count;

        /// <summary>Returns the owner of a named SLA recipe, including pending registrations.</summary>
        public static string GetOwner(string id) => _owners.TryGetValue(id ?? "", out var owner) ? owner :
            _roomNamedById.TryGetValue(id ?? "", out var room) ? room.Owner : VanillaRecipeEdits.GetOwner(id);
    }
}
