using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using ScavLib.compat.casmp;
using ScavLib.compat.ccl;
using ScavLib.content;

namespace ScavLib.recipe
{
    /// <summary>Applies an edit to each matching recipe as it enters the native catalog.</summary>
    public static class RecipeEdits
    {
        private sealed class EditRule
        {
            internal string Address;
            internal Func<Recipe, bool> Match;
            internal Action<Recipe> Edit;
        }

        private static readonly List<EditRule> Rules = new List<EditRule>();
        private static readonly ConditionalWeakTable<Recipe, HashSet<EditRule>> Applied =
            new ConditionalWeakTable<Recipe, HashSet<EditRule>>();
        private static readonly FieldInfo NoMaxCondition = AccessTools.Field(typeof(RecipeItem), "noMaxCondition");

        /// <summary>Registers a predicate and an edit for current and future stock or mod recipes.</summary>
        /// <remarks>Read the predicate's snapshot and change the edit's snapshot. Install gameplay rules on both Together peers.</remarks>
        public static void Register(string owner, string key, Func<Recipe, bool> match, Action<Recipe> edit)
        {
            ContentReloadTransaction.RequirePublication();
            HotReload.RequireMainThread();
            if (match == null) throw new ArgumentNullException(nameof(match));
            if (edit == null) throw new ArgumentNullException(nameof(edit));
            string address = ModData.Address(owner, key);
            if (Rules.Any(rule => rule.Address == address)) throw new InvalidOperationException($"Recipe edit '{address}' already exists.");
            Rules.Add(new EditRule { Address = address, Match = match, Edit = edit });
            ApplyCatalog();
        }

        /// <summary>Changes the unlock condition of a live recipe. Pass null to clear the condition.</summary>
        /// <remarks>This applies to the current catalog instance and preserves its crafting tab.</remarks>
        public static bool SetUnlockCondition(Recipe recipe, Func<Body, bool> unlock, string lockedMessage = null)
        {
            CheckLiveCondition(unlock, lockedMessage);
            if (recipe == null || Recipes.recipes == null || !Recipes.recipes.Contains(recipe)) return false;
            SetLiveCondition(recipe, unlock, lockedMessage);
            Refresh();
            return true;
        }

