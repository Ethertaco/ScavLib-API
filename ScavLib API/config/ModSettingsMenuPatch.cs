using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ScavLib.config
{
    [HarmonyPatch]
    internal static class ModSettingsMenuPatch
    {
        private static readonly ConditionalWeakTable<SettingsMenu, Dictionary<Setting.SettingCategory, ModSettingsGroup>> Tabs =
            new ConditionalWeakTable<SettingsMenu, Dictionary<Setting.SettingCategory, ModSettingsGroup>>();

        [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyAfter(compat.ccl.CclContentBackend.PluginGuid)]
        [HarmonyPatch(typeof(SettingsMenu), "Start")]
        private static void AddTabs(SettingsMenu __instance)
        {
            if (__instance.buttons == null || __instance.buttons.Count == 0) return;
            var tabs = Tabs.GetOrCreateValue(__instance);
            foreach (var group in ModSettings.Groups.Where(value => value.OwnTab && value.Rows.Count > 0))
            {
                var previous = __instance.buttons.Last();
                var button = UnityEngine.Object.Instantiate(previous, previous.transform.parent, false);
                int index = __instance.buttons.Count;
                button.name = "SLA.SettingsTab/" + group.Id;
                button.onClick = new Button.ButtonClickedEvent();
                button.onClick.AddListener(() => __instance.SelectTab(index));
                button.GetComponent<Image>().sprite = __instance.buttonClosed;
                var rect = (RectTransform)button.transform;
                if (!rect.parent.GetComponent<LayoutGroup>())
                    rect.anchoredPosition += new Vector2(rect.rect.width + 2f, 0f);
                foreach (var localizer in button.GetComponentsInChildren<UILocalizer>(true))
                {
                    localizer.enabled = false;
                    UnityEngine.Object.Destroy(localizer);
                }
                var label = button.GetComponentInChildren<TextMeshProUGUI>(true);
                if (!label)
                {
                    var node = new GameObject("Title", typeof(RectTransform), typeof(TextMeshProUGUI));
                    var area = (RectTransform)node.transform;
                    area.SetParent(rect, false);
                    area.anchorMax = Vector2.one;
                    area.offsetMin = area.offsetMax = Vector2.zero;
                    label = node.GetComponent<TextMeshProUGUI>();
                    label.alignment = TextAlignmentOptions.Center;
                    label.enableAutoSizing = true;
                    label.fontSizeMax = 16f;
                    label.fontSizeMin = 8f;
                    label.raycastTarget = false;
                }
                label.text = group.Title.Resolve();
                __instance.buttons.Add(button);
                tabs.Add((Setting.SettingCategory)index, group);
            }
        }

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        [HarmonyPatch(typeof(SettingsMenu), nameof(SettingsMenu.SelectTab), new[] { typeof(Setting.SettingCategory) })]
        private static void AppendModOptions(SettingsMenu __instance, Setting.SettingCategory __0, List<GameObject> ___spawnedSettings)
        {
            var groups = Tabs.TryGetValue(__instance, out var tabs) && tabs.TryGetValue(__0, out var dedicated) ? new[] { dedicated } :
                ModSettings.Groups.Where(group => !group.OwnTab && group.Page == __0 && group.Rows.Count > 0).ToArray();
            float height = __instance.content.sizeDelta.y;
            foreach (var group in groups)
            {
                var reset = AddRow(__instance, ___spawnedSettings, "Language", "SLA.ModSettings/" + group.Id, ref height);
                reset.transform.GetChild(0).GetComponent<TextMeshProUGUI>().text = group.Title.Resolve() + " — " +
                    ModSettingText.Localized("sla.modsettings.reset", "Restore defaults").Resolve();
                reset.GetComponent<Button>().onClick.AddListener(() =>
                {
                    group.Reset();
                    __instance.SelectTab(__0);
                });

                foreach (var option in group.Rows)
                {
                    var row = AddRow(__instance, ___spawnedSettings, Prefab(option.Kind),
                        $"SLA.ModSetting/{group.Id}/{option.ControlId}", ref height);
                    SetLabel(row, option.Label, option.Description);
                    row.AddComponent<ModSettingView>().Bind(option);
                }
            }
            __instance.content.sizeDelta = new Vector2(__instance.content.sizeDelta.x, height);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(SettingsMenu), nameof(SettingsMenu.ResetToDefault))]
        private static void ResetModOptions()
        {
            foreach (var group in ModSettings.Groups.ToArray()) group.Reset();
        }

        private static GameObject AddRow(SettingsMenu menu, List<GameObject> spawned, string prefab, string name, ref float height)
        {
            var row = Utils.Create("Special/GameSetting" + prefab, menu.content);
            row.name = name;
            var rect = row.GetComponent<RectTransform>();
            rect.anchoredPosition = new Vector2(0f, -height - rect.sizeDelta.y * .5f);
            height += rect.sizeDelta.y;
            // The game's tab change and menu teardown own the lifetime of every appended row.
            spawned.Add(row);
            return row;
        }

        internal static void SetLabel(GameObject row, ModSettingText text, ModSettingText description)
        {
            var label = row.transform.GetChild(0).GetComponent<TextMeshProUGUI>();
            label.text = text.Resolve();
            string hintText = description.Resolve();
            if (string.IsNullOrEmpty(hintText)) return;
            var hint = label.gameObject.AddComponent<UITooltip>();
            hint.skipLocale = true;
            hint.tipName = label.text;
            hint.tipDesc = hintText;
        }

        internal static string Prefab(ModSettingKind kind)
        {
            switch (kind)
            {
                case ModSettingKind.Toggle: return "Bool";
                case ModSettingKind.Slider: return "Float";
                case ModSettingKind.Integer:
                case ModSettingKind.Number:
                case ModSettingKind.Text: return "Int";
                case ModSettingKind.Dropdown: return "Dropdown";
                default: return "Input";
            }
        }
    }

    internal sealed class ModSettingView : MonoBehaviour
    {
        private static readonly KeyCode[] Keys = (KeyCode[])Enum.GetValues(typeof(KeyCode));
        private static ModSettingView _capturing;
        private ModSetting _setting;
        private RoomSettingBinding _room;
        private Selectable _input;
        private Action<object> _render;
        private Func<object> _read;
        private Action<object> _write;
        private Func<bool> _mayEdit;
        private volatile bool _dirty;
        private Coroutine _capture;

        internal void Bind(ModSetting setting)
        {
            _setting = setting;
            _room = setting.RoomBinding;
            _read = () => setting.DisplayValue;
            _write = value => setting.Apply(value);
            if (_room != null) _mayEdit = () => !_room.HasHostValue;
            BindControl(setting.Kind, setting.Minimum, setting.Maximum, setting.Format, setting.MaxLength,
                setting.Choices, setting.ChoiceValues);
            if (_room != null) _room.Changed += OnRoomValueChanged;
            if (setting.Entry != null) setting.Entry.ConfigFile.SettingChanged += OnConfigChanged;
            Refresh();
        }

        internal void Bind(RunOption option, PreRunScript menu)
        {
            _read = () => option.Read(menu.runSettings);
            _write = value => option.TrySet(menu, value);
            _mayEdit = () => ModRunSettings.CanEdit(menu);
            BindControl(option.Kind, option.Minimum, option.Maximum, option.Format, option.MaxLength,
                option.Choices, option.ChoiceValues);
            Refresh();
        }

        private void BindControl(ModSettingKind kind, float minimum, float maximum, Func<float, string> format,
            int maxLength, ModSettingChoice[] choices, object[] choiceValues)
        {
            var control = transform.GetChild(1);
            _input = control.GetComponent<Selectable>();
            switch (kind)
            {
                case ModSettingKind.Toggle:
                    var toggle = control.GetComponent<Toggle>();
                    _render = value => toggle.SetIsOnWithoutNotify((bool)value);
                    toggle.onValueChanged.AddListener(value => Set(value));
                    break;
                case ModSettingKind.Slider:
                    var slider = control.GetComponent<Slider>();
                    var number = transform.GetChild(2).GetComponent<TextMeshProUGUI>();
                    slider.minValue = minimum;
                    slider.maxValue = maximum;
                    _render = value =>
                    {
                        float amount = (float)value;
                        slider.SetValueWithoutNotify(amount);
                        number.text = format?.Invoke(amount) ?? amount.ToString("0.##", CultureInfo.CurrentCulture);
                    };
                    slider.onValueChanged.AddListener(value => Set(value));
                    break;
                case ModSettingKind.Integer:
                    var integer = control.GetComponent<TMP_InputField>();
                    integer.contentType = TMP_InputField.ContentType.IntegerNumber;
                    _render = value => integer.SetTextWithoutNotify(((int)value).ToString(CultureInfo.CurrentCulture));
                    integer.onEndEdit.AddListener(value =>
                    {
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out int parsed)) Set(parsed);
                        else Refresh();
                    });
                    break;
                case ModSettingKind.Number:
                    var numberField = control.GetComponent<TMP_InputField>();
                    numberField.contentType = TMP_InputField.ContentType.Standard;
                    numberField.lineType = TMP_InputField.LineType.SingleLine;
                    _render = value => numberField.SetTextWithoutNotify(((float)value).ToString("R", CultureInfo.CurrentCulture));
                    numberField.onEndEdit.AddListener(value =>
                    {
                        if (float.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out float parsed)) Set(parsed);
                        else Refresh();
                    });
                    break;
                case ModSettingKind.Text:
                    var field = control.GetComponent<TMP_InputField>();
                    field.contentType = TMP_InputField.ContentType.Standard;
                    field.lineType = TMP_InputField.LineType.SingleLine;
                    field.characterLimit = maxLength;
                    _render = value => field.SetTextWithoutNotify((string)value);
                    field.onEndEdit.AddListener(value => Set(value.Trim()));
                    break;
                case ModSettingKind.Dropdown:
                    var dropdown = control.GetComponent<TMP_Dropdown>();
                    dropdown.ClearOptions();
                    dropdown.AddOptions(choices.Select(choice => choice.Label.Resolve()).ToList());
                    _render = value => dropdown.SetValueWithoutNotify(Array.IndexOf(choiceValues, value));
                    dropdown.onValueChanged.AddListener(index =>
                    {
                        if (index >= 0 && index < choiceValues.Length) Set(choiceValues[index]);
                        else Refresh();
                    });
                    break;
                case ModSettingKind.Keybind:
                    var button = control.GetComponent<Button>();
                    var keyLabel = button.GetComponentInChildren<TextMeshProUGUI>();
                    _render = value => keyLabel.text = (KeyCode)value == KeyCode.None ?
                        ModSettingText.Localized("keybindnotset", "Unbound").Resolve() : value.ToString();
                    button.onClick.AddListener(() =>
                    {
                        if (_capturing != null) _capturing.CancelCapture();
                        _capturing = this;
                        keyLabel.text = ModSettingText.Localized("sla.modsettings.capture", "Press a key (Esc cancels, Delete clears)").Resolve();
                        _capture = StartCoroutine(CaptureKey());
                    });
                    break;
            }
        }

        private void OnConfigChanged(object sender, SettingChangedEventArgs change)
        {
            if (ReferenceEquals(change.ChangedSetting, _setting.Entry)) _dirty = true;
        }

        private void OnRoomValueChanged() => _dirty = true;

        private void LateUpdate()
        {
            if (_dirty && _capture == null) Refresh();
        }

        internal void Refresh()
        {
            _dirty = false;
            if (_input != null && _mayEdit != null) _input.interactable = _mayEdit();
            _render(_read());
        }

        private void Set(object value)
        {
            try { _write(value); }
            finally { Refresh(); }
        }

        private IEnumerator CaptureKey()
        {
            // The click which opens capture is not the new binding.
            yield return null;
            while (true)
            {
                if (Input.anyKeyDown)
                {
                    foreach (var key in Keys)
                    {
                        if (key == KeyCode.None || !Input.GetKeyDown(key)) continue;
                        CompleteCapture(key);
                        yield break;
                    }
                }
                yield return null;
            }
        }

        private void CompleteCapture(KeyCode key)
        {
            if (_capture == null) return;
            CancelCapture();
            if (key != KeyCode.Escape) Set(key == KeyCode.Delete ? KeyCode.None : key);
        }

        private void CancelCapture()
        {
            if (_capture == null) return;
            StopCoroutine(_capture);
            _capture = null;
            _capturing = null;
            Refresh();
        }

        private void OnDisable() => CancelCapture();

        private void OnDestroy()
        {
            if (_room != null) _room.Changed -= OnRoomValueChanged;
            if (_setting?.Entry != null) _setting.Entry.ConfigFile.SettingChanged -= OnConfigChanged;
        }
    }
}
