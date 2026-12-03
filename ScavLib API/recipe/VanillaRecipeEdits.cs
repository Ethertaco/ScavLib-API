using System;
using System.Collections.Generic;
using System.Linq;
using ScavLib.compat.casmp;
using ScavLib.content;

namespace ScavLib.recipe
{
    /// <summary>Changes a uniquely selected stock recipe each time the game builds its recipe list.</summary>
    public sealed class RecipeEditBuilder
    {
        private readonly string _owner, _id, _result;
        private readonly bool _liquid;
        private readonly List<(int Index, string Id, bool Liquid, bool Quality)> _matches =
            new List<(int, string, bool, bool)>();
        private readonly Dictionary<int, RecipeItem> _replacements = new Dictionary<int, RecipeItem>();
        private int? _amount, _intelligence, _originalAmount, _ingredientCount;
        private Recipes.RecipeCategory? _category;
        private string _tab, _lockedMessage;
        private Func<Body, bool> _unlock;

        private RecipeEditBuilder(string id, string owner, string result, bool liquid)
        { _id = id; _owner = owner; _result = result; _liquid = liquid; }

        public static RecipeEditBuilder ForVanilla(string id, string owner, string resultId, bool liquid = false) =>
            new RecipeEditBuilder(id, owner, resultId, liquid);

        public string Id => CraftingTabs.QualifyId(_owner, _id);
        public ContentRegistrationResult RegistrationResult { get; internal set; }

        public RecipeEditBuilder MatchIngredient(int index, string id, bool liquid = false)
        { _matches.Add((index, id, liquid, false)); return this; }

        public RecipeEditBuilder MatchQuality(int index, string id, bool liquid = false)
        { _matches.Add((index, id, liquid, true)); return this; }

        public RecipeEditBuilder MatchAmount(int amount) { _originalAmount = amount; return this; }
        public RecipeEditBuilder MatchIngredientCount(int count) { _ingredientCount = count; return this; }
        public RecipeEditBuilder Amount(int amount) { _amount = amount; return this; }
        public RecipeEditBuilder RequireINT(int value) { _intelligence = value; return this; }
        public RecipeEditBuilder Category(Recipes.RecipeCategory category) { _category = category; return this; }
        public RecipeEditBuilder InCraftingTab(string id) { _tab = id ?? ""; return this; }

        public RecipeEditBuilder UnlockWhen(Func<Body, bool> condition, string lockedMessage)
        { _unlock = condition ?? throw new ArgumentNullException(nameof(condition)); _lockedMessage = lockedMessage; return this; }

        public RecipeEditBuilder ReplaceIngredient(int index, string id, float condition = .9f, bool destroy = true, bool liquid = false)
        { _replacements[index] = new RecipeItem(condition) { specific = true, specificId = id, destroyItem = destroy, isLiquid = liquid }; return this; }

        public RecipeEditBuilder ReplaceQuality(int index, string id, float amount = 1, float condition = 0,
            bool destroy = true, bool liquid = false)
        { _replacements[index] = new RecipeItem(condition) { quality = new CraftingQuality(id, amount), destroyItem = destroy, isLiquid = liquid }; return this; }

        internal ContentPreflightDefinition SnapshotForPreflight() =>
            new ContentPreflightDefinition("recipeEdit", Id, _owner) { RecipeEdit = Snapshot(), AlreadyAccepted = RegistrationResult.Accepted };

        private Definition Snapshot() => new Definition(this, Id, ContentRegistrationResult.ResolveOwner(_owner), _result, _liquid,
            _matches.ToArray(), new Dictionary<int, RecipeItem>(_replacements), _amount, _intelligence, _originalAmount, _ingredientCount,
            _category, _tab == null && _unlock == null ? null : new RecipeAccess.Rules(_tab, _unlock, _lockedMessage));

        public ContentRegistrationResult Register()
        {
            ContentReloadTransaction.RequirePublication();
            if (!RegistrationResult.Accepted) RegistrationResult = VanillaRecipeEdits.Register(Snapshot());
            return RegistrationResult;
        }

        internal sealed class Definition
        {
            internal readonly RecipeEditBuilder Builder;
            internal readonly string Id, Owner, Result;
            internal readonly bool Liquid;
            internal readonly (int Index, string Id, bool Liquid, bool Quality)[] Matches;
            internal readonly Dictionary<int, RecipeItem> Replacements;
            internal readonly int? Amount, Int, OriginalAmount, IngredientCount;
            internal readonly Recipes.RecipeCategory? Category;
            internal readonly RecipeAccess.Rules Access;

            internal Definition(RecipeEditBuilder builder, string id, string owner, string result, bool liquid,
                (int, string, bool, bool)[] matches, Dictionary<int, RecipeItem> replacements, int? amount, int? intelligence,
                int? originalAmount, int? ingredientCount, Recipes.RecipeCategory? category, RecipeAccess.Rules access)
            {
                (Builder, Id, Owner, Result, Liquid, Matches, Replacements) = (builder, id, owner, result, liquid, matches, replacements);
                (Amount, Int, OriginalAmount, IngredientCount, Category, Access) = (amount, intelligence, originalAmount, ingredientCount, category, access);
            }
        }
    }