        /// <summary>Changes the unlock condition for all live recipes producing this item or liquid ID.</summary>
        public static int SetResultUnlockCondition(string resultId, Func<Body, bool> unlock, string lockedMessage = null)
        {
            CheckLiveCondition(unlock, lockedMessage);
            if (string.IsNullOrWhiteSpace(resultId)) throw new ArgumentException("Provide a result ID.", nameof(resultId));
            if (Recipes.recipes == null) return 0;
            var matches = Recipes.recipes.Where(recipe => string.Equals(recipe?.result?.id, resultId, StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach (var recipe in matches) SetLiveCondition(recipe, unlock, lockedMessage);
            if (matches.Length > 0) Refresh();
            return matches.Length;
        }

        /// <summary>Requires a condition for every current and future recipe producing the specified item or liquid.</summary>
        /// <remarks>Register on the game thread. The host evaluates the condition for the crafting player.
        /// Register on clients as well to show the condition in their crafting menu. Dispose to withdraw this rule.</remarks>
        public static IDisposable RegisterResultUnlockCondition(string owner, string key, string resultId,
            Func<Body, bool> unlock, string lockedMessage)
        {
            if (unlock == null) throw new ArgumentNullException(nameof(unlock));
            CheckLiveCondition(unlock, lockedMessage);
            if (string.IsNullOrWhiteSpace(resultId)) throw new ArgumentException("Provide a result ID.", nameof(resultId));
            var registration = RecipeAccess.RegisterResultLock(ModData.Address(owner, key), resultId.Trim(), unlock, lockedMessage);
            CraftingTabs.Refresh();
            return registration;
        }

        private static void CheckLiveCondition(Func<Body, bool> unlock, string message)
        {
            ContentReloadTransaction.RequirePublication();
            HotReload.RequireMainThread();
            if (unlock != null && string.IsNullOrWhiteSpace(message))
                throw new ArgumentException("Provide a message for the locked recipe.", nameof(message));
        }

        private static void SetLiveCondition(Recipe recipe, Func<Body, bool> unlock, string message)
        {
            string tab = RecipeAccess.Get(recipe)?.TabId;
            RecipeAccess.Set(recipe, tab == null && unlock == null ? null : new RecipeAccess.Rules(tab, unlock, message));
        }

        internal static void ApplyCatalog()
        {
            if (Rules.Count == 0 || !CustomRecipeRegistry.IsReady) return;
            bool changed = false;
            foreach (var recipe in Recipes.recipes.ToArray()) changed |= Apply(recipe);
            if (changed) Refresh();
        }

        internal static bool Apply(Recipe recipe)
        {
            if (Rules.Count == 0 || recipe?.result == null || recipe.items == null) return false;
            var applied = Applied.GetOrCreateValue(recipe);
            bool changed = false;
            foreach (var rule in Rules.ToArray())
            {
                if (!applied.Add(rule)) continue;
                try
                {
                    var draft = Copy(recipe);
                    if (!rule.Match(draft)) continue;
                    rule.Edit(draft);
                    Validate(draft, recipe);
                    Commit(Copy(draft), recipe);
                    changed = true;
                }
                catch (Exception ex)
                {
                    ScavLibPlugin.Log?.LogWarning($"[RecipeEdits] '{rule.Address}' could not edit '{recipe.result.id}': {ex.GetBaseException().Message}");
                }
            }
            return changed;
        }

        private static void Validate(Recipe draft, Recipe live)
        {
            if (draft.result == null || draft.result.amount < 1 || !Nonnegative(draft.result.resultCondition))
                throw new ArgumentException("Set a result with a positive amount and finite condition.");
            if (draft.items == null || draft.items.Any(item => item == null || !Nonnegative(item.minimumCondition) ||
                (!item.specific && (string.IsNullOrWhiteSpace(item.quality?.id) || !Nonnegative(item.quality.amount)))))
                throw new ArgumentException("Set valid ingredients with finite requirements.");
            string problem = CustomRecipeRegistry.ValidateReferences(draft, out string path);
            if (problem != null) throw new ArgumentException($"{path}: {problem}");
            if (!CustomRecipeRegistry.IsEquivalent(draft, live) && Recipes.recipes.Any(other =>
                !ReferenceEquals(other, live) && CustomRecipeRegistry.IsEquivalent(draft, other)))
                throw new ArgumentException("The edit would duplicate another recipe.");
        }

        private static bool Nonnegative(float value) => value >= 0f && !float.IsInfinity(value);

        private static Recipe Copy(Recipe source) => new Recipe
        {
            INT = source.INT, category = source.category, isRepair = source.isRepair,
            index = source.index, specialKnown = source.specialKnown, hasMadeBefore = source.hasMadeBefore,
            result = new RecipeResult
            {
                id = source.result.id, amount = source.result.amount, isLiquid = source.result.isLiquid,
                resultCondition = source.result.resultCondition, dontDrainResultLiquid = source.result.dontDrainResultLiquid
            },
            items = source.items.Select(item =>
            {
                var copy = new RecipeItem(item.minimumCondition)
                {
                    specific = item.specific, specificId = item.specificId, isLiquid = item.isLiquid,
                    destroyItem = item.destroyItem, ignoredId = item.ignoredId,
                    quality = item.quality == null ? null : new CraftingQuality(item.quality.id, item.quality.amount)
                };
                if (NoMaxCondition != null) NoMaxCondition.SetValue(copy, NoMaxCondition.GetValue(item));
                return copy;
            }).ToList()
        };

        private static void Commit(Recipe draft, Recipe live)
        {
            live.INT = draft.INT;
            live.category = draft.category;
            live.isRepair = draft.isRepair;
            live.specialKnown = draft.specialKnown;
            live.result.id = draft.result.id;
            live.result.amount = draft.result.amount;
            live.result.isLiquid = draft.result.isLiquid;
            live.result.resultCondition = draft.result.resultCondition;
            live.result.dontDrainResultLiquid = draft.result.dontDrainResultLiquid;
            live.items = draft.items;
            foreach (var item in live.items) item.ignoredId = live.isRepair ? "" : live.result.id;
        }

        internal static void Refresh()
        {
            TogetherRecipeVariants.PublishChanges();
            CraftingTabs.Refresh();
        }
    }

    [HarmonyPatch]
    internal static class CclRecipeEditArrivalPatch
    {
        private static bool Prepare() => TargetMethod() != null;
        private static MethodBase TargetMethod() => AccessTools.DeclaredMethod(
            CclContentBackend.ApiAssembly?.GetType("CUCoreLib.Registries.RecipeRegistry"), "InjectSingleRecipe", new[] { typeof(Recipe) });

        [HarmonyPostfix, HarmonyPriority(Priority.Last)]
        private static void Postfix(bool __result)
        {
            if (__result && CustomRecipeRegistry.IsReady && Recipes.recipes.Count != 0 &&
                RecipeEdits.Apply(Recipes.recipes[Recipes.recipes.Count - 1])) RecipeEdits.Refresh();
        }
    }
}
