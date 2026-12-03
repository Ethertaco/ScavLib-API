using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using ScavLib.assets;
using UnityEngine;
using UnityEngine.UI;

namespace ScavLib.status
{
    /// <summary>Adds native wound panel icons based on the state of a displayed limb.</summary>
    public static class WoundIcons
    {
        private static readonly Dictionary<string, StatusVisual<WoundIcon>> Providers =
            new Dictionary<string, StatusVisual<WoundIcon>>(StringComparer.Ordinal);

        /// <summary>Registers a local provider. Return default to hide its icon. Dispose the handle to remove the provider.</summary>
        public static IDisposable Register(string id, string owner, Func<Limb, WoundIcon> resolve)
        {
            ModAssets.RequireGameThread();
            if (resolve == null) throw new ArgumentNullException(nameof(resolve));
            string qualified = StatusBuilder.QualifyId(id, owner);
            if (Providers.ContainsKey(qualified)) throw new InvalidOperationException($"Wound icon '{qualified}' is already registered.");
            Providers.Add(qualified, new StatusVisual<WoundIcon>(qualified + " wound icon", context => resolve(context.Limb)));
            return new Registration(qualified);
        }

        internal static void Collect(List<StatusVisual<WoundIcon>> result)
        {
            result.Clear();
            result.AddRange(Providers.Values);
        }

        private sealed class Registration : IDisposable
        {
            private string _id;

            internal Registration(string id) => _id = id;

            public void Dispose()
            {
                ModAssets.RequireGameThread();
                if (_id == null) return;
                Providers.Remove(_id);
                _id = null;
            }
        }
    }

    [HarmonyPatch(typeof(WoundView), nameof(WoundView.UpdateView))]
    internal static class WoundViewStatusPatch
    {
        private const string IconName = "ScavLibWoundIcon";
        private const float IconSize = 24f;
        private const float SlotWidth = 28f;
        private const float RowOffset = -32f;
        private static readonly ConditionalWeakTable<WoundView, PanelState> Panels =
            new ConditionalWeakTable<WoundView, PanelState>();

        private static void Postfix(WoundView __instance)
        {
            var panel = Panels.GetValue(__instance, _ => new PanelState());
            var body = __instance.body;
            if (!__instance.isActiveAndEnabled || __instance.armorMode || !body || !body.alive || body.limbs == null)
            {
                panel.Clear();
                return;
            }
            if (panel.Body != body) panel.Clear();
            if (Time.unscaledTimeAsDouble < panel.NextRefresh) return;

            panel.Body = body;
            panel.NextRefresh = Time.unscaledTimeAsDouble + 0.1;
            var limbs = body.limbs;
            var images = __instance.limbImages;
            int count = Math.Min(limbs.Length, images.Length);
            panel.Prepare(count);
            StatusRuntime.CollectPresentations(body, panel.Statuses, wounds: true);
            WoundIcons.Collect(panel.Providers);
            for (int i = 0; i < count; i++)
            {
                var limb = limbs[i];
                var image = images[i];
                var row = panel.Rows[i];
                if (!limb || limb.dismembered || !image)
                {
                    row.Trim(0);
                    continue;
                }

                // The native limb image carries the silhouette's motion and scale.
                foreach (var status in panel.Statuses)
                    if (status.Limb == limb) row.Add(status.Effect.Wound.Resolve(body, limb, status.Seconds, status.Data));
                foreach (var provider in panel.Providers) row.Add(provider.Resolve(body, limb));
                row.Display(image.rectTransform);
            }
            panel.Statuses.Clear();
            panel.Providers.Clear();
        }

        private sealed class PanelState
        {
            internal Body Body;
            internal double NextRefresh;
            internal readonly List<Row> Rows = new List<Row>();
            internal readonly List<StatusRuntime.ActivePresentation> Statuses = new List<StatusRuntime.ActivePresentation>();
            internal readonly List<StatusVisual<WoundIcon>> Providers = new List<StatusVisual<WoundIcon>>();

            internal void Prepare(int count)
            {
                for (int i = count; i < Rows.Count; i++) Rows[i].Trim(0);
                if (Rows.Count > count) Rows.RemoveRange(count, Rows.Count - count);
                while (Rows.Count < count) Rows.Add(new Row());
            }

            internal void Clear()
            {
                foreach (var row in Rows) row.Trim(0);
                Rows.Clear();
                Body = null;
                NextRefresh = 0;
            }
        }

        private sealed class Row
        {
            private readonly List<WoundIcon> _pending = new List<WoundIcon>();
            private readonly List<(Image Image, UITooltip Tip)> _icons = new List<(Image, UITooltip)>();

            internal void Add(WoundIcon icon)
            {
                if (icon.Icon) _pending.Add(icon);
            }

            internal void Display(RectTransform limb)
            {
                Trim(_pending.Count);
                for (int i = 0; i < _pending.Count; i++)
                {
                    if (i == _icons.Count) _icons.Add(CreateIcon(limb));
                    var (image, tip) = _icons[i];
                    if (!image) (image, tip) = _icons[i] = CreateIcon(limb);
                    if (image.transform.parent != limb) image.transform.SetParent(limb, false);

                    var icon = _pending[i];
                    image.rectTransform.anchoredPosition = new Vector2((i - (_pending.Count - 1) * 0.5f) * SlotWidth, RowOffset);
                    image.sprite = icon.Icon;
                    image.color = icon.Color;
                    image.raycastTarget = !string.IsNullOrWhiteSpace(icon.Title);
                    tip.tipName = icon.Title;
                    tip.tipDesc = icon.Description;
                }
                _pending.Clear();
            }

            internal void Trim(int count)
            {
                for (int i = count; i < _icons.Count; i++)
                {
                    var image = _icons[i].Image;
                    if (!image) continue;
                    image.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(image.gameObject);
                }
                if (count < _icons.Count) _icons.RemoveRange(count, _icons.Count - count);
            }

            private static (Image, UITooltip) CreateIcon(RectTransform limb)
            {
                var item = new GameObject(IconName, typeof(Image), typeof(UITooltip));
                item.layer = limb.gameObject.layer;
                var image = item.GetComponent<Image>();
                var rect = image.rectTransform;
                rect.SetParent(limb, false);
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.sizeDelta = new Vector2(IconSize, IconSize);
                image.preserveAspect = true;
                var tip = item.GetComponent<UITooltip>();
                tip.skipLocale = true;
                return (image, tip);
            }
        }
    }
}