    internal static class VanillaRecipeEdits
    {
        private static readonly Dictionary<string, RecipeEditBuilder.Definition> Edits =
            new Dictionary<string, RecipeEditBuilder.Definition>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<Recipe, CustomRecipeRegistry.NamedRecipe> Active =
            new Dictionary<Recipe, CustomRecipeRegistry.NamedRecipe>();
        private static readonly Dictionary<string, CustomRecipeRegistry.NamedRecipe> ActiveById =
            new Dictionary<string, CustomRecipeRegistry.NamedRecipe>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> Attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static (Recipe Live, Recipe Original)[] Catalog;

        internal static IEnumerable<CustomRecipeRegistry.NamedRecipe> TogetherRecipes => ActiveById.Values;
        internal static bool TryGet(Recipe recipe, out CustomRecipeRegistry.NamedRecipe entry) => Active.TryGetValue(recipe, out entry);
        internal static bool TryGet(string id, out CustomRecipeRegistry.NamedRecipe entry) => ActiveById.TryGetValue(id, out entry);
        internal static string GetOwner(string id) => id != null && Edits.TryGetValue(id, out var edit) ? edit.Owner : null;

        internal static void Capture(Recipe[] recipes)
        {
            Active.Clear();
            ActiveById.Clear();
            Attempted.Clear();
            Catalog = recipes?.Select(recipe => (recipe, new Recipe
            {
                result = new RecipeResult { id = recipe.result.id, isLiquid = recipe.result.isLiquid, amount = recipe.result.amount },
                items = recipe.items.Select(item => new RecipeItem(item.minimumCondition)
                {
                    specific = item.specific, specificId = item.specificId, isLiquid = item.isLiquid,
                    quality = item.quality == null ? null : new CraftingQuality(item.quality.id, item.quality.amount)
                }).ToList()
            })).ToArray();
        }

        internal static (string Code, string Path, string Message) Check(RecipeEditBuilder.Definition edit,
            Func<string, bool> hasTab, out Recipe target)
        {
            target = null;
            if (!CraftingTabs.IsValidId(edit.Id)) return ("InvalidRecipeEdit", "id", "Provide an owner GUID and a simple edit ID.");
            if (!ContentRegistrationResult.IsValidId(edit.Result)) return ("InvalidRecipeEdit", "target.result", "Provide the original result ID.");
            if (edit.Matches.Any(match => match.Index < 0 || !ContentRegistrationResult.IsValidId(match.Id)))
                return ("InvalidRecipeEdit", "target.ingredients", "Use nonnegative ingredient indices and valid IDs.");
            if (edit.Amount <= 0 || edit.Amount > 100 || edit.OriginalAmount <= 0 || edit.IngredientCount < 0)
                return ("InvalidRecipeEdit", "amount", "Use a positive result amount up to 100 and a nonnegative ingredient count.");
            if (edit.Int < -100 || edit.Int > 100) return ("InvalidRecipeEdit", "intelligence", "Use an intelligence requirement from -100 to 100.");
            if (edit.Category.HasValue && !Enum.IsDefined(typeof(Recipes.RecipeCategory), edit.Category.Value))
                return ("InvalidRecipeEdit", "category", "Choose a native category or use InCraftingTab.");
            if (edit.Amount == null && edit.Int == null && edit.Category == null && edit.Replacements.Count == 0 && edit.Access == null)
                return ("InvalidRecipeEdit", "edit", "Provide at least one changed field or an unlock condition.");
            var access = RecipeAccess.Check(edit.Access, edit.Id, hasTab);
            if (access.Path != null) return access;
            foreach (var change in edit.Replacements)
            {
                var item = change.Value;
                if (change.Key < 0 || !ContentRegistrationResult.IsValidId(item.specific ? item.specificId : item.quality?.id) ||
                    !Nonnegative(item.minimumCondition) || (!item.specific && !Nonnegative(item.quality.amount)))
                    return ("InvalidIngredient", $"ingredients[{change.Key}]", "Use a valid ingredient and finite, nonnegative requirements.");
            }
            if (Catalog == null) return ("RecipeCatalogPending", "target", "Check the stock recipe after the game builds its tables.");
            var candidates = Catalog.Where(entry => Matches(edit, entry.Original)).ToArray();
            if (candidates.Length != 1) return (candidates.Length == 0 ? "MissingRecipeTarget" : "AmbiguousRecipeTarget", "target",
                $"Expected one stock recipe for '{edit.Result}', found {candidates.Length}. Specify its original ingredients or amount.");
            var live = candidates[0].Live;
            target = live;
            if (edit.Replacements.Keys.Any(index => index >= live.items.Count))
                return ("InvalidIngredient", "ingredients", "The replacement index is outside the live recipe's ingredient list.");
            return default;
        }

