using System.Collections.Generic;

using System;
using System.Linq;
using ScavLib.compat.ccl;
using ScavLib.content;

namespace ScavLib.recipe
{
    /// <summary>Defines a crafting recipe and its registration owner.</summary>
    /// <remarks>
    /// Use <see cref="Ingredient"/> to match a specific item or liquid ID.
    /// Use <see cref="IngredientByQuality"/> to match a crafting quality.
    /// </remarks>
    /// <example>
    /// Register the recipe after declaring the custom result item.
    /// <code>
    /// RecipeBuilder.Create("mymod_super_bandage", "MyMod")
    ///     .WithId("mymod_super_bandage_recipe")
    ///     .RequireINT(5)
    ///     .Category(Recipes.RecipeCategory.Medicine)
    ///     .Ingredient("bandage", minCondition: 0.9f)
    ///     .IngredientByQuality("disinfectant", amount: 30f, isLiquid: true)
    ///     .Register();
    /// </code>
    /// </example>
    public class RecipeBuilder
    {
        private readonly string _owner;
        private readonly Recipe _recipe;
        private string _id;
        private string _tabId, _lockedMessage;
        private Func<Body, bool> _unlock;

        /// <summary>The outcome of the most recent registration request.</summary>
        public ContentRegistrationResult RegistrationResult { get; private set; }

        private RecipeBuilder(string resultId, string owner, float resultCondition, int amount, bool isLiquid)
        {
            _owner = owner;
            _recipe = new Recipe
            {
                INT = 0,
                items = new List<RecipeItem>(),
                category = Recipes.RecipeCategory.Materials,
                result = new RecipeResult
                {
                    id = resultId,
                    amount = amount,
                    resultCondition = resultCondition,
                    isLiquid = isLiquid
                }
            };
        }

        public static RecipeBuilder Create(string resultId, string owner)
            => new RecipeBuilder(resultId, owner, 1f, 1, false);

        public static RecipeBuilder CreateLiquid(string resultId, string owner, float resultCondition)
            => new RecipeBuilder(resultId, owner, resultCondition, 1, true);

        public RecipeBuilder RequireINT(int level) { _recipe.INT = level; return this; }
        public RecipeBuilder Category(Recipes.RecipeCategory c) { _recipe.category = c; return this; }
        public RecipeBuilder Amount(int n) { _recipe.result.amount = n; return this; }
        public RecipeBuilder IsRepair(bool b = true) { _recipe.isRepair = b; return this; }

        /// <summary>Adds the recipe to an SLA tab while preserving its native fallback category.</summary>
        public RecipeBuilder InCraftingTab(string id) { _tabId = id ?? ""; return this; }

        /// <summary>Requires a player-specific condition in the crafting UI and at settlement.</summary>
        public RecipeBuilder UnlockWhen(Func<Body, bool> condition, string lockedMessage)
        { _unlock = condition ?? throw new ArgumentNullException(nameof(condition)); _lockedMessage = lockedMessage; return this; }

        private RecipeAccess.Rules Access => _tabId == null && _unlock == null ? null : new RecipeAccess.Rules(_tabId, _unlock, _lockedMessage);

        // Optional recipe flags

        /// <summary>
        /// If true, this recipe is always visible regardless of the player's
        /// INT skill (normally a recipe is hidden until INT reaches the
        /// recipe's required level minus 3). Use for "tutorial" or always-
        /// known recipes.
        /// </summary>
        public RecipeBuilder SpecialKnown(bool b = true)
        {
            _recipe.specialKnown = b;
            return this;
        }

        /// <summary>
        /// If true, the result item's WaterContainerItem (if any) is NOT
        /// drained when the recipe is crafted. Default behavior (vanilla)
        /// is to drain the resulting container so it spawns empty. Set this
        /// to keep liquids that the recipe explicitly produces.
        /// </summary>
        public RecipeBuilder DontDrainResultLiquid(bool b = true)
        {
            _recipe.result.dontDrainResultLiquid = b;
            return this;
        }

        /// <summary>
        /// Add an ingredient matched by exact item id (specific = true).
        ///
        /// For SOLID items, minCondition is the durability threshold AND the amount
        /// consumed (UseItem does item.condition -= minimumCondition). 0.9f is the
        /// common vanilla "consume one" value; 0f means "any condition, consume 0".
        ///
        /// For LIQUIDS (isLiquid = true), minCondition is the mL amount required /
        /// drained of that specific liquid id.
        /// </summary>
        public RecipeBuilder Ingredient(string specificId, float minCondition = 0.9f,
                                        bool destroy = true, bool isLiquid = false)
        {
            _recipe.items.Add(new RecipeItem(minCondition)
            {
                specific = true,                 // <-- required so RecipeItem uses specificId
                specificId = specificId,
                minimumCondition = minCondition,
                destroyItem = destroy,
                isLiquid = isLiquid
            });
            return this;
        }

