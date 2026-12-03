using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using HarmonyLib;
using ScavLib.compat.ccl;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ScavLib.config
{
    [HarmonyPatch]
    internal static class RunSettingsMenuPatch
    {
        private static readonly System.Reflection.FieldInfo NativeDivider = AccessTools.Field(typeof(global::RunSetting), "divider");

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        [HarmonyAfter(CclContentBackend.PluginGuid)]
        [HarmonyPatch(typeof(PreRunScript), "Start")]
        private static void AddOptions(PreRunScript __instance)
        {
            var content = __instance.customSettingContent;
            if (!content) return;
            ModRunSettings.ApplyPreset(__instance, "normal");
            var rows = content.Cast<Transform>().OfType<RectTransform>().OrderByDescending(row => row.anchoredPosition.y).ToArray();
            var categories = FindNativeCategories(content);
            var insertions = new Dictionary<RectTransform, List<(RunSettingsGroup Group, bool Title)>>();
            var appended = new List<(RunSettingsGroup Group, bool Title)>();
            // Rows inside a native category must precede a separate block after that category.
            foreach (var group in ModRunSettings.Groups.OrderBy(group => group.Placement))
            {
                if (group.Options.Count == 0) continue;
                if (group.NativeDivider == null || !categories.TryGetValue(group.NativeDivider, out var category))
                {
                    appended.Add((group, true));
                    continue;
                }
                int index = group.Placement == RunSettingsPlacement.Before
                    ? Array.IndexOf(rows, category.Header)
                    : Array.IndexOf(rows, category.LastRow) + 1;
                bool title = group.Placement != RunSettingsPlacement.InCategory;
                if (index < 0 || index >= rows.Length) appended.Add((group, title));
                else
                {
                    var row = rows[index];
                    if (!insertions.TryGetValue(row, out var blocks)) insertions.Add(row, blocks = new List<(RunSettingsGroup, bool)>());
                    blocks.Add((group, title));
                }
            }

            float extra = 0f;
            foreach (var row in rows)
            {
                if (insertions.TryGetValue(row, out var blocks))
                {
                    float start = -row.anchoredPosition.y - row.sizeDelta.y * .5f;
                    float cursor = start + extra;
                    foreach (var block in blocks) BuildGroup(__instance, block.Group, block.Title, ref cursor);
                    extra = cursor - start;
                }
                row.anchoredPosition -= Vector2.up * extra;
            }
            float height = content.sizeDelta.y + extra;
            foreach (var block in appended) BuildGroup(__instance, block.Group, block.Title, ref height);
            content.sizeDelta = new Vector2(content.sizeDelta.x, height);
        }

        private static void BuildGroup(PreRunScript menu, RunSettingsGroup group, bool title, ref float cursor)
        {
            var content = menu.customSettingContent;
            if (title)
            {
                var header = AddRow(content, "RunSettingDivider", $"SLA.RunSettings/{group.Address}", ref cursor);
                header.transform.GetChild(0).GetComponent<TextMeshProUGUI>().text = group.Title.Resolve();
            }
            foreach (var option in group.Options)
            {
                string prefab = option.Click == null ? ModSettingsMenuPatch.Prefab(option.Kind) : "Language";
                var row = AddRow(content, "GameSetting" + prefab, $"SLA.RunSetting/{option.Address}", ref cursor);
                ModSettingsMenuPatch.SetLabel(row, option.Label, option.Description);
                if (option.Click == null) row.AddComponent<ModSettingView>().Bind(option, menu);
                else row.GetComponent<Button>().onClick.AddListener(() => Click(menu, option));
            }
        }

        private static Dictionary<string, (RectTransform Header, RectTransform LastRow)> FindNativeCategories(RectTransform content)
        {
            var categories = new Dictionary<string, (RectTransform, RectTransform)>(StringComparer.Ordinal);
            if (NativeDivider == null) return categories;
            var rows = content.GetComponentsInChildren<RunSettingDisplay>(true).Where(view => view.associated != null)
                .GroupBy(view => view.associated).ToDictionary(group => group.Key, group => group.First());
            string current = null;
            RectTransform header = null;
            foreach (var setting in RunSettings.settingTypes)
            {
                string label = (string)NativeDivider.GetValue(setting);
                if (!string.IsNullOrEmpty(label))
                {
                    current = label;
                    header = null;
                    // The original menu creates the category header immediately before its first setting.
                    if (rows.TryGetValue(setting, out var first))
                    {
                        int index = first.transform.GetSiblingIndex();
                        if (index > 0) header = content.GetChild(index - 1) as RectTransform;
                    }
                }
                if (header && rows.TryGetValue(setting, out var row))
                    categories[current] = (header, (RectTransform)row.transform);
            }
            return categories;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(PreRunScript), nameof(PreRunScript.ApplyPreset))]
        private static void RememberOptions(PreRunScript __instance, out Dictionary<RunOption, object> __state)
        {
            // The native preset replaces the entire settings dictionary before its postfix runs.
            __state = ModRunSettings.CanEdit(__instance)
                ? ModRunSettings.Groups.SelectMany(group => group.Options).Where(option => option.Changed != null)
                    .ToDictionary(option => option, option => option.Read(__instance.runSettings))
                : null;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(PreRunScript), nameof(PreRunScript.ApplyPreset))]
        private static void ResetOptions(PreRunScript __instance, string __0, Dictionary<RunOption, object> __state)
        {
            ModRunSettings.ApplyPreset(__instance, __0, __state);
            RefreshOptions(__instance);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(PreRunScript), nameof(PreRunScript.UpdateAllSettingDisplays))]
        private static void RefreshOptions(PreRunScript __instance)
        {
            if (!__instance.customSettingContent) return;
            foreach (var view in __instance.customSettingContent.GetComponentsInChildren<ModSettingView>(true)) view.Refresh();
        }

        // Vanilla looks up every tuple key in its own settings table. Route the SLA value around that lookup.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.TupleListToDic))]
        private static void SeparateOptions(ref List<(string, string)> __0, out string __state)
        {
            __state = null;
            if (__0 == null) return;
            int index = __0.FindLastIndex(entry => entry.Item1 == ModRunSettings.SaveKey);
            if (index < 0) return;
            __state = __0[index].Item2;
            __0 = __0.Where(entry => entry.Item1 != ModRunSettings.SaveKey).ToList();
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.TupleListToDic))]
        private static void ReadOptions(string __state, Dictionary<string, object> __result)
        {
            if (__state != null) __result[ModRunSettings.SaveKey] = __state;
        }

        // The game's preset compressor reads the buffer before the gzip stream is finished.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(PreRunScript), nameof(PreRunScript.CompressString))]
        private static bool CompressPreset(string __0, ref string __result)
        {
            if (!ModRunSettings.Groups.Any()) return true;
            byte[] bytes = Encoding.UTF8.GetBytes(__0);
            using (var output = new MemoryStream())
            {
                using (var gzip = new GZipStream(output, CompressionMode.Compress, leaveOpen: true))
                    gzip.Write(bytes, 0, bytes.Length);
                __result = Convert.ToBase64String(output.ToArray());
            }
            return false;
        }

        private static GameObject AddRow(RectTransform content, string prefab, string name, ref float height)
        {
            var row = Utils.Create("Special/" + prefab, content);
            row.name = name;
            var rect = row.GetComponent<RectTransform>();
            rect.anchoredPosition = new Vector2(0f, -height - rect.sizeDelta.y * .5f);
            height += rect.sizeDelta.y;
            return row;
        }

        private static void Click(PreRunScript menu, RunOption option)
        {
            if (!ModRunSettings.CanEdit(menu)) return;
            try { option.Click(); }
            catch (Exception ex) { ScavLibPlugin.Log.LogError($"[Run settings] Action '{option.Address}' failed: {ex}"); }
        }
    }
}
