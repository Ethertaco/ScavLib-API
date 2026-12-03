using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using ScavLib.compat.ccl;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Image = UnityEngine.UI.Image;

namespace ScavLib.recipe.patches
{
    [HarmonyPatch(typeof(BlueprintScript), "Awake")]
    internal static class BlueprintRecipePatch
    {
        private static Func<Recipe, bool> _cclLocked;

        private static void Prepare()
        {
            var registry = CclContentBackend.ApiAssembly?.GetType("CUCoreLib.Registries.RecipeRegistry");
            var method = registry == null ? null : AccessTools.DeclaredMethod(registry, "IsLocked", new[] { typeof(Recipe) });
            if (method != null) _cclLocked = (Func<Recipe, bool>)Delegate.CreateDelegate(typeof(Func<Recipe, bool>), method);
        }

        [HarmonyPostfix, HarmonyAfter(CclContentBackend.PluginGuid)]
        private static void Postfix(BlueprintScript __instance)
        {
            var recipes = Recipes.recipes;
            int chosen = __instance.recipeIndex;
            var body = PlayerCamera.main ? PlayerCamera.main.body : null;
            if (recipes == null || chosen < 0 || chosen >= recipes.Count ||
                RecipeAccess.CanCraft(recipes[chosen], body, out _)) return;

            // Preserve the native blueprint exclusion and any locks from the other registered backend.
            var allowed = new List<int>();
            for (int i = 0; i < recipes.Count; i++)
            {
                var candidate = recipes[i];
                if (candidate?.result != null && candidate.result.id != "mercscarf" &&
                    RecipeAccess.CanCraft(candidate, body, out _) && _cclLocked?.Invoke(candidate) != true) allowed.Add(i);
            }
            if (allowed.Count > 0) __instance.recipeIndex = allowed[UnityEngine.Random.Range(0, allowed.Count)];
        }
    }

