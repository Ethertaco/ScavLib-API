using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;
using UnityEngine;

namespace ScavLib.config
{
    public sealed partial class ModSettingsGroup
    {
        /// <summary>Appends supported bound entries in section and key order, skipping entries with existing rows.</summary>
        public ModSettingsGroup Discover(ConfigFile config, Func<ConfigEntryBase, bool> include = null)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            foreach (var entry in ((IDictionary<ConfigDefinition, ConfigEntryBase>)config).Values
                .OrderBy(entry => entry.Definition.Section, StringComparer.Ordinal)
                .ThenBy(entry => entry.Definition.Key, StringComparer.Ordinal).ToArray())
            {
                if (ModSettings.FindRow(entry) == null && (include == null || include(entry))) AddDiscovered(entry);
            }
            return this;
        }

        private void AddDiscovered(ConfigEntryBase entry)
        {
            ModSettingText label = entry.Definition.Key;
            ModSettingText help = entry.Description.Description;
            var allowed = entry.Description.AcceptableValues;
            switch (entry)
            {
                case ConfigEntry<bool> toggle:
                    Toggle(toggle, label, help);
                    return;
                case ConfigEntry<KeyCode> key when Enum.IsDefined(typeof(KeyCode), key.DefaultValue):
                    Keybind(key, label, help);
                    return;
                case ConfigEntry<int> integer:
                    if (allowed is AcceptableValueList<int> ints) AddChoices(entry, label, help, ints.AcceptableValues);
                    else
                    {
                        var range = allowed as AcceptableValueRange<int>;
                        Integer(integer, label, range?.MinValue ?? int.MinValue, range?.MaxValue ?? int.MaxValue, help);
                    }
                    return;
                case ConfigEntry<float> number when IsFinite((float)number.DefaultValue):
                    if (allowed is AcceptableValueList<float> floats) AddChoices(entry, label, help, floats.AcceptableValues.Where(IsFinite));
                    else if (allowed is AcceptableValueRange<float> bounds && IsFinite(bounds.MinValue) &&
                        IsFinite(bounds.MaxValue) && bounds.MinValue < bounds.MaxValue)
                        Slider(number, label, bounds.MinValue, bounds.MaxValue, help);
                    else Add(number, ModSettingKind.Number, label, help, value => value is float amount && IsFinite(amount));
                    return;
                case ConfigEntry<string> text when text.DefaultValue is string initial && IsConfigText(initial):
                    if (allowed is AcceptableValueList<string> strings)
                        AddChoices(entry, label, help, strings.AcceptableValues.Where(value => value != null && IsConfigText(value)));
                    else Text(text, label, Math.Max(256, initial.Length), help);
                    return;
            }

            if (entry.SettingType.IsEnum && entry.SettingType != typeof(KeyCode))
                AddChoices(entry, label, help, Enum.GetValues(entry.SettingType).Cast<object>());
        }

        private void AddChoices<T>(ConfigEntryBase entry, ModSettingText label, ModSettingText help, IEnumerable<T> values)
        {
            var options = values.Cast<object>().Distinct()
                .Where(value => ModSetting.Accepts(entry, _ => true, value)).ToArray();
            if (!options.Contains(entry.DefaultValue)) return;
            var choices = options.Select(value =>
            {
                string text = value is float number ? number.ToString("R", CultureInfo.InvariantCulture) :
                    Convert.ToString(value, CultureInfo.InvariantCulture);
                return new ModSettingChoice(text, text.Length == 0 ? "(Empty)" : text);
            }).ToArray();
            Add(entry, ModSettingKind.Dropdown, label, help, options.Contains, choices: choices, choiceValues: options);
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