        /// <summary>
        /// Add an ingredient matched by a CraftingQuality tag (specific = false).
        /// The amount doubles as the quality requirement (e.g. "water", 50f).
        /// </summary>
        public RecipeBuilder IngredientByQuality(string qualityId, float amount = 1f,
                                                 bool destroy = true, bool isLiquid = false,
                                                 float minCondition = 0f)
        {
            _recipe.items.Add(new RecipeItem(amount)
            {
                specific = false,                // <-- explicit: match by quality
                quality = new CraftingQuality(qualityId, amount),
                minimumCondition = minCondition,
                destroyItem = destroy,
                isLiquid = isLiquid
            });
            return this;
        }

        /// <summary>Assigns a unique SLA registration ID independent of the recipe's output.</summary>
        public RecipeBuilder WithId(string id)
        {
            if (RegistrationResult.Accepted)
                throw new System.InvalidOperationException("An accepted recipe cannot change its registration ID.");
            _id = id;
            return this;
        }

        internal ContentPreflightDefinition SnapshotForPreflight()
        {
            var definition = SnapshotRecipe();
            RecipeAccess.Set(definition.Recipe, Access);
            return definition;
        }

        private ContentPreflightDefinition SnapshotRecipe() => new ContentPreflightDefinition("recipe", _id, _owner)
        {
            AlreadyAccepted = RegistrationResult.Accepted,
            OriginalRecipe = CclContentBackend.ResolveRecipe(_recipe),
            Recipe = new Recipe
            {
                INT = _recipe.INT,
                isRepair = _recipe.isRepair,
                specialKnown = _recipe.specialKnown,
                category = _recipe.category,
                result = new RecipeResult
                {
                    id = _recipe.result.id,
                    amount = _recipe.result.amount,
                    isLiquid = _recipe.result.isLiquid,
                    resultCondition = _recipe.result.resultCondition,
                    dontDrainResultLiquid = _recipe.result.dontDrainResultLiquid
                },
                items = _recipe.items.Select(x => new RecipeItem(x.minimumCondition)
                {
                    specific = x.specific,
                    specificId = x.specificId,
                    isLiquid = x.isLiquid,
                    destroyItem = x.destroyItem,
                    quality = x.quality == null ? null : new CraftingQuality(x.quality.id, x.quality.amount)
                }).ToList()
            }
        };

        public bool Register() => Register(out _);

        public bool Register(out string error)
        {
            if (ContentReloadTransaction.RegistrationBatch is ContentReloadBatch batch)
            {
                batch.Add(this);
                RegistrationResult = ContentRegistrationResult.Pending.ForContent("recipe", _id, batch.Owner);
                error = null;
                return true;
            }
            ContentReloadTransaction.RequirePublication();
            if (!RegistrationResult.Accepted)
            {
                if (!ContentRegistrationResult.IsValidId(_recipe.result.id) ||
                    (_id != null && !ContentRegistrationResult.IsValidId(_id)))
                    RegistrationResult = Failed("Recipe and result IDs must be non-empty and have no surrounding whitespace.",
                        !ContentRegistrationResult.IsValidId(_recipe.result.id) ? "result.id" : "id", "InvalidId");
                else if (string.IsNullOrWhiteSpace(_owner))
                    RegistrationResult = Failed(ContentRegistrationResult.MissingOwnerError, "owner", "MissingOwner");
                else if (CclContentBackend.UnavailableReason is string reason)
                    RegistrationResult = Failed(reason, "backend", "BackendUnavailable");
                else
                {
                    RecipeAccess.Set(_recipe, Access);
                    RegistrationResult = CustomRecipeRegistry.Register(this, _recipe, _id, ContentRegistrationResult.ResolveOwner(_owner));
                }
            }
            error = RegistrationResult.Error;
            return RegistrationResult.Accepted;
        }

        internal void Publish(Recipe recipe, string id, string owner) =>
            RegistrationResult = CustomRecipeRegistry.Publish(recipe, id, owner);

        private ContentRegistrationResult Failed(string reason, string path, string code) =>
            ContentRegistrationResult.Failed("recipe", _id ?? _recipe.result.id, _owner, reason, path, code);
    }
}