        private static bool Nonnegative(float value) => value >= 0f && !float.IsInfinity(value);

        private static bool Matches(RecipeEditBuilder.Definition edit, Recipe recipe) =>
            recipe.result.id == edit.Result && recipe.result.isLiquid == edit.Liquid &&
            (!edit.OriginalAmount.HasValue || recipe.result.amount == edit.OriginalAmount) &&
            (!edit.IngredientCount.HasValue || recipe.items.Count == edit.IngredientCount) && edit.Matches.All(match =>
            {
                if (match.Index >= recipe.items.Count) return false;
                var item = recipe.items[match.Index];
                return item.isLiquid == match.Liquid && (match.Quality ? !item.specific && item.quality?.id == match.Id :
                    item.specific && item.specificId == match.Id);
            });

        internal static ContentRegistrationResult Register(RecipeEditBuilder.Definition edit)
        {
            var issue = Check(edit, CraftingTabs.IsRegistered, out _);
            if (issue.Path != null && issue.Code != "RecipeCatalogPending") return Failure(edit, issue);
            if (CustomRecipeRegistry.GetOwner(edit.Id) != null)
                return Failure(edit, ("IdConflict", "id", "A recipe or edit already uses this ID."));
            Edits.Add(edit.Id, edit);
            if (!CustomRecipeRegistry.IsReady) return ContentRegistrationResult.Pending.ForContent("recipeEdit", edit.Id, edit.Owner);
            var registered = Apply(edit);
            if (!registered.Accepted) { Edits.Remove(edit.Id); Attempted.Remove(edit.Id); }
            return registered;
        }

        internal static void ApplyPending()
        {
            if (Catalog == null) return;
            foreach (var edit in Edits.Values.OrderBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase).ToArray())
            {
                if (Attempted.Contains(edit.Id)) continue;
                var result = Apply(edit);
                edit.Builder.RegistrationResult = result;
                if (result.Accepted) continue;
                Edits.Remove(edit.Id);
                Attempted.Remove(edit.Id);
                ScavLibPlugin.Log?.LogWarning($"[VanillaRecipeEdits] {result}");
            }
        }

        private static ContentRegistrationResult Apply(RecipeEditBuilder.Definition edit)
        {
            Attempted.Add(edit.Id);
            var issue = Check(edit, CraftingTabs.IsRegistered, out var recipe);
            if (issue.Path != null) return Failure(edit, issue);
            if (Active.TryGetValue(recipe, out var other))
                return Failure(edit, ("RecipeEditConflict", "target", $"Stock recipe already has an edit from '{other.Owner}'."));
            var items = recipe.items.ToList();
            foreach (var change in edit.Replacements)
            {
                var ingredient = change.Value;
                if (ingredient.specific && !CustomRecipeRegistry.ContainsReference(ingredient.specificId, ingredient.isLiquid))
                    return Failure(edit, ("UnknownReference", $"ingredients[{change.Key}].specificId", $"Unknown ingredient '{ingredient.specificId}'."));
                ingredient.ignoredId = recipe.isRepair ? "" : recipe.result.id;
                items[change.Key] = ingredient;
            }
            var proposed = new Recipe
            {
                INT = edit.Int ?? recipe.INT, items = items, isRepair = recipe.isRepair,
                result = new RecipeResult { id = recipe.result.id, isLiquid = recipe.result.isLiquid, resultCondition = recipe.result.resultCondition,
                    dontDrainResultLiquid = recipe.result.dontDrainResultLiquid, amount = edit.Amount ?? recipe.result.amount }
            };
            if (Recipes.recipes.Any(otherRecipe => otherRecipe != recipe && CustomRecipeRegistry.IsEquivalent(proposed, otherRecipe)))
                return Failure(edit, ("RecipeConflict", "formula", "This edit would duplicate an existing recipe."));
            recipe.INT = proposed.INT;
            recipe.items = items;
            recipe.result.amount = proposed.result.amount;
            recipe.category = edit.Category ?? recipe.category;
            RecipeAccess.Set(recipe, edit.Access);
            var named = new CustomRecipeRegistry.NamedRecipe(edit.Id, edit.Owner, recipe);
            Active.Add(recipe, named);
            ActiveById.Add(named.Id, named);
            TogetherRecipeVariants.PublishChanges();
            return ContentRegistrationResult.Registered.ForContent("recipeEdit", edit.Id, edit.Owner);
        }

        private static ContentRegistrationResult Failure(RecipeEditBuilder.Definition edit, (string Code, string Path, string Message) issue) =>
            ContentRegistrationResult.Failed("recipeEdit", edit.Id, edit.Owner, issue.Message, issue.Path, issue.Code);
    }
}