    [HarmonyPatch(typeof(Recipe), nameof(Recipe.visible), MethodType.Getter)]
    internal static class RecipeVisibilityPatch
    {
        private static void Postfix(Recipe __instance, ref bool __result)
        {
            if (__result) __result = RecipeAccess.CanCraft(__instance, PlayerCamera.main ? PlayerCamera.main.body : null, out _);
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.TryCraft))]
    internal static class RecipeTryCraftPatch
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(PlayerCamera __instance)
        {
            var recipes = Recipes.recipes;
            int index = __instance.selectedRecipe;
            return recipes == null || index < 0 || index >= recipes.Count || IsAllowed(recipes[index], __instance);
        }

        internal static bool IsAllowed(Recipe recipe, PlayerCamera camera)
        {
            if (RecipeAccess.CanCraft(recipe, camera ? camera.body : null, out var message)) return true;
            if (camera)
            {
                camera.PlayUISound(PlayerCamera.UISoundType.Deny);
                camera.DoAlert(message);
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(Recipe), nameof(Recipe.TryMake))]
    internal static class RecipeTryMakePatch
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Recipe __instance) => RecipeTryCraftPatch.IsAllowed(__instance, PlayerCamera.main);
    }

    [HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.SetRecipeCategory))]
    internal static class NativeCategorySelectionPatch
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(PlayerCamera __instance) => CraftingTabBar.ResetSelection(__instance);
    }

    [HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.RefreshRecipeList))]
    internal static class RefreshCraftingTabsPatch
    {
        [ThreadStatic] internal static string CurrentTab;

        private static void Prefix(PlayerCamera __instance, out string __state)
        {
            __state = CurrentTab;
            CurrentTab = CraftingTabBar.Refresh(__instance);
        }

        private static void Finalizer(string __state) => CurrentTab = __state;
    }

    [HarmonyPatch(typeof(Recipes), nameof(Recipes.GetVisibleRecipes))]
    internal static class FilterCraftingTabsPatch
    {
        private static void Postfix(ref List<Recipe> __result)
        {
            string filter = RefreshCraftingTabsPatch.CurrentTab;
            if (filter != null) __result = __result.Where(recipe =>
                string.Equals(RecipeAccess.Get(recipe)?.TabId, filter, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    /// <summary>Places an independent tab strip immediately above the game's recipe list.</summary>
    internal sealed class CraftingTabBar
    {
        private const float Height = 34f;
        private static readonly ConditionalWeakTable<PlayerCamera, CraftingTabBar> Panels =
            new ConditionalWeakTable<PlayerCamera, CraftingTabBar>();
        private readonly RectTransform _content;
        private readonly Dictionary<string, (Image Background, TextMeshProUGUI Label)> _buttons =
            new Dictionary<string, (Image, TextMeshProUGUI)>(StringComparer.OrdinalIgnoreCase);
        private int _revision = -1;
        private string _selected;
        private bool _selecting;

        private CraftingTabBar(RectTransform recipeList)
        {
            var bar = Rect("SLA Crafting Tabs", recipeList.parent);
            var oldMax = recipeList.offsetMax;
            bar.anchorMin = new Vector2(recipeList.anchorMin.x, recipeList.anchorMax.y);
            bar.anchorMax = recipeList.anchorMax;
            bar.offsetMin = new Vector2(recipeList.offsetMin.x, oldMax.y - Height);
            bar.offsetMax = oldMax;
            recipeList.offsetMax = new Vector2(oldMax.x, oldMax.y - Height);

            var viewport = Rect("Viewport", bar);
            Fill(viewport, Vector2.zero, Vector2.zero);
            viewport.gameObject.AddComponent<RectMask2D>();
            viewport.gameObject.AddComponent<Image>().color = Color.clear;
            _content = Rect("Tabs", viewport);
            _content.anchorMin = Vector2.zero;
            _content.anchorMax = Vector2.up;
            _content.pivot = new Vector2(0f, .5f);
            _content.sizeDelta = Vector2.zero;
            _content.anchoredPosition = Vector2.zero;
            var layout = _content.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.spacing = 3f;
            _content.gameObject.AddComponent<ContentSizeFitter>().horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            var scroll = bar.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport;
            scroll.content = _content;
            scroll.horizontal = true;
            scroll.vertical = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
        }

        internal static string Refresh(PlayerCamera camera)
        {
            if (CraftingTabs.Revision == 0 || !camera.recipeScrollRect || !camera.craftingPanel.activeInHierarchy) return null;
            var bar = Panels.GetValue(camera, owner => new CraftingTabBar((RectTransform)owner.recipeScrollRect.transform));
            if (bar._revision != CraftingTabs.Revision) bar.BuildButtons(camera);
            foreach (var tab in CraftingTabs.Definitions)
            {
                var button = bar._buttons[tab.Id];
                button.Background.sprite = string.Equals(bar._selected, tab.Id, StringComparison.OrdinalIgnoreCase)
                    ? camera.darkenedUiNano : camera.uiNano;
                button.Label.text = tab.DisplayTitle;
            }
            return bar._selected;
        }

        internal static void ResetSelection(PlayerCamera camera)
        {
            if (Panels.TryGetValue(camera, out var bar) && !bar._selecting) bar._selected = null;
        }

        private void BuildButtons(PlayerCamera camera)
        {
            foreach (Transform old in _content)
            {
                old.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(old.gameObject);
            }
            _buttons.Clear();
            foreach (var tab in CraftingTabs.Definitions)
            {
                var rect = Rect(tab.Id, _content);
                rect.gameObject.AddComponent<LayoutElement>().preferredWidth = 125f;
                var image = rect.gameObject.AddComponent<Image>();
                image.sprite = camera.uiNano;
                image.type = Image.Type.Sliced;
                var button = rect.gameObject.AddComponent<Button>();
                button.targetGraphic = image;
                button.onClick.AddListener(() => Select(camera, tab.Id));
                var text = Rect("Label", rect);
                Fill(text, new Vector2(tab.Icon ? 34f : 4f, 1f), new Vector2(-4f, -1f));
                var label = text.gameObject.AddComponent<TextMeshProUGUI>();
                label.font = camera.recipeFilterField.textComponent.font;
                label.fontSize = 19f;
                label.alignment = TextAlignmentOptions.Center;
                label.overflowMode = TextOverflowModes.Ellipsis;
                label.enableWordWrapping = false;
                label.raycastTarget = false;
                if (tab.Icon)
                {
                    var art = Rect("Icon", rect);
                    art.anchorMin = art.anchorMax = new Vector2(0f, .5f);
                    art.anchoredPosition = new Vector2(18f, 0f);
                    art.sizeDelta = new Vector2(23f, 23f);
                    var icon = art.gameObject.AddComponent<Image>();
                    icon.sprite = tab.Icon;
                    icon.preserveAspect = true;
                    icon.raycastTarget = false;
                }
                _buttons.Add(tab.Id, (image, label));
            }
            _revision = CraftingTabs.Revision;
        }

        private void Select(PlayerCamera camera, string id)
        {
            _selected = id;
            _selecting = true;
            try { camera.SetRecipeCategory(0); }
            finally { _selecting = false; }
        }

        private static RectTransform Rect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            return rect;
        }

        private static void Fill(RectTransform rect, Vector2 min, Vector2 max)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = min;
            rect.offsetMax = max;
        }
    }
}
